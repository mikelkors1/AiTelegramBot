using ItmoBot.Shared.Results;

namespace ItmoBot.Application.Tracing;

public sealed class TraceJournal(ITraceRepository repository, TimeProvider clock, ILogger logger)
{
    private readonly AsyncLocal<BotTrace?> active = new();
    private readonly AsyncLocal<Guid?> parent = new();

    public BotTrace? Current
    {
        get
        {
            return active.Value;
        }
    }

    public async Task<T> RunAsync<T>(long actor, string kind, Func<Task<T>> process, CancellationToken token)
    {
        var previous = active.Value;
        var previousParent = parent.Value;
        var trace = new BotTrace(actor, kind, clock.GetUtcNow());
        active.Value = trace;
        parent.Value = null;
        try
        {
            using var root = Start("bot", kind);
            try
            {
                var result = await process();
                if (result is Result<bool>.Failure failure)
                {
                    root?.Fail(failure.Error.Code.ToString());
                }

                return result;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                root?.Fail("cancelled");
                throw;
            }
            catch (Exception)
            {
                root?.Fail("unexpected_failure");
                throw;
            }
        }
        finally
        {
            active.Value = previous;
            parent.Value = previousParent;
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3), clock);
            try
            {
                if (await repository.SaveAsync(trace, cleanup.Token) is Result<bool>.Failure)
                {
                    logger.LogWarning("Не удалось сохранить трассу.");
                }
            }
            catch (OperationCanceledException) when (cleanup.IsCancellationRequested)
            {
                logger.LogWarning("Истёк срок сохранения трассы.");
            }
        }
    }

    public TraceSpan? Start(string component, string operation, string? tool = null)
    {
        if (active.Value is not { } trace)
        {
            return null;
        }

        Guid id = Guid.NewGuid();
        Guid? ancestor = parent.Value;
        DateTimeOffset started = clock.GetUtcNow();
        long timestamp = clock.GetTimestamp();
        parent.Value = id;
        return new TraceSpan(id, span =>
        {
            parent.Value = ancestor;
            trace.Stages.Enqueue(new TraceStage(id, ancestor, started, started + clock.GetElapsedTime(timestamp),
                component, operation, span.Error is null ? "success" : "failed", tool, span.Model, span.InputTokens,
                span.OutputTokens, span.Error));
        });
    }
}
