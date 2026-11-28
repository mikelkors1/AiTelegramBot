namespace ItmoBot.Application.Notifications;

public sealed record class NotificationReminder(DateTimeOffset Due, string Text);
