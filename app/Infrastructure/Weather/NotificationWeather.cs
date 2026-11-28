using System.Globalization;
using System.Net;
using System.Text.Json;
using ItmoBot.Application.Notifications;
using ItmoBot.Shared.Errors;
using ItmoBot.Shared.Results;

namespace ItmoBot.Infrastructure.Weather;

public sealed class NotificationWeather : INotificationWeather, IDisposable
{
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All })
    {
        Timeout = TimeSpan.FromSeconds(5),
        MaxResponseContentBufferSize = 524288,
    };

    public async Task<Result<IReadOnlyList<NotificationCity>>> FindAsync(string query, CancellationToken token)
    {
        var parts = query.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != 2 || parts.Any(part => part.Length is < 2 or > 100 || part.Any(char.IsControl)))
        {
            return new Result<IReadOnlyList<NotificationCity>>.Failure(new AppError(ErrorCode.InvalidArguments, "Укажите город и страну через запятую."));
        }

        return await ReadAsync<IReadOnlyList<NotificationCity>>(
            "https://geocoding-api.open-meteo.com/v1/search?count=100&language=ru&format=json&name=" + Uri.EscapeDataString(parts[0]),
            data =>
            {
                if (!data.TryGetProperty("results", out var results))
                {
                    return [];
                }

                return results.EnumerateArray().Where(place =>
                    place.TryGetProperty("name", out var name) && Equal(name.GetString(), parts[0])
                    && place.TryGetProperty("country", out var country)
                    && (Equal(country.GetString(), parts[1])
                        || (place.TryGetProperty("country_code", out var code) && Equal(code.GetString(), parts[1]))))
                    .Select(place => new NotificationCity(place.GetProperty("name").GetString()!, place.GetProperty("country").GetString()!,
                        place.TryGetProperty("admin1", out var region) ? region.GetString() : null,
                        place.GetProperty("latitude").GetDouble(), place.GetProperty("longitude").GetDouble()))
                    .Where(city => city.Latitude is >= -90 and <= 90 && city.Longitude is >= -180 and <= 180)
                    .OrderBy(city => city.Latitude).ThenBy(city => city.Longitude)
                    .DistinctBy(city => (Math.Round(city.Latitude, 2), Math.Round(city.Longitude, 2))).Take(10).ToArray();
            }, token);
    }

    public Task<Result<string>> CurrentAsync(NotificationCity city, CancellationToken token)
    {
        string url = FormattableString.Invariant($"https://api.open-meteo.com/v1/forecast?latitude={city.Latitude}&longitude={city.Longitude}&current=temperature_2m,wind_speed_10m");
        return ReadAsync(url, data =>
        {
            var current = data.GetProperty("current");
            var temperature = current.GetProperty("temperature_2m").GetDouble();
            var wind = current.GetProperty("wind_speed_10m").GetDouble();
            return string.Create(CultureInfo.InvariantCulture, $"{city.Name} · {temperature:0.#} °C, ветер {wind:0.#} км/ч (Open-Meteo).");
        }, token);
    }

    public void Dispose()
    {
        http.Dispose();
    }

    private bool Equal(string? left, string right)
    {
        return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<Result<T>> ReadAsync<T>(string url, Func<JsonElement, T> parse, CancellationToken token)
    {
        try
        {
            using var response = await http.GetAsync(url, token);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
            return new Result<T>.Success(parse(json.RootElement));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return new Result<T>.Failure(new AppError(ErrorCode.McpUnavailable, "Погодный источник недоступен.", IsRetryable: true));
        }
    }
}
