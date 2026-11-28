using System.Text.Json;
using ItmoBot.Application.Tracing;
using ItmoBot.Shared.Results;
using Npgsql;
using NpgsqlTypes;

namespace ItmoBot.Infrastructure.PostgreSql.Tracing;

public sealed class PostgresTraceRepository(PostgresOperationExecutor executor) : ITraceRepository
{
    public Task<Result<bool>> SaveAsync(BotTrace trace, CancellationToken token)
    {
        return executor.ExecuteAsync<bool>(async (connection, transaction, ct) =>
        {
            await using var command = new NpgsqlCommand("""
                INSERT INTO bot_traces(trace_id, actor_id, request_id, started_at, kind, spans)
                VALUES ($1, $2, $3, $4, $5, $6) ON CONFLICT DO NOTHING
                """, connection, transaction);
            command.Parameters.AddWithValue(trace.TraceId);
            command.Parameters.AddWithValue(trace.Actor);
            command.Parameters.AddWithValue(trace.RequestId);
            command.Parameters.AddWithValue(trace.StartedAt.UtcDateTime);
            command.Parameters.AddWithValue(trace.Kind);
            command.Parameters.AddWithValue(NpgsqlDbType.Jsonb, JsonSerializer.Serialize(trace.Stages.ToArray()));
            return new Result<bool>.Success(await command.ExecuteNonQueryAsync(ct) == 1);
        }, token);
    }

    public Task<Result<BotTrace?>> ReadAsync(long actor, Guid? trace, CancellationToken token)
    {
        return executor.ExecuteAsync<BotTrace?>(async (connection, transaction, ct) =>
        {
            await using var command = new NpgsqlCommand("""
                SELECT trace_id, request_id, started_at, kind, spans::text FROM bot_traces
                WHERE actor_id = $1 AND ($2 IS NULL OR trace_id = $2)
                ORDER BY started_at DESC LIMIT 1
                """, connection, transaction);
            command.Parameters.AddWithValue(actor);
            command.Parameters.AddWithValue(NpgsqlDbType.Uuid, (object?)trace ?? DBNull.Value);
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
            {
                return new Result<BotTrace?>.Success(null);
            }

            var result = new BotTrace(actor, reader.GetString(3), reader.GetFieldValue<DateTimeOffset>(2))
            {
                TraceId = reader.GetGuid(0),
                RequestId = reader.GetGuid(1),
            };
            foreach (var span in JsonSerializer.Deserialize<TraceStage[]>(reader.GetString(4))!)
            {
                result.Stages.Enqueue(span);
            }

            return new Result<BotTrace?>.Success(result);
        }, token);
    }
}
