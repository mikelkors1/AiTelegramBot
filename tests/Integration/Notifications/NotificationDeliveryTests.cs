using ItmoBot.Application.Notifications;
using ItmoBot.Application.Specialists;
using ItmoBot.Application.Mcp;
using ItmoBot.Application.Tracing;
using ItmoBot.Infrastructure.PostgreSql.Notifications;
using ItmoBot.Infrastructure.PostgreSql.Tracing;
using ItmoBot.Infrastructure.PostgreSql;
using ItmoBot.Shared.Errors;
using ItmoBot.Shared.Results;
using ItmoBot.Tests.Support;
using ItmoBot.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ItmoBot.Tests.Integration.Notifications;

[Trait("Category", "Integration")]
public sealed class NotificationDeliveryTests
{
    [PostgresFact]
    public async Task TickAsync_DueConfirmedReminders_QueuesOnceAndSkipsExpiredAndFuture()
    {
        // Arrange
        await using var fixture = new ReminderSchemaFixture();
        await fixture.InitializeAsync();
        await fixture.ConfirmAsync();
        await fixture.CreateReminderAsync();
        var clock = Clock(new DateTimeOffset(2030, 1, 2, 14, 59, 59, TimeSpan.Zero));
        var store = Store(fixture.Storage);
        var telegram = new FakeTelegram();
        var worker = Worker(fixture.Storage, store, telegram, clock);

        // Act
        await worker.TickAsync(CancellationToken.None);
        Assert.Empty(telegram.Sent);
        clock.Advance(TimeSpan.FromMinutes(15).Add(TimeSpan.FromSeconds(1)));
        await Task.WhenAll(store.PrepareRemindersAsync(clock.GetUtcNow(), CancellationToken.None),
            Store(fixture.Storage).PrepareRemindersAsync(clock.GetUtcNow(), CancellationToken.None));
        await worker.TickAsync(CancellationToken.None);
        await worker.TickAsync(CancellationToken.None);

        // Assert
        await using var count = fixture.Storage.Source.CreateCommand("SELECT count(*) FROM notification_jobs");
        Assert.Equal(1L, await count.ExecuteScalarAsync());
        Assert.Equal(42, Assert.Single(telegram.Sent).Item1);
        Assert.Contains("с задержкой", telegram.Sent[0].Item2);
        var traces = new PostgresTraceRepository(Executor(fixture.Storage));
        var trace = Assert.IsType<Result<BotTrace?>.Success>(await traces.ReadAsync(42, null, CancellationToken.None)).Value!;
        Assert.Equal("reminder_delivery", trace.Kind);
        Assert.Contains(trace.Stages, stage => stage.Operation == "send_notification");
        Assert.Null(Assert.IsType<Result<BotTrace?>.Success>(await traces.ReadAsync(84, trace.TraceId, CancellationToken.None)).Value);
        Assert.DoesNotContain("Проверить расписание", System.Text.Json.JsonSerializer.Serialize(trace.Stages));
    }

    [PostgresFact]
    public async Task TickAsync_TemporaryAndPermanentErrors_RetriesUpToThreeAndRecoversLease()
    {
        // Arrange
        await using var fixture = new ReminderSchemaFixture();
        await fixture.InitializeAsync();
        await fixture.ConfirmAsync();
        await fixture.CreateReminderAsync();
        var clock = Clock(new DateTimeOffset(2030, 1, 2, 15, 0, 0, TimeSpan.Zero));
        var store = Store(fixture.Storage);
        await store.PrepareRemindersAsync(clock.GetUtcNow(), CancellationToken.None);
        Assert.NotNull(Assert.IsType<Result<NotificationJob?>.Success>(await store.ClaimAsync(clock.GetUtcNow(), CancellationToken.None)).Value);
        var telegram = new FakeTelegram
        {
            SendFailure = (_, _, count) => new AppError(ErrorCode.TelegramUnavailable, "Недоступно", IsRetryable: count == 1),
        };
        var restarted = Worker(fixture.Storage, Store(fixture.Storage), telegram, clock);

        // Act
        await restarted.TickAsync(CancellationToken.None);
        Assert.Equal(0, telegram.SendCalls);
        clock.Advance(TimeSpan.FromSeconds(90));
        await restarted.TickAsync(CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(60));
        await restarted.TickAsync(CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(90));
        await restarted.TickAsync(CancellationToken.None);

        // Assert
        Assert.Equal(2, telegram.SendCalls);
        await using var command = fixture.Storage.Source.CreateCommand("SELECT status || ':' || attempts FROM notification_jobs");
        Assert.Equal("failed:3", await command.ExecuteScalarAsync());
    }

