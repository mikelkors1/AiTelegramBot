using ItmoBot.Application.Messaging;
using ItmoBot.Shared.Results;

namespace ItmoBot.Application.Tracing;

public sealed class TracedMessageHandler(AiMessageHandler next, TraceJournal journal,
    ITraceRepository repository, ITelegramGateway telegram) : IMessageHandler
{
    public async Task<Result<bool>> HandleAsync(IncomingUpdate update, CancellationToken token)
    {
        if (update.OwnerId is not { } actor || update.ChatId is not { } chat || actor <= 0)
        {
            return await next.HandleAsync(update, token);
        }

        var parts = update.Text?.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries) ?? [];
        if (parts.Length > 0 && string.Equals(parts[0], "/trace", StringComparison.OrdinalIgnoreCase))
        {
            return chat == actor
                ? await ShowAsync(actor, chat, parts.ElementAtOrDefault(1), token)
                : await SendAsync(chat, "Трассировка доступна в личном чате.", token);
        }

        return await journal.RunAsync(actor, update.Callback is null ? "user_query" : "callback",
            () => next.HandleAsync(update, token), token);
    }

    private async Task<Result<bool>> ShowAsync(long actor, long chat, string? argument, CancellationToken token)
    {
        Guid? id = null;
        if (!string.Equals(argument, "last", StringComparison.OrdinalIgnoreCase))
        {
            if (!Guid.TryParse(argument, out var parsed))
            {
                return await SendAsync(chat, "Используйте /trace last или /trace <id>.", token);
            }

            id = parsed;
        }

        var result = await repository.ReadAsync(actor, id, token);
        if (result is Result<BotTrace?>.Failure failure)
        {
            return new Result<bool>.Failure(failure.Error);
        }

        var trace = ((Result<BotTrace?>.Success)result).Value;
        if (trace is null)
        {
            return await SendAsync(chat, "Трасса недоступна.", token);
        }

        var rows = trace.Stages.OrderBy(stage => stage.StartedAt).ThenByDescending(stage => stage.FinishedAt).Take(25).Select(stage =>
            FormattableString.Invariant($"• {stage.Component}/{stage.Operation} · {(stage.FinishedAt - stage.StartedAt).TotalMilliseconds:0} мс · {stage.Status}{(stage.Tool is null ? "" : $" · {stage.Tool}")}{(stage.Error is null ? "" : $" · {stage.Error}")}"));
        return await SendAsync(chat, $"Трасса {trace.TraceId}\n{trace.Kind}\n\n{string.Join("\n", rows)}", token);
    }

    private async Task<Result<bool>> SendAsync(long chat, string text, CancellationToken token)
    {
        var sent = await telegram.SendTextAsync(chat, text, token);
        return sent is Result<int>.Failure failure
            ? new Result<bool>.Failure(failure.Error)
            : new Result<bool>.Success(true);
    }
}
