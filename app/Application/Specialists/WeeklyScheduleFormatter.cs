using System.Globalization;
using System.Text.Json;

namespace ItmoBot.Application.Specialists;

internal sealed class WeeklyScheduleFormatter
{
    public string? Format(string payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 8 });
            var week = document.RootElement;
            if (week.GetProperty("source").GetString() != "repository_schedule"
                || !TryDate(week.GetProperty("week_start"), out var start)
                || !TryDate(week.GetProperty("week_end"), out var end)
                || end.DayNumber - start.DayNumber != 6)
            {
                return null;
            }

            var days = week.GetProperty("days");
            if (days.GetArrayLength() > 7)
            {
                return null;
            }

            var lines = new List<string>();
            foreach (var day in days.EnumerateArray())
            {
                if (!TryDate(day.GetProperty("date"), out var date) || date < start || date > end)
                {
                    return null;
                }

                foreach (var lesson in day.GetProperty("lessons").EnumerateArray().Take(6))
                {
                    string from = lesson.GetProperty("start").GetString()!;
                    string to = lesson.GetProperty("end").GetString()!;
                    string? title = lesson.GetProperty("title").GetString();
                    string? location = lesson.GetProperty("location").GetString();
                    if (!TimeOnly.TryParseExact(from, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                        || !TimeOnly.TryParseExact(to, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                        || string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(location))
                    {
                        return null;
                    }

                    lines.Add(FormattableString.Invariant($"{date:dd.MM} · {from}–{to} · {Clip(title, 72)} · {Clip(location, 52)}"));
                }
            }

            string content = lines.Count == 0 ? "На эту неделю занятий нет." : string.Join("\n", lines);
            return FormattableString.Invariant($"📚 Занятия · {start:dd.MM.yyyy}–{end:dd.MM.yyyy}\n\n{content}\n\nИсточник: расписание репозитория.");
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
    }

    private bool TryDate(JsonElement value, out DateOnly date)
    {
        return DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    private string Clip(string value, int max)
    {
        return value.Length <= max ? value : value[..(char.IsHighSurrogate(value[max - 1]) ? max - 1 : max)] + "…";
    }
}
