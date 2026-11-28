using System.Text.Json;
using ItmoBot.Application.Agent.Models;
using ItmoBot.Application.Notifications;
using ItmoBot.Shared.Errors;
using ItmoBot.Shared.Results;
using Npgsql;
using NpgsqlTypes;

namespace ItmoBot.Infrastructure.PostgreSql.Notifications;

public sealed class PostgresNotificationRepository(PostgresOperationExecutor executor) : INotificationRepository
{
    public async Task<Result<NotificationSettings?>> GetAsync(long actor, CancellationToken token)
    {
        var result = await ReadSettingsAsync(actor, token);
        return result is Result<IReadOnlyList<NotificationSettings>>.Success success
            ? new Result<NotificationSettings?>.Success(success.Value.SingleOrDefault())
            : new Result<NotificationSettings?>.Failure(((Result<IReadOnlyList<NotificationSettings>>.Failure)result).Error);
    }

    public Task<Result<IReadOnlyList<NotificationSettings>>> GetEnabledAsync(CancellationToken token)
    {
        return ReadSettingsAsync(null, token);
    }

    public Task<Result<Guid[]>> SaveChoicesAsync(long actor, long destination, IReadOnlyList<NotificationCity> cities, DateTimeOffset expires, CancellationToken token)
    {
        return executor.ExecuteAsync<Guid[]>(async (connection, transaction, ct) =>
        {
            await LockActorAsync(connection, transaction, actor, ct);
            await ExecuteAsync(connection, transaction, "DELETE FROM notification_city_choices WHERE actor_id = $1", ct, actor);
            var ids = new List<Guid>();
            foreach (var city in cities)
            {
                Guid id = Guid.NewGuid();
                await using var command = Command(connection, transaction, """
                    INSERT INTO notification_city_choices(choice_id, actor_id, destination_chat_id, expires_at, city)
                    VALUES ($1, $2, $3, $4, $5)
                    """, id, actor, destination, expires.UtcDateTime);
                command.Parameters.AddWithValue(NpgsqlDbType.Jsonb, JsonSerializer.Serialize(city));
                await command.ExecuteNonQueryAsync(ct);
                ids.Add(id);
            }

            return new Result<Guid[]>.Success(ids.ToArray());
        }, token);
    }

    public Task<Result<NotificationCity>> ConfirmCityAsync(long actor, long destination, Guid choice, DateTimeOffset now, CancellationToken token)
    {
        return executor.ExecuteAsync<NotificationCity>(async (connection, transaction, ct) =>
        {
            await LockActorAsync(connection, transaction, actor, ct);
            await using var lookup = Command(connection, transaction, """
                SELECT city::text FROM notification_city_choices
                WHERE choice_id = $1 AND actor_id = $2 AND destination_chat_id = $3 AND expires_at >= $4
                """, choice, actor, destination, now.UtcDateTime);
            if (await lookup.ExecuteScalarAsync(ct) is not string json)
            {
                return new Result<NotificationCity>.Failure(new AppError(ErrorCode.InvalidCallback, "Выбор города недоступен."));
            }

            await using var save = Command(connection, transaction, """
                INSERT INTO notification_settings(actor_id, destination_chat_id, city) VALUES ($1, $2, $3)
                ON CONFLICT (actor_id) DO UPDATE SET city = EXCLUDED.city, destination_chat_id = EXCLUDED.destination_chat_id
                """, actor, destination);
            save.Parameters.AddWithValue(NpgsqlDbType.Jsonb, json);
            await save.ExecuteNonQueryAsync(ct);
            await ExecuteAsync(connection, transaction, "DELETE FROM notification_city_choices WHERE actor_id = $1", ct, actor);
            return new Result<NotificationCity>.Success(JsonSerializer.Deserialize<NotificationCity>(json)!);
        }, token);
    }

    public Task<Result<bool>> SetBriefingAsync(long actor, long destination, bool enabled, CancellationToken token)
    {
        return executor.ExecuteAsync<bool>(async (connection, transaction, ct) =>
        {
            int affected = await ExecuteAsync(connection, transaction, """
                UPDATE notification_settings n SET briefing_enabled = $3
                FROM agent_users u WHERE n.actor_id = $1 AND n.destination_chat_id = $2 AND u.owner_id = n.actor_id
                    AND (NOT $3 OR (n.city IS NOT NULL AND u.timezone IS NOT NULL))
                """, ct, actor, destination, enabled);
            if (!enabled)
            {
                await ExecuteAsync(connection, transaction, """
                    UPDATE notification_jobs SET status = 'cancelled'
                    WHERE actor_id = $1 AND destination_chat_id = $2 AND kind = 'daily_briefing' AND status = 'pending'
                    """, ct, actor, destination);
            }

            return new Result<bool>.Success(!enabled || affected != 0);
        }, token);
    }

