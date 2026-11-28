using ItmoBot.Application.AgentLoop;
using ItmoBot.Application.Llm;

namespace ItmoBot.Application.Specialists;

public sealed record class SpecialistRequest(Guid RequestId, Guid TraceId, DateTimeOffset OccurredAt,
    LlmRequest Dialogue, AgentTurnContext? Context, RouteDecision Decision);
