using ItmoBot.Application.Notifications;
using ItmoBot.Shared.Errors;
using ItmoBot.Shared.Results;

namespace ItmoBot.Tests.TestDoubles;

internal sealed class StubNotificationWeather : INotificationWeather
{
    public Task<Result<IReadOnlyList<NotificationCity>>> FindAsync(string query, CancellationToken token)
    {
        return Task.FromResult<Result<IReadOnlyList<NotificationCity>>>(new Result<IReadOnlyList<NotificationCity>>.Success(
            [new NotificationCity("Казань", "Россия", "Татарстан", 55.79, 49.12)]));
    }

    public Task<Result<string>> CurrentAsync(NotificationCity city, CancellationToken token)
    {
        return Task.FromResult<Result<string>>(new Result<string>.Failure(new AppError(ErrorCode.McpUnavailable, "Источник недоступен.")));
    }
}
