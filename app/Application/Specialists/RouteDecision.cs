using ItmoBot.Application.Llm;
using ItmoBot.Shared.Errors;

namespace ItmoBot.Application.Specialists;

public sealed record class RouteDecision(AgentTarget Target, string Reason, decimal Confidence, bool ProposesReminder,
    LlmTokenUsage? Usage = null, AppError? Error = null);
