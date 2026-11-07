using System.Text;
using ItmoBot.Application.Commands;
using ItmoBot.Application.Conversations;
using ItmoBot.Application.Messaging;
using ItmoBot.Application.Weather;
using ItmoBot.Infrastructure.PostgreSql;
using ItmoBot.Infrastructure.PostgreSql.Weather;
using ItmoBot.Shared.Results;
using ItmoBot.Tests.Support;
using ItmoBot.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ItmoBot.Tests.Integration.Weather;

[Trait("Category", "Integration")]
public sealed class WeatherSelectionTests
{
    [PostgresFact]
    public async Task HandleAsync_SavedSelectionAfterRestart_UsesStoredCityAndRejectsForeignAndRepeatedClicks()
    {
        // Arrange
        await using var storage = new PostgresTestScope();
        await storage.InitializeAsync();
        Assert.IsType<Result<int>.Success>(await storage.CreateMigrator().ApplyAsync(CancellationToken.None));
        await storage.CreateRepository().LoadAsync(42, CancellationToken.None);
        var telegram = new FakeTelegram();
        var dialogue = new PendingDialogueService();
        var selections = Repository(storage);
        var handler = Handler(selections, telegram, dialogue);
        WeatherLocationOption[] options = [new("Ханты-Мансийский АО", "Сургут, Ханты-Мансийский АО"), new("Самарская область", "Сургут, Самарская область")];
        await handler.ShowAsync(new IncomingUpdate(10, 42, "Погода в Сургуте", 42), options, CancellationToken.None);
        var keyboard = Assert.Single(telegram.InlineKeyboards);
        var button = keyboard.Rows[1][0];
        var callback = new IncomingUpdate(11, 42, null, 42, new TelegramCallback("callback", button.Data, 1));
        handler = Handler(Repository(storage), telegram, dialogue);

        // Act
        var foreign = await handler.HandleAsync(callback with
        {
            OwnerId = 84
        }, CancellationToken.None);
        int callsAfterForeign = dialogue.Calls;
        var accepted = await handler.HandleAsync(callback, CancellationToken.None);
        var repeated = await handler.HandleAsync(callback with
        {
            Id = 12
        }, CancellationToken.None);

        // Assert
        Assert.IsType<Result<bool>.Failure>(foreign);
        Assert.Equal(0, callsAfterForeign);
        Assert.IsType<Result<bool>.Success>(accepted);
        Assert.IsType<Result<bool>.Failure>(repeated);
        Assert.Equal(1, dialogue.Calls);
        Assert.Equal("Сургут, Самарская область", dialogue.LastContext!.SelectedWeatherQuery);
        Assert.Equal(42, dialogue.LastContext.Owner);
        Assert.Single(telegram.ClearedKeyboards);
        Assert.Equal(3, telegram.AnsweredCallbacks.Count);
        Assert.All(keyboard.Rows.SelectMany(row => row), value => Assert.InRange(Encoding.UTF8.GetByteCount(value.Data), 1, 64));
        Assert.Equal("Самарская область", button.Label);
    }

