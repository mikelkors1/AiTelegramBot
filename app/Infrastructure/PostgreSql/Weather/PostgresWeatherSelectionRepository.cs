using System.Text.Json;
using ItmoBot.Application.Weather;
using ItmoBot.Shared.Errors;
using ItmoBot.Shared.Results;
using Npgsql;
using NpgsqlTypes;

namespace ItmoBot.Infrastructure.PostgreSql.Weather;

public sealed class PostgresWeatherSelectionRepository(PostgresOperationExecutor executor) : IWeatherSelectionRepository
{
    public Task<Result<WeatherSelection>> SaveAsync(long owner, long chat, IReadOnlyList<WeatherLocationOption> options, CancellationToken token)
    {
        if (owner <= 0 || options.Count is < 2 or > 100
            || options.Any(option => string.IsNullOrWhiteSpace(option.Query) || option.Query.Length > 100 || option.Query.Any(char.IsControl)))
        {
            return Task.FromResult<Result<WeatherSelection>>(new Result<WeatherSelection>.Failure(Invalid()));
        }

        return executor.ExecuteAsync<WeatherSelection>(async (connection, transaction, cancellation) =>
        {
            await using var user = new NpgsqlCommand("SELECT revision FROM conversation_users WHERE chat_id = $1 FOR UPDATE", connection, transaction);
            user.Parameters.AddWithValue(chat);
            var revision = await user.ExecuteScalarAsync(cancellation);
            if (revision is not long version)
            {
                return new Result<WeatherSelection>.Failure(Invalid());
            }

            await using var clear = new NpgsqlCommand("DELETE FROM weather_selections WHERE chat_id = $1 AND owner_id = $2", connection, transaction);
            clear.Parameters.AddWithValue(chat);
            clear.Parameters.AddWithValue(owner);
            await clear.ExecuteNonQueryAsync(cancellation);
            var selection = new WeatherSelection(Guid.NewGuid(), options);
            await using var save = new NpgsqlCommand("""
                INSERT INTO weather_selections(selection_id, owner_id, chat_id, revision, options, expires_at)
                VALUES ($1, $2, $3, $4, $5, clock_timestamp() + interval '10 minutes')
                """, connection, transaction);
            save.Parameters.AddWithValue(selection.Id);
            save.Parameters.AddWithValue(owner);
            save.Parameters.AddWithValue(chat);
            save.Parameters.AddWithValue(version);
            save.Parameters.AddWithValue(NpgsqlDbType.Jsonb, JsonSerializer.Serialize(options));
            await save.ExecuteNonQueryAsync(cancellation);
            return new Result<WeatherSelection>.Success(selection);
        }, token);
    }

    public Task<Result<string>> TakeAsync(Guid selection, long owner, long chat, int index, CancellationToken token)
    {
        if (index is < 0 or >= 100 || owner <= 0)
        {
            return Task.FromResult<Result<string>>(new Result<string>.Failure(Invalid()));
        }

        return executor.ExecuteAsync<string>(async (connection, transaction, cancellation) =>
        {
            await using var user = new NpgsqlCommand("SELECT revision FROM conversation_users WHERE chat_id = $1 FOR UPDATE", connection, transaction);
            user.Parameters.AddWithValue(chat);
            var revision = await user.ExecuteScalarAsync(cancellation);
            if (revision is not long version)
            {
                return new Result<string>.Failure(Invalid());
            }

            await using var take = new NpgsqlCommand("""
                UPDATE weather_selections SET used = true
                WHERE selection_id = $1 AND owner_id = $2 AND chat_id = $3 AND revision = $4
                    AND NOT used AND expires_at > clock_timestamp() AND $5 < jsonb_array_length(options)
                RETURNING options -> $5 ->> 'Query'
                """, connection, transaction);
            take.Parameters.AddWithValue(selection);
            take.Parameters.AddWithValue(owner);
            take.Parameters.AddWithValue(chat);
            take.Parameters.AddWithValue(version);
            take.Parameters.AddWithValue(index);
            var query = await take.ExecuteScalarAsync(cancellation);
            return query is string text
                ? new Result<string>.Success(text)
                : new Result<string>.Failure(Invalid());
        }, token);
    }

    private AppError Invalid()
    {
        return new AppError(ErrorCode.InvalidCallback, "Выбор города недоступен, уже использован или устарел. Отправьте запрос погоды заново.");
    }
}
