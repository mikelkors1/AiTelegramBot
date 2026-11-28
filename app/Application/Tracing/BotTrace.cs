using System.Collections.Concurrent;

namespace ItmoBot.Application.Tracing;

public sealed class BotTrace(long actor, string kind, DateTimeOffset startedAt)
{
    public Guid TraceId { get; init; } = Guid.NewGuid();
    public Guid RequestId { get; init; } = Guid.NewGuid();
    public long Actor { get; } = actor;
    public string Kind { get; } = kind;
    public DateTimeOffset StartedAt { get; } = startedAt;
    public ConcurrentQueue<TraceStage> Stages { get; } = new();
}
