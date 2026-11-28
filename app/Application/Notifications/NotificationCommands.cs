using ItmoBot.Application.Messaging;
using ItmoBot.Shared.Errors;
using ItmoBot.Shared.Results;

namespace ItmoBot.Application.Notifications;

public sealed class NotificationCommands(INotificationRepository repository, INotificationWeather weather,
    ITelegramGateway telegram, TimeProvider clock)
{
    public async Task<Result<bool>?> HandleAsync(IncomingUpdate update, CancellationToken token)
    {
        string[] parts = update.Text?.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries) ?? [];
        string? command = parts.FirstOrDefault()?.ToLowerInvariant();
        bool cityCallback = update.Callback?.Data.StartsWith("city:", StringComparison.Ordinal) == true;
        if (!cityCallback && command is not ("/city" or "/briefing_on" or "/briefing_off" or "/notifications"))
        {
            return null;
        }

        if (update.ChatId is not { } chat || update.OwnerId is not { } actor || chat != actor || actor <= 0)
        {
            return new Result<bool>.Failure(new AppError(ErrorCode.Unauthorized, "Настройки уведомлений доступны в личном чате."));
        }

        if (cityCallback)
        {
            return await ConfirmAsync(update.Callback!, actor, chat, token);
        }

        if (command == "/city")
        {
            return await ChooseAsync(actor, chat, parts.ElementAtOrDefault(1) ?? "", token);
        }

        if (parts.Length != 1)
        {
            return await ReplyAsync(chat, "Эта команда не принимает аргументы.", token);
        }

        if (command == "/notifications")
        {
            var settings = await repository.GetAsync(actor, token);
            if (settings is Result<NotificationSettings?>.Failure failure)
            {
                return await ReplyAsync(chat, failure.Error.Message, token);
            }

            var saved = ((Result<NotificationSettings?>.Success)settings).Value;
            return await ReplyAsync(chat, $"Город: {saved?.City?.Display() ?? "не выбран"}.\nЧасовой пояс: {saved?.Zone?.Value.Id ?? "не выбран"}.\nСводка в 08:00: {(saved?.Enabled == true ? "включена" : "выключена")}.", token);
        }

        bool enabled = command == "/briefing_on";
        var changed = await repository.SetBriefingAsync(actor, chat, enabled, token);
        string text = changed switch
        {
            Result<bool>.Failure failure => failure.Error.Message,
            Result<bool>.Success { Value: false } => "Сначала задайте часовой пояс через /timezone и подтвердите город через /city.",
            _ => enabled ? "Ежедневная сводка включена. Она придёт в 08:00 по вашему часовому поясу." : "Ежедневная сводка выключена.",
        };
        return await ReplyAsync(chat, text, token);
    }

    private async Task<Result<bool>> ChooseAsync(long actor, long chat, string query, CancellationToken token)
    {
        var result = await weather.FindAsync(query, token);
        if (result is Result<IReadOnlyList<NotificationCity>>.Failure failure)
        {
            return await ReplyAsync(chat, failure.Error.Message, token);
        }

        var cities = ((Result<IReadOnlyList<NotificationCity>>.Success)result).Value;
        if (cities.Count == 0)
        {
            return await ReplyAsync(chat, "Город не найден. Используйте /city Город, Страна или двухбуквенный код страны.", token);
        }

        var choices = await repository.SaveChoicesAsync(actor, chat, cities, clock.GetUtcNow().AddMinutes(5), token);
        if (choices is Result<Guid[]>.Failure saveFailure)
        {
            return await ReplyAsync(chat, saveFailure.Error.Message, token);
        }

        var ids = ((Result<Guid[]>.Success)choices).Value;
        var duplicates = cities.GroupBy(city => city.Display(), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rows = cities.Select((city, index) =>
        {
            string label = city.Display();
            if (duplicates.Contains(label))
            {
                label = FormattableString.Invariant($"{label} ({city.Latitude:0.00}, {city.Longitude:0.00})");
            }

            return (IReadOnlyList<TelegramInlineButton>)new[] { new TelegramInlineButton(Clip(label), $"city:{ids[index]:N}") };
        }).ToArray();
        var sent = await telegram.SendInlineTextAsync(chat, "Подтвердите город для ежедневной погоды. Выбор действует пять минут.",
            new TelegramInlineKeyboard(rows), token);
        return Delivery(sent);
    }

    private async Task<Result<bool>> ConfirmAsync(TelegramCallback callback, long actor, long chat, CancellationToken token)
    {
        await telegram.AnswerCallbackAsync(callback.Id, token);
        if (!Guid.TryParseExact(callback.Data.AsSpan(5), "N", out var id))
        {
            return await ReplyAsync(chat, "Выбор города недоступен. Повторите /city.", token);
        }

        var result = await repository.ConfirmCityAsync(actor, chat, id, clock.GetUtcNow(), token);
        if (result is Result<NotificationCity>.Failure failure)
        {
            return await ReplyAsync(chat, failure.Error.Message, token);
        }

        var city = ((Result<NotificationCity>.Success)result).Value;
        var sent = await ReplyAsync(chat, $"Город подтверждён: {city.Display()}. Команда /briefing_on включает ежедневную сводку.", token);
        if (sent is Result<bool>.Success && callback.MessageId is { } message)
        {
            await telegram.RemoveInlineKeyboardAsync(chat, message, token);
        }

        return sent;
    }

    private string Clip(string text)
    {
        if (text.Length <= 90)
        {
            return text;
        }

        return text[..(char.IsHighSurrogate(text[89]) ? 89 : 90)] + "…";
    }

    private async Task<Result<bool>> ReplyAsync(long chat, string text, CancellationToken token)
    {
        return Delivery(await telegram.SendTextAsync(chat, text, token));
    }

    private Result<bool> Delivery(Result<int> result)
    {
        return result is Result<int>.Failure failure
            ? new Result<bool>.Failure(failure.Error)
            : new Result<bool>.Success(true);
    }
}
