using ItmoBot.Shared.Results;

namespace ItmoBot.Application.Weather;

public interface IWeatherSelectionRepository
{
    Task<Result<WeatherSelection>> SaveAsync(long owner, long chat, IReadOnlyList<WeatherLocationOption> options, CancellationToken token);

    Task<Result<string>> TakeAsync(Guid selection, long owner, long chat, int index, CancellationToken token);
}
