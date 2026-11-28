using ItmoBot.Application.Weather;
using ItmoBot.Application.Agent.Models;
using ItmoBot.Application.Llm;
using ItmoBot.Shared.Errors;

namespace ItmoBot.Application.AgentLoop;

public abstract record class AgentCompletionResult
{
    private AgentCompletionResult()
    {
    }
    public sealed record class Success(LlmResponse Response, PreparedAction? PendingAction = null, IReadOnlyList<WeatherLocationOption>? WeatherOptions = null,
        AgentCompletionStatus Status = AgentCompletionStatus.Success,
        IReadOnlyList<ValidatedToolFact>? Facts = null, IReadOnlyList<string>? UsedTools = null) : AgentCompletionResult;
    public sealed record class Failure(AppError Error) : AgentCompletionResult;
}
