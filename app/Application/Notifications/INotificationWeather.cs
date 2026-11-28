using ItmoBot.Shared.Results;

namespace ItmoBot.Application.Notifications;

public interface INotificationWeather
{
    Task<Result<IReadOnlyList<NotificationCity>>> FindAsync(string query, CancellationToken token);
    Task<Result<string>> CurrentAsync(NotificationCity city, CancellationToken token);
}
