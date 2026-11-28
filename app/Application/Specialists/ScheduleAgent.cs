using System.Text.RegularExpressions;
using ItmoBot.Application.Tracing;
using ItmoBot.Application.AgentLoop;
using ItmoBot.Application.Llm;
using ItmoBot.Application.Mcp;
using ItmoBot.Shared.Results;
using ItmoBot.Shared.Errors;

namespace ItmoBot.Application.Specialists;

public sealed class ScheduleAgent(AgentCompletionService completion, IMcpRuntime mcp, SpecialistPolicy policy, TraceJournal? traces = null) : ISpecialist
{
    public AgentTarget Target { get; } = AgentTarget.Schedule;

    public async Task<AgentCompletionResult> RespondAsync(SpecialistRequest request, CancellationToken token)
    {
        const string uri = "schedule://current-week";
        var original = request.Dialogue;
        string text = original.Messages[^1].Content;
        string? resource = null;
        string? formatted = null;
        if (!request.Decision.ProposesReminder && IsCurrentWeek(text) && policy.AllowsResource(Target, uri))
        {
            using var span = traces?.Start("mcp", "read_current_week");
            if (await mcp.ReadResourceAsync(uri, token) is Result<string>.Success week
                && (formatted = new WeeklyScheduleFormatter().Format(week.Value)) is not null)
            {
                resource = week.Value;
            }
            else
            {
                span?.Fail("resource_unavailable");
            }
        }

        var result = await completion.CompleteAsync(original, request.Context, token, Target, request.Decision.ProposesReminder, resource);
        if (formatted is not null && result is AgentCompletionResult.Failure
            {
                Error.Code: ErrorCode.InvalidLlmResponse or ErrorCode.AgentToolLimit or ErrorCode.ContextTooLarge
            })
        {
            return new AgentCompletionResult.Success(new LlmResponse(formatted, "local", null, null));
        }

        return result;
    }
    private bool IsCurrentWeek(string text)
    {
        return Regex.IsMatch(text, @"\b(?:(?:эт(?:а|у|ой)|текущ[аяуюей]{2})\s+недел\p{L}*|на неделю)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    }
}
