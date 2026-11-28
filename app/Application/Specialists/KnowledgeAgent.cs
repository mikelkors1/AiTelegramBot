using ItmoBot.Application.Tracing;
using ItmoBot.Application.AgentLoop;
using ItmoBot.Application.Mcp;
using ItmoBot.Shared.Results;

namespace ItmoBot.Application.Specialists;

public sealed class KnowledgeAgent(AgentCompletionService completion, IMcpRuntime mcp, SpecialistPolicy policy, TraceJournal? traces = null) : ISpecialist
{
    public AgentTarget Target { get; } = AgentTarget.Knowledge;

    public async Task<AgentCompletionResult> RespondAsync(SpecialistRequest request, CancellationToken token)
    {
        const string uri = "materials://catalog";
        string? catalog = null;
        if (policy.AllowsResource(Target, uri))
        {
            using var span = traces?.Start("mcp", "read_materials_catalog");
            if (await mcp.ReadResourceAsync(uri, token) is Result<string>.Success resource)
            {
                catalog = resource.Value;
            }
            else
            {
                span?.Fail("resource_unavailable");
            }
        }

        return await completion.CompleteAsync(request.Dialogue, request.Context, token, Target, resource: catalog);
    }
}
