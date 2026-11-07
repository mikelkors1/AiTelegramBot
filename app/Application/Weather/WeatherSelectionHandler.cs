using System.Globalization;
using ItmoBot.Application.AgentLoop;
using ItmoBot.Application.Conversations;
using ItmoBot.Application.Messaging;
using ItmoBot.Shared.Errors;
using ItmoBot.Shared.Results;

namespace ItmoBot.Application.Weather;

public sealed class WeatherSelectionHandler(IWeatherSelectionRepository selections, ConversationLock conversations,
    IDialogueService dialogue, ITelegramGateway telegram, TelegramTextSender sender, UserErrorPresenter errors, ILogger logger)
{
    public async Task<Result<bool>> ShowAsync(IncomingUpdate update, IReadOnlyList<WeatherLocationOption> options, CancellationToken token)
    {
        if (update.OwnerId is not { } owner || update.ChatId is not { } chat)
        {
            return new Result<bool>.Failure(new AppError(ErrorCode.Unauthorized, "Не удалось проверить отправителя."));
        }

        var saved = await selections.SaveAsync(owner, chat, options, token);
        if (saved is Result<WeatherSelection>.Failure failure)
        {
            return new Result<bool>.Failure(failure.Error);
        }

        var selection = ((Result<WeatherSelection>.Success)saved).Value;
        var rows = selection.Options.Select((option, index) => (IReadOnlyList<TelegramInlineButton>)new[]
        {
            new TelegramInlineButton(option.Label, $"weather:{selection.Id:N}:{index.ToString(CultureInfo.InvariantCulture)}"),
        }).ToArray();
        var sent = await telegram.SendInlineTextAsync(chat, "📍 В каком регионе посмотреть погоду? Выберите нужный город:",
            new TelegramInlineKeyboard(rows), token);
        return sent is Result<int>.Failure sendFailure
            ? new Result<bool>.Failure(sendFailure.Error)
            : new Result<bool>.Success(true);
    }

    public async Task<Result<bool>> HandleAsync(IncomingUpdate update, CancellationToken token)
    {
        if (update.Callback is not { } callback || update.ChatId is not { } chat)
        {
            return new Result<bool>.Success(false);
        }

        using (var acknowledgment = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            acknowledgment.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                var answered = await telegram.AnswerCallbackAsync(callback.Id, acknowledgment.Token);
                if (answered is Result.Failure answerFailure)
                {
                    logger.LogWarning("Не удалось подтвердить кнопку выбора города: {Code}.", answerFailure.Error.Code);
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                logger.LogWarning("Истёк срок ответа на кнопку выбора города.");
            }
        }

        var parts = callback.Data.Split(':');
        if (update.OwnerId is not { } owner || parts.Length != 3 || parts[0] != "weather"
            || !Guid.TryParseExact(parts[1], "N", out var id)
            || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int index))
        {
            return await ReportAsync(chat, new AppError(ErrorCode.InvalidCallback, "Неизвестный выбор города. Запросите погоду заново."), token);
        }

        await using var acquired = await conversations.AcquireAsync(chat, token);
        var taken = await selections.TakeAsync(id, owner, chat, index, token);
        if (taken is Result<string>.Failure takeFailure)
        {
            return await ReportAsync(chat, takeFailure.Error, token);
        }

        string query = ((Result<string>.Success)taken).Value;
        if (callback.MessageId is { } message)
        {
            using var cleanup = CancellationTokenSource.CreateLinkedTokenSource(token);
            cleanup.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                var removed = await telegram.RemoveInlineKeyboardAsync(chat, message, cleanup.Token);
                if (removed is Result.Failure removeFailure)
                {
                    logger.LogWarning("Не удалось убрать кнопки выбора города: {Code}.", removeFailure.Error.Code);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                logger.LogWarning("Не удалось убрать кнопки выбора города.");
            }
        }

        var result = await dialogue.RespondAsync(chat, $"Покажи текущую погоду: {query}.", token,
            new AgentTurnContext(owner, chat, update.Id, SelectedWeatherQuery: query));
        if (result is Result<DialogueReply>.Failure failure)
        {
            return await ReportAsync(chat, failure.Error, token);
        }

        var reply = ((Result<DialogueReply>.Success)result).Value;
        if (reply.WeatherOptions is { Count: > 1 } options)
        {
            return await ShowAsync(update, options, token);
        }

        var delivered = await sender.SendAsync(chat, reply.Response.Text, token);
        return delivered is TextDeliveryResult.Failure deliveryFailure
            ? new Result<bool>.Failure(deliveryFailure.Error)
            : new Result<bool>.Success(true);
    }

    private async Task<Result<bool>> ReportAsync(long chat, AppError error, CancellationToken token)
    {
        string text = error.Code == ErrorCode.InvalidCallback
            ? "Выбор города недоступен, уже использован или устарел. Отправьте запрос погоды заново."
            : errors.Format(error);
        var result = await sender.SendAsync(chat, text, token);
        return new Result<bool>.Failure(result is TextDeliveryResult.Failure failure ? failure.Error : error);
    }
}
