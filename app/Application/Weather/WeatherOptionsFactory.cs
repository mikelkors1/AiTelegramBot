using System.Text.Json;

namespace ItmoBot.Application.Weather;

public sealed class WeatherOptionsFactory
{
    public IReadOnlyList<WeatherLocationOption> Create(JsonElement data)
    {
        var candidates = data.GetProperty("candidates").EnumerateArray().ToArray();
        var options = new List<WeatherLocationOption>();
        foreach (var candidate in candidates)
        {
            string city = candidate.GetProperty("city").GetString()!;
            string country = candidate.GetProperty("country_code").GetString()!;
            string? region = candidate.GetProperty("admin1").GetString();
            var sameCity = candidates.Where(value => string.Equals(value.GetProperty("city").GetString(), city, StringComparison.OrdinalIgnoreCase)).ToArray();
            string qualifier;
            if (sameCity.Count(value => value.GetProperty("country_code").GetString() == country) == 1)
            {
                qualifier = country;
            }
            else if (!string.IsNullOrWhiteSpace(region)
                && sameCity.Count(value => string.Equals(value.GetProperty("admin1").GetString(), region, StringComparison.OrdinalIgnoreCase)) == 1)
            {
                qualifier = region;
            }
            else
            {
                // Схема get_weather не позволяет однозначно адресовать такие варианты.
                return [];
            }

            string query = $"{city}, {qualifier}";
            string label = $"{city} — {(string.IsNullOrWhiteSpace(region) ? candidate.GetProperty("country").GetString() : region)} ({country})";
            if (query.Length > 100 || query.Any(char.IsControl) || query.Count(character => character == ',') != 1)
            {
                return [];
            }

            options.Add(new WeatherLocationOption(label.Length > 100 ? label[..97] + "…" : label, query));
        }

        return options;
    }
}
