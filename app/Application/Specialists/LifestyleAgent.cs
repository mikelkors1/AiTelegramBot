using ItmoBot.Application.Notifications;
using ItmoBot.Shared.Results;
using ItmoBot.Application.AgentLoop;

namespace ItmoBot.Application.Specialists;

public sealed class LifestyleAgent(AgentCompletionService completion, INotificationRepository? notifications = null) : ISpecialist
{
    public AgentTarget Target { get; } = AgentTarget.Lifestyle;

    public async Task<AgentCompletionResult> RespondAsync(SpecialistRequest request, CancellationToken token)
    {
        string? city = null;
        if (request.Context is { } context && notifications is not null
            && await notifications.GetAsync(context.Owner, token) is Result<NotificationSettings?>.Success { Value.City: { } saved })
        {
            city = $"Подтверждённый город пользователя по умолчанию: {saved.Name}, {saved.Country}.";
        }

        return await completion.CompleteAsync(request.Dialogue, request.Context, token, Target, resource: city);
    }
}