    [PostgresFact]
    public async Task TickAsync_ExpiredReminderAndEnabledBriefing_PreparesOnePartialBriefingByLocalDay()
    {
        // Arrange
        await using var fixture = new ReminderSchemaFixture();
        await fixture.InitializeAsync();
        await fixture.ConfirmAsync();
        await fixture.CreateReminderAsync();
        var clock = Clock(new DateTimeOffset(2030, 1, 2, 5, 0, 0, TimeSpan.Zero));
        var store = Store(fixture.Storage);
        var city = new NotificationCity("Казань", "Россия", "Татарстан", 55.79, 49.12);
        var ids = Assert.IsType<Result<Guid[]>.Success>(await store.SaveChoicesAsync(42, 42, [city], clock.GetUtcNow().AddMinutes(5), CancellationToken.None)).Value;
        Assert.False(Assert.IsType<Result<bool>.Success>(await store.SetBriefingAsync(42, 42, true, CancellationToken.None)).Value);
        Assert.IsType<Result<NotificationCity>.Failure>(await store.ConfirmCityAsync(42, 84, ids[0], clock.GetUtcNow(), CancellationToken.None));
        Assert.IsType<Result<NotificationCity>.Success>(await store.ConfirmCityAsync(42, 42, ids[0], clock.GetUtcNow(), CancellationToken.None));
        var telegram = new FakeTelegram();
        var worker = Worker(fixture.Storage, store, telegram, clock);

        // Act
        await worker.TickAsync(CancellationToken.None);
        Assert.Empty(telegram.Sent);
        Assert.True(Assert.IsType<Result<bool>.Success>(await store.SetBriefingAsync(42, 42, true, CancellationToken.None)).Value);
        clock.Advance(TimeSpan.FromHours(1));
        await worker.TickAsync(CancellationToken.None);
        await worker.TickAsync(CancellationToken.None);
        clock.Advance(TimeSpan.FromHours(10).Add(TimeSpan.FromMinutes(16)));
        await worker.TickAsync(CancellationToken.None);

        // Assert
        var message = Assert.Single(telegram.Sent);
        Assert.Equal(42, message.Item1);
        Assert.Contains("Подготовлена в 09:00 (Europe/Moscow)", message.Item2);
        Assert.Contains("Проверить расписание", message.Item2);
        Assert.Contains("Занятий нет.", message.Item2);
        Assert.Contains("Учебные материалы временно недоступны.", message.Item2);
        Assert.Contains("Не удалось получить данные о погоде", message.Item2);
        await using var command = fixture.Storage.Source.CreateCommand("SELECT status FROM notification_jobs WHERE kind = 'reminder_delivery'");
        Assert.Equal("missed", await command.ExecuteScalarAsync());
    }

    [PostgresFact]
    public async Task TickAsync_ThreeConsecutiveTemporaryErrors_LeavesJobFailedWithoutFourthAttempt()
    {
        // Arrange
        await using var fixture = new ReminderSchemaFixture();
        await fixture.InitializeAsync();
        await fixture.ConfirmAsync();
        await fixture.CreateReminderAsync();
        var clock = Clock(new DateTimeOffset(2030, 1, 2, 15, 0, 0, TimeSpan.Zero));
        var telegram = new FakeTelegram
        {
            SendFailure = (_, _, _) => new AppError(ErrorCode.TelegramUnavailable, "Недоступно", IsRetryable: true),
        };
        var worker = Worker(fixture.Storage, Store(fixture.Storage), telegram, clock);

        // Act
        await worker.TickAsync(CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(30));
        await worker.TickAsync(CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(60));
        await worker.TickAsync(CancellationToken.None);
        clock.Advance(TimeSpan.FromMinutes(3));
        await worker.TickAsync(CancellationToken.None);

        // Assert
        Assert.Equal(3, telegram.SendCalls);
        await using var command = fixture.Storage.Source.CreateCommand("SELECT status || ':' || attempts FROM notification_jobs");
        Assert.Equal("failed:3", await command.ExecuteScalarAsync());
    }

    private NotificationWorker Worker(PostgresTestScope storage, INotificationRepository repository, FakeTelegram telegram, TimeProvider clock)
    {
        var mcp = new AgentLoopFixture().Runtime;
        var briefing = new BriefingService(repository, mcp, new ToolSchemaValidator(), new SpecialistPolicy(), new StubNotificationWeather(), clock);
        return new NotificationWorker(repository, telegram, briefing, clock, NullLogger.Instance,
            new TraceJournal(new PostgresTraceRepository(Executor(storage)), clock, NullLogger.Instance));
    }

    private PostgresOperationExecutor Executor(PostgresTestScope storage)
    {
        return new PostgresOperationExecutor(storage.Source, new PostgresErrorMapper(), NullLogger.Instance);
    }

    private PostgresNotificationRepository Store(PostgresTestScope storage)
    {
        return new PostgresNotificationRepository(Executor(storage));
    }

    private ManualTimeProvider Clock(DateTimeOffset now)
    {
        var clock = new ManualTimeProvider();
        clock.Advance(now - DateTimeOffset.UnixEpoch);
        return clock;
    }
}