    [PostgresFact]
    public async Task TakeAsync_ConcurrentClicks_OnlyOneConsumesSelectionAndResetInvalidatesOldRevision()
    {
        // Arrange
        await using var storage = new PostgresTestScope();
        await storage.InitializeAsync();
        await storage.CreateMigrator().ApplyAsync(CancellationToken.None);
        var conversations = storage.CreateRepository();
        await conversations.LoadAsync(42, CancellationToken.None);
        var selections = Repository(storage);
        WeatherLocationOption[] options = [new("A", "Город, A"), new("B", "Город, B")];
        var saved = Assert.IsType<Result<WeatherSelection>.Success>(await selections.SaveAsync(42, 42, options, CancellationToken.None)).Value;

        // Act
        var attempts = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => selections.TakeAsync(saved.Id, 42, 42, 0, CancellationToken.None)));
        var next = Assert.IsType<Result<WeatherSelection>.Success>(await selections.SaveAsync(42, 42, options, CancellationToken.None)).Value;
        await conversations.ResetAsync(42, CancellationToken.None);
        var afterReset = await selections.TakeAsync(next.Id, 42, 42, 0, CancellationToken.None);

        // Assert
        Assert.Single(attempts.OfType<Result<string>.Success>());
        Assert.Equal(2, attempts.OfType<Result<string>.Failure>().Count());
        Assert.IsType<Result<string>.Failure>(afterReset);
    }

    [PostgresFact]
    public async Task TakeAsync_ExpiredMalformedAndWrongChat_DoesNotConsumeOwnersValidOption()
    {
        // Arrange
        await using var storage = new PostgresTestScope();
        await storage.InitializeAsync();
        await storage.CreateMigrator().ApplyAsync(CancellationToken.None);
        await storage.CreateRepository().LoadAsync(42, CancellationToken.None);
        await storage.CreateRepository().LoadAsync(84, CancellationToken.None);
        var selections = Repository(storage);
        WeatherLocationOption[] options = [new("A", "Город, A"), new("B", "Город, B")];
        var saved = Assert.IsType<Result<WeatherSelection>.Success>(await selections.SaveAsync(42, 42, options, CancellationToken.None)).Value;

        // Act
        var wrongChat = await selections.TakeAsync(saved.Id, 42, 84, 0, CancellationToken.None);
        var invalidIndex = await selections.TakeAsync(saved.Id, 42, 42, -1, CancellationToken.None);
        var outOfBounds = await selections.TakeAsync(saved.Id, 42, 42, 2, CancellationToken.None);
        var valid = await selections.TakeAsync(saved.Id, 42, 42, 1, CancellationToken.None);
        var next = Assert.IsType<Result<WeatherSelection>.Success>(await selections.SaveAsync(42, 42, options, CancellationToken.None)).Value;
        await using var expire = storage.Source.CreateCommand("UPDATE weather_selections SET expires_at = clock_timestamp() - interval '1 second'");
        await expire.ExecuteNonQueryAsync();
        var expired = await selections.TakeAsync(next.Id, 42, 42, 0, CancellationToken.None);

        // Assert
        Assert.IsType<Result<string>.Failure>(wrongChat);
        Assert.IsType<Result<string>.Failure>(invalidIndex);
        Assert.IsType<Result<string>.Failure>(outOfBounds);
        Assert.Equal("Город, B", Assert.IsType<Result<string>.Success>(valid).Value);
        Assert.IsType<Result<string>.Failure>(expired);
    }

    [PostgresFact]
    public async Task HandleAsync_AmbiguousDialogueReply_ShowsButtonsAndRoutesWeatherCallback()
    {
        // Arrange
        await using var storage = new PostgresTestScope();
        await storage.InitializeAsync();
        await storage.CreateMigrator().ApplyAsync(CancellationToken.None);
        var conversations = storage.CreateRepository();
        await conversations.LoadAsync(42, CancellationToken.None);
        var telegram = new FakeTelegram();
        var dialogue = new PendingDialogueService
        {
            WeatherOptions = [new("Ханты-Мансийский АО", "Сургут, Ханты-Мансийский АО"), new("Самарская область", "Сургут, Самарская область")],
        };
        var coordinator = new ConversationLock();
        var menu = new BotMenu();
        var sender = new TelegramTextSender(telegram, new TelegramReplyFormatter(), menu, NullLogger.Instance);
        var selections = new WeatherSelectionHandler(Repository(storage), coordinator, dialogue, telegram, sender,
            new UserErrorPresenter(), NullLogger.Instance);
        var handler = new AiMessageHandler(coordinator, new BotCommandParser(menu),
            new BotCommandHandler(conversations, new CommandReplyFormatter("test/model")), dialogue, sender,
            new ItmoBot.Infrastructure.Telegram.WelcomeImageSender(telegram, menu), new UserErrorPresenter(), NullLogger.Instance,
            weatherSelections: selections);

        // Act
        var shown = await handler.HandleAsync(new IncomingUpdate(1, 42, "Погода в Сургуте", 42), CancellationToken.None);
        var keyboard = Assert.Single(telegram.InlineKeyboards);
        dialogue.WeatherOptions = null;
        var answered = await handler.HandleAsync(new IncomingUpdate(2, 42, null, 42,
            new TelegramCallback("weather_callback", keyboard.Rows[1][0].Data, 1)), CancellationToken.None);

        // Assert
        Assert.IsType<Result<bool>.Success>(shown);
        Assert.IsType<Result<bool>.Success>(answered);
        Assert.Equal(2, dialogue.Calls);
        Assert.Equal("Сургут, Самарская область", dialogue.LastContext!.SelectedWeatherQuery);
        Assert.Contains(telegram.Sent, value => value.Item2.Contains("В каком регионе", StringComparison.Ordinal));
        Assert.Single(telegram.ClearedKeyboards);
    }

    private PostgresWeatherSelectionRepository Repository(PostgresTestScope storage)
    {
        return new PostgresWeatherSelectionRepository(new PostgresOperationExecutor(storage.Source, new PostgresErrorMapper(), NullLogger.Instance));
    }

    private WeatherSelectionHandler Handler(IWeatherSelectionRepository repository, FakeTelegram telegram, PendingDialogueService dialogue)
    {
        var sender = new TelegramTextSender(telegram, new TelegramReplyFormatter(), new BotMenu(), NullLogger.Instance);
        return new WeatherSelectionHandler(repository, new ConversationLock(), dialogue, telegram, sender, new UserErrorPresenter(), NullLogger.Instance);
    }
}