    public Task<Result<int>> PrepareRemindersAsync(DateTimeOffset now, CancellationToken token)
    {
        return executor.ExecuteAsync<int>(async (connection, transaction, ct) =>
        {
            int count = await ExecuteAsync(connection, transaction, """
                INSERT INTO notification_jobs(event_id, actor_id, destination_chat_id, kind, due_at, expires_at, next_at, status, body)
                SELECT 'r:' || r.reminder_id, r.owner_id, c.chat_id, 'reminder_delivery', r.remind_at,
                    r.remind_at + interval '15 minutes', $1,
                    CASE WHEN r.remind_at + interval '15 minutes' < $1 THEN 'missed' ELSE 'pending' END,
                    r.reminder_text
                FROM reminders r JOIN action_confirmations c
                    ON (c.action_id, c.owner_id, c.chat_id) = (r.action_id, r.owner_id, r.chat_id)
                WHERE r.remind_at <= $1 AND c.chat_id > 0 AND c.chat_id = c.owner_id
                    AND NOT EXISTS (SELECT 1 FROM notification_jobs j WHERE j.event_id = 'r:' || r.reminder_id)
                ORDER BY r.remind_at LIMIT 100
                ON CONFLICT (event_id) DO NOTHING
                """, ct, now.UtcDateTime);
            return new Result<int>.Success(count);
        }, token);
    }

    public Task<Result<bool>> EnqueueAsync(NotificationJob job, CancellationToken token)
    {
        return executor.ExecuteAsync<bool>(async (connection, transaction, ct) =>
        {
            int count = await ExecuteAsync(connection, transaction, """
                INSERT INTO notification_jobs(event_id, actor_id, destination_chat_id, kind, due_at, expires_at, next_at)
                SELECT $1, actor_id, destination_chat_id, 'daily_briefing', $4, $5, $4
                FROM notification_settings WHERE actor_id = $2 AND destination_chat_id = $3 AND briefing_enabled
                ON CONFLICT (event_id) DO NOTHING
                """, ct, job.EventId, job.Actor, job.Destination, job.Due.UtcDateTime, job.Expires.UtcDateTime);
            return new Result<bool>.Success(count == 1);
        }, token);
    }

    public Task<Result<NotificationJob?>> ClaimAsync(DateTimeOffset now, CancellationToken token)
    {
        return executor.ExecuteAsync<NotificationJob?>(async (connection, transaction, ct) =>
        {
            await ExecuteAsync(connection, transaction, """
                UPDATE notification_jobs
                SET status = CASE WHEN attempts = 3 THEN 'failed' ELSE 'missed' END, lease_id = NULL, lease_until = NULL
                WHERE (status = 'pending' OR (status = 'sending' AND lease_until <= $1)) AND (expires_at < $1 OR attempts = 3)
                """, ct, now.UtcDateTime);
            await using var command = Command(connection, transaction, """
                WITH work AS (
                    SELECT event_id FROM notification_jobs
                    WHERE (status = 'pending' OR (status = 'sending' AND lease_until <= $1))
                        AND next_at <= $1 AND expires_at >= $1 AND attempts < 3
                    ORDER BY due_at, event_id LIMIT 1 FOR UPDATE SKIP LOCKED
                )
                UPDATE notification_jobs j SET status = 'sending', attempts = attempts + 1, lease_id = $2,
                    lease_until = $1 + interval '90 seconds'
                FROM work WHERE j.event_id = work.event_id
                RETURNING j.event_id, actor_id, destination_chat_id, kind, due_at, expires_at, body, attempts, lease_id
                """, now.UtcDateTime, Guid.NewGuid());
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
            {
                return new Result<NotificationJob?>.Success(null);
            }

            return new Result<NotificationJob?>.Success(new NotificationJob(reader.GetString(0), reader.GetInt64(1),
                reader.GetInt64(2), reader.GetString(3), reader.GetFieldValue<DateTimeOffset>(4), reader.GetFieldValue<DateTimeOffset>(5),
                reader.IsDBNull(6) ? null : reader.GetString(6), reader.GetInt32(7), reader.GetGuid(8)));
        }, token);
    }

