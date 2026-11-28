using ItmoBot.Application.Agent.Models;

namespace ItmoBot.Application.Notifications;

public sealed record class NotificationSettings(long Actor, long Destination, UserTimeZone? Zone, NotificationCity? City, bool Enabled);
