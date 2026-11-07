using ItmoBot.Mcp.Weather.Models;
using ItmoBot.Mcp.Weather.ResultTypes;

namespace ItmoBot.Mcp.Weather;

public sealed class LocationSelector(LocationTextNormalizer normalizer)
{
    public LocationResolutionResult SelectLocation(LocationSearchQuery query, IReadOnlyList<WeatherLocation> candidates)
    {
        var matching = candidates.Where(location => MatchesQualifier(query, location))
            .DistinctBy(location => (normalizer.NormalizeName(location.CityName), location.CountryCode,
                normalizer.NormalizeName(location.AdministrativeArea ?? ""), location.Coordinates, location.TimeZone.Value.Id))
            .ToArray();
        if (query.Qualifier is not null && matching.Length == 0)
        {
            return new LocationResolutionResult.Failure(new WeatherError(WeatherErrorCode.InvalidArguments,
                "Уточнение страны или области не распознано. Укажите ISO-код страны или область из вариантов поиска.", Retryable: false));
        }

        if (matching.Length == 0)
        {
            return new LocationResolutionResult.NotFound();
        }

        string city = normalizer.NormalizeName(query.SearchText.Split(',')[0].Trim());
        var exact = matching.Where(location => normalizer.NormalizeName(location.CityName) == city).ToArray();
        if (exact.Length > 0)
        {
            matching = exact;
        }

        matching = CollapseNearbyDuplicates(matching);

        if (candidates.Count >= 100 && matching.Length == 1)
        {
            return new LocationResolutionResult.Failure(new WeatherError(WeatherErrorCode.InvalidArguments,
                "Поиск вернул слишком много совпадений. Уточните страну или область.", Retryable: false));
        }

        return matching.Length == 1
            ? new LocationResolutionResult.Success(matching[0])
            : new LocationResolutionResult.Ambiguous(Array.AsReadOnly(matching));
    }

    private WeatherLocation[] CollapseNearbyDuplicates(WeatherLocation[] locations)
    {
        var groups = new List<List<WeatherLocation>>();
        foreach (var location in locations.OrderBy(value => value.Coordinates.Latitude).ThenBy(value => value.Coordinates.Longitude))
        {
            var group = groups.FirstOrDefault(values => values.All(value => IsNearbyDuplicate(value, location)));
            if (group is null)
            {
                groups.Add([location]);
            }
            else
            {
                group.Add(location);
            }
        }

        // Представитель выбирается по координатам, независимо от порядка ответа API.
        return groups.Select(group => group[0]).ToArray();
    }

    private bool IsNearbyDuplicate(WeatherLocation first, WeatherLocation second)
    {
        if (normalizer.NormalizeName(first.CityName) != normalizer.NormalizeName(second.CityName)
            || first.CountryCode != second.CountryCode
            || normalizer.NormalizeName(first.AdministrativeArea ?? "") != normalizer.NormalizeName(second.AdministrativeArea ?? "")
            || first.TimeZone.Value.Id != second.TimeZone.Value.Id)
        {
            return false;
        }

        const double radians = Math.PI / 180;
        double latitude = (second.Coordinates.Latitude - first.Coordinates.Latitude) * radians;
        double longitude = (second.Coordinates.Longitude - first.Coordinates.Longitude) * radians;
        double haversine = Math.Pow(Math.Sin(latitude / 2), 2)
            + Math.Cos(first.Coordinates.Latitude * radians) * Math.Cos(second.Coordinates.Latitude * radians)
            * Math.Pow(Math.Sin(longitude / 2), 2);
        double distanceKm = 6371 * 2 * Math.Asin(Math.Sqrt(Math.Clamp(haversine, 0, 1)));
        return distanceKm <= 1;
    }

    private bool MatchesQualifier(LocationSearchQuery query, WeatherLocation location)
    {
        if (query.CountryFilter is not null && query.CountryFilter != location.CountryCode)
        {
            return false;
        }

        if (query.Qualifier is null)
        {
            return true;
        }

        var expected = normalizer.NormalizeName(query.Qualifier);
        return normalizer.NormalizeName(location.CountryName) == expected
            || normalizer.NormalizeName(location.AdministrativeArea ?? "") == expected;
    }
}
