using ItmoBot.Application.AgentLoop;

namespace ItmoBot.Application.Specialists;

public interface ISpecialist
{
    AgentTarget Target
    {
        get;
    }

    Task<AgentCompletionResult> RespondAsync(SpecialistRequest request, CancellationToken token);
}