    public Task<Result<bool>> FinishAsync(NotificationJob job, string status, DateTimeOffset next, string? code, CancellationToken token)
    {
        return executor.ExecuteAsync<bool>(async (connection, transaction, ct) =>
        {
            await using var command = Command(connection, transaction, """
                UPDATE notification_jobs SET status = $3, next_at = $4, last_error = $5, lease_id = NULL, lease_until = NULL
                WHERE event_id = $1 AND lease_id = $2 AND status = 'sending'
                """, job.EventId, job.Lease!.Value, status, next.UtcDateTime);
            command.Parameters.AddWithValue(NpgsqlDbType.Text, (object?)code ?? DBNull.Value);
            int count = await command.ExecuteNonQueryAsync(ct);
            return new Result<bool>.Success(count == 1);
        }, token);
    }

    public Task<Result<IReadOnlyList<NotificationReminder>>> GetRemindersAsync(long actor, DateTimeOffset start, DateTimeOffset end, CancellationToken token)
    {
        return executor.ExecuteAsync<IReadOnlyList<NotificationReminder>>(async (connection, transaction, ct) =>
        {
            await using var command = Command(connection, transaction, """
                SELECT remind_at, reminder_text FROM reminders
                WHERE owner_id = $1 AND remind_at >= $2 AND remind_at < $3 ORDER BY remind_at LIMIT 20
                """, actor, start.UtcDateTime, end.UtcDateTime);
            await using var reader = await command.ExecuteReaderAsync(ct);
            var items = new List<NotificationReminder>();
            while (await reader.ReadAsync(ct))
            {
                items.Add(new NotificationReminder(reader.GetFieldValue<DateTimeOffset>(0), reader.GetString(1)));
            }

            return new Result<IReadOnlyList<NotificationReminder>>.Success(items);
        }, token);
    }

    private Task<Result<IReadOnlyList<NotificationSettings>>> ReadSettingsAsync(long? actor, CancellationToken token)
    {
        return executor.ExecuteAsync<IReadOnlyList<NotificationSettings>>(async (connection, transaction, ct) =>
        {
            await using var command = new NpgsqlCommand("""
                SELECT u.owner_id, n.destination_chat_id, u.timezone, n.city::text, n.briefing_enabled
                FROM agent_users u LEFT JOIN notification_settings n ON n.actor_id = u.owner_id
                WHERE ($1 IS NULL AND n.briefing_enabled) OR u.owner_id = $1
                """, connection, transaction);
            command.Parameters.AddWithValue(NpgsqlDbType.Bigint, (object?)actor ?? DBNull.Value);
            await using var reader = await command.ExecuteReaderAsync(ct);
            var items = new List<NotificationSettings>();
            while (await reader.ReadAsync(ct))
            {
                items.Add(new NotificationSettings(reader.GetInt64(0), reader.IsDBNull(1) ? 0 : reader.GetInt64(1),
                    reader.IsDBNull(2) ? null : new UserTimeZone(reader.GetString(2)),
                    reader.IsDBNull(3) ? null : JsonSerializer.Deserialize<NotificationCity>(reader.GetString(3)),
                    !reader.IsDBNull(4) && reader.GetBoolean(4)));
            }

            return new Result<IReadOnlyList<NotificationSettings>>.Success(items);
        }, token);
    }

    private async Task LockActorAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, long actor, CancellationToken token)
    {
        await ExecuteAsync(connection, transaction, "INSERT INTO agent_users(owner_id) VALUES ($1) ON CONFLICT DO NOTHING", token, actor);
        await using var command = Command(connection, transaction, "SELECT owner_id FROM agent_users WHERE owner_id = $1 FOR UPDATE", actor);
        await command.ExecuteScalarAsync(token);
    }

    private async Task<int> ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql,
        CancellationToken token, params object[] values)
    {
        await using var command = Command(connection, transaction, sql, values);
        return await command.ExecuteNonQueryAsync(token);
    }

    private NpgsqlCommand Command(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, params object[] values)
    {
        var command = new NpgsqlCommand(sql, connection, transaction);
        foreach (var value in values)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = value });
        }

        return command;
    }
}
