namespace ItmoBot.Application.Notifications;

public sealed record class NotificationCity(string Name, string Country, string? Region, double Latitude, double Longitude)
{
    public string Display()
    {
        return string.Join(", ", new[] { Name, Region, Country }.Where(value => !string.IsNullOrWhiteSpace(value)));
    }
}
