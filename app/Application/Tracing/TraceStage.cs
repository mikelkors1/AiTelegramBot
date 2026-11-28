namespace ItmoBot.Application.Tracing;

public sealed record class TraceStage(Guid SpanId, Guid? ParentSpanId, DateTimeOffset StartedAt, DateTimeOffset FinishedAt,
    string Component, string Operation, string Status, string? Tool, string? Model, int? InputTokens, int? OutputTokens, string? Error);
