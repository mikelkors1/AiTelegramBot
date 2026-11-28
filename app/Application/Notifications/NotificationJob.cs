namespace ItmoBot.Application.Notifications;

public sealed record class NotificationJob(string EventId, long Actor, long Destination, string Kind, DateTimeOffset Due,
    DateTimeOffset Expires, string? Body, int Attempts = 0, Guid? Lease = null);
