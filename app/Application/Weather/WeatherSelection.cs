namespace ItmoBot.Application.Weather;

public sealed record class WeatherSelection(Guid Id, IReadOnlyList<WeatherLocationOption> Options);
