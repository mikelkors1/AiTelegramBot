using ItmoBot.Shared.Results;

namespace ItmoBot.Application.Notifications;

public interface INotificationRepository
{
    Task<Result<NotificationSettings?>> GetAsync(long actor, CancellationToken token);
    Task<Result<IReadOnlyList<NotificationSettings>>> GetEnabledAsync(CancellationToken token);
    Task<Result<Guid[]>> SaveChoicesAsync(long actor, long destination, IReadOnlyList<NotificationCity> cities, DateTimeOffset expires, CancellationToken token);
    Task<Result<NotificationCity>> ConfirmCityAsync(long actor, long destination, Guid choice, DateTimeOffset now, CancellationToken token);
    Task<Result<bool>> SetBriefingAsync(long actor, long destination, bool enabled, CancellationToken token);
    Task<Result<int>> PrepareRemindersAsync(DateTimeOffset now, CancellationToken token);
    Task<Result<bool>> EnqueueAsync(NotificationJob job, CancellationToken token);
    Task<Result<NotificationJob?>> ClaimAsync(DateTimeOffset now, CancellationToken token);
    Task<Result<bool>> FinishAsync(NotificationJob job, string status, DateTimeOffset next, string? code, CancellationToken token);
    Task<Result<IReadOnlyList<NotificationReminder>>> GetRemindersAsync(long actor, DateTimeOffset start, DateTimeOffset end, CancellationToken token);
}
