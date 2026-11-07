using System.Text.Json;
using ItmoBot.Application.Weather;
using Xunit;

namespace ItmoBot.Tests.Unit.Weather;

public sealed class WeatherOptionsFactoryTests
{
    [Theory]
    [InlineData("RU", "Самарская область", 2)]
    [InlineData("KZ", "Самарская область", 2)]
    [InlineData("RU", "Ханты-Мансийский АО", 0)]
    public void Create_AmbiguousCities_UsesOnlyUnambiguousServerQualifiers(string secondCountry, string secondRegion, int count)
    {
        // Arrange
        var candidates = new[]
        {
            new { city = "Сургут", country = "Россия", country_code = "RU", admin1 = "Ханты-Мансийский АО" },
            new { city = "Сургут", country = "Страна", country_code = secondCountry, admin1 = secondRegion },
        };
        var data = JsonSerializer.SerializeToElement(new
        {
            candidates
        });

        // Act
        var options = new WeatherOptionsFactory().Create(data);

        // Assert
        Assert.Equal(count, options.Count);
        if (count > 0)
        {
            Assert.Equal(secondCountry == "RU" ? "Сургут, Самарская область" : "Сургут, KZ", options[1].Query);
            Assert.Contains(secondRegion, options[1].Label);
        }
    }
}
