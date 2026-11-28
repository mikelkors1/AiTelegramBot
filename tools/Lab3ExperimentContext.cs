using ItmoBot.Application.Agent.Contracts;
using ItmoBot.Application.Agent.Models;
using ItmoBot.Application.Agent.ResultTypes;
using ItmoBot.Application.AgentLoop;
using ItmoBot.Application.Llm;
using ItmoBot.Application.Reminders;

namespace ItmoBot.Tools;

internal sealed class Lab3ExperimentContext(UserTimeZone zone, string model) : IAgentUserRepository, IAgentAuditWriter, IReminderProposalHandler
{
    public List<string> Tools { get; } = [];

    public Task<AgentStorageResult<UserTimeZone?>> GetTimeZoneAsync(long owner, CancellationToken cancellationToken)
    {
        return Task.FromResult<AgentStorageResult<UserTimeZone?>>(new AgentStorageResult<UserTimeZone?>.Success(zone));
    }

    public Task<AgentStorageResult<UserTimeZone>> SetTimeZoneAsync(long owner, UserTimeZone timezone, CancellationToken cancellationToken)
    {
        throw new NotSupportedException();
    }

    public Task RecordAsync(AgentTurnContext? context, Guid request, AuditAction action, AuditStatus status,
        LlmToolCall? call, CancellationToken cancellationToken)
    {
        if (action == AuditAction.ToolCall && call is not null)
        {
            Tools.Add(call.Name);
        }

        return Task.CompletedTask;
    }

    public Task<AgentCompletionResult> PrepareAsync(LlmToolCall call, AgentTurnContext? context, UserTimeZone? timezone, CancellationToken cancellationToken)
    {
        return Task.FromResult<AgentCompletionResult>(new AgentCompletionResult.Success(
            new LlmResponse("Проверено предложение напоминания без создания записи.", model, null, null)));
    }
}
