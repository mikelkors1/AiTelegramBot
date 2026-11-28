using ItmoBot.Application.Messaging;
using ItmoBot.Application.Tracing;
using ItmoBot.Shared.Results;
using NodaTime;

namespace ItmoBot.Application.Notifications;

public sealed class NotificationWorker(INotificationRepository repository, ITelegramGateway telegram,
    BriefingService briefing, TimeProvider clock, ILogger logger, TraceJournal traces)
{
    public async Task RunAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15), clock);
        do
        {
            try
            {
                await TickAsync(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                logger.LogWarning("Ошибка фоновой обработки уведомлений.");
            }
        }
        while (await timer.WaitForNextTickAsync(token));
    }

    public async Task TickAsync(CancellationToken token)
    {
        var now = clock.GetUtcNow();
        await repository.PrepareRemindersAsync(now, token);
        if (await repository.GetEnabledAsync(token) is Result<IReadOnlyList<NotificationSettings>>.Success enabled)
        {
            foreach (var settings in enabled.Value)
            {
                if (settings.Zone is not { } zone || settings.City is null)
                {
                    continue;
                }

                var local = Instant.FromDateTimeOffset(now).InZone(zone.Value);
                var due = zone.Value.AtLeniently(local.Date.At(new LocalTime(8, 0))).ToDateTimeOffset();
                if (now >= due && now <= due.AddHours(1))
                {
                    string id = FormattableString.Invariant($"b:{settings.Actor}:{local.Year:D4}-{local.Month:D2}-{local.Day:D2}");
                    await repository.EnqueueAsync(new NotificationJob(id, settings.Actor, settings.Destination, "daily_briefing",
                        due, due.AddHours(1), null), token);
                }
            }
        }

        for (int index = 0; index < 20; index++)
        {
            if (await repository.ClaimAsync(clock.GetUtcNow(), token) is not Result<NotificationJob?>.Success { Value: { } job })
            {
                return;
            }

            await traces.RunAsync(job.Actor, job.Kind, async () =>
            {
                await DeliverAsync(job, token);
                return true;
            }, token);
        }
    }

    private async Task DeliverAsync(NotificationJob job, CancellationToken token)
    {
        var now = clock.GetUtcNow();
        string text = $"🔔 Напоминание{(now > job.Due ? " (с задержкой)" : "")}\n\n{job.Body}";
        if (job.Kind == "daily_briefing")
        {
            var settings = await repository.GetAsync(job.Actor, token);
            if (settings is Result<NotificationSettings?>.Failure failure)
            {
                await FailureAsync(job, failure.Error.Code.ToString(), failure.Error.IsRetryable, token);
                return;
            }

            if (settings is not Result<NotificationSettings?>.Success { Value: { Enabled: true, City: not null, Zone: not null } allowed }
                || allowed.Destination != job.Destination
                || Instant.FromDateTimeOffset(job.Due).InZone(allowed.Zone!.Value).TimeOfDay != new LocalTime(8, 0))
            {
                await repository.FinishAsync(job, "cancelled", now, null, token);
                return;
            }

            text = await briefing.ComposeAsync(allowed, job.Due, token);
            var current = await repository.GetAsync(job.Actor, token);
            if (current is Result<NotificationSettings?>.Failure unavailable)
            {
                await FailureAsync(job, unavailable.Error.Code.ToString(), unavailable.Error.IsRetryable, token);
                return;
            }

            if (current is not Result<NotificationSettings?>.Success { Value: { } after } || after != allowed)
            {
                await repository.FinishAsync(job, "cancelled", clock.GetUtcNow(), null, token);
                return;
            }
        }

        if (clock.GetUtcNow() > job.Expires)
        {
            await repository.FinishAsync(job, "missed", clock.GetUtcNow(), null, token);
            return;
        }

        using var span = traces.Start("telegram", "send_notification");
        var sent = await telegram.SendTextAsync(job.Destination, text, token);
        if (sent is Result<int>.Failure failed)
        {
            span?.Fail(failed.Error.Code.ToString());
            await FailureAsync(job, failed.Error.Code.ToString(), failed.Error.IsRetryable, token);
            return;
        }

        // Saving the outcome gets a small independent deadline after a successful send.
        using var finish = new CancellationTokenSource(TimeSpan.FromSeconds(5), clock);
        var saved = await repository.FinishAsync(job, "sent", clock.GetUtcNow(), null, finish.Token);
        if (saved is not Result<bool>.Success { Value: true })
        {
            span?.Fail("delivery_state_not_saved");
            logger.LogWarning("Не удалось зафиксировать состояние отправленного уведомления.");
        }
    }

    private async Task FailureAsync(NotificationJob job, string code, bool retryable, CancellationToken token)
    {
        var next = clock.GetUtcNow().AddSeconds(job.Attempts * 30);
        bool retry = retryable && job.Attempts < 3 && next <= job.Expires;
        await repository.FinishAsync(job, retry ? "pending" : "failed", next, code, token);
    }
}
