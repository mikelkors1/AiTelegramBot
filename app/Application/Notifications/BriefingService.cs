using ItmoBot.Application.Tracing;
using System.Text.Json;
using ItmoBot.Application.Llm;
using ItmoBot.Application.Mcp;
using ItmoBot.Application.Specialists;
using ItmoBot.Shared.Results;
using NodaTime;

namespace ItmoBot.Application.Notifications;

public sealed class BriefingService(INotificationRepository repository, IMcpRuntime mcp,
    ToolSchemaValidator schemas, SpecialistPolicy policy, INotificationWeather weather, TimeProvider clock, TraceJournal? traces = null)
{
    public async Task<string> ComposeAsync(NotificationSettings settings, DateTimeOffset due, CancellationToken token)
    {
        var zone = settings.Zone!;
        var day = Instant.FromDateTimeOffset(due).InZone(zone.Value).Date;
        var date = new DateOnly(day.Year, day.Month, day.Day);
        var start = zone.Value.AtLeniently(day.AtMidnight()).ToDateTimeOffset();
        var end = zone.Value.AtLeniently(day.PlusDays(1).AtMidnight()).ToDateTimeOffset();

        var lessons = SectionAsync("schedule", ct => ScheduleAsync(date, ct), token);
        var reminders = SectionAsync("reminders", ct => RemindersAsync(settings, start, end, ct), token);
        var current = SectionAsync("lifestyle", async ct => await weather.CurrentAsync(settings.City!, ct) is Result<string>.Success success
            ? success.Value : "Не удалось получить данные о погоде.", token);
        var focus = SectionAsync("knowledge", ct => FocusAsync(date, ct), token);
        await Task.WhenAll(lessons, reminders, current, focus);
        string text = FormattableString.Invariant($"""
            ☀️ Утренняя сводка · {date:dd.MM.yyyy}
            Подготовлена в {zone.ConvertInstant(clock.GetUtcNow()):HH:mm} ({zone.Value.Id}).

            📚 Занятия
            {await lessons}

            🔔 Напоминания
            {await reminders}

            🌤 Погода
            {await current}

            🎯 Учебный фокус
            {await focus}
            """);
        return text;
    }

    private async Task<string> ScheduleAsync(DateOnly day, CancellationToken token)
    {
        var value = await ReadAsync(AgentTarget.Schedule, "get_schedule",
            JsonSerializer.SerializeToElement(new
            {
                date = day
            }), token);
        if (value is null || !value.Value.TryGetProperty("lessons", out var lessons))
        {
            return "Не удалось получить расписание.";
        }

        var items = lessons.EnumerateArray().Take(6).Select(x =>
            $"{x.GetProperty("start").GetString()}–{x.GetProperty("end").GetString()} · {Clip(x.GetProperty("title").GetString()!, 65)} · {Clip(x.GetProperty("location").GetString()!, 45)}").ToArray();
        return items.Length == 0 ? "Занятий нет." : string.Join("\n", items);
    }

    private async Task<string> RemindersAsync(NotificationSettings settings, DateTimeOffset start, DateTimeOffset end, CancellationToken token)
    {
        var result = await repository.GetRemindersAsync(settings.Actor, start, end, token);
        if (result is not Result<IReadOnlyList<NotificationReminder>>.Success success)
        {
            return "Не удалось получить напоминания.";
        }

        var items = success.Value.Take(8).Select(x =>
            FormattableString.Invariant($"{settings.Zone!.ConvertInstant(x.Due):HH:mm} · {Clip(x.Text, 90)}")).ToArray();
        return items.Length == 0 ? "На сегодня напоминаний нет." : string.Join("\n", items);
    }

    private async Task<string> FocusAsync(DateOnly day, CancellationToken token)
    {
        string query = new[] { "MCP ресурсы", "транзакция идемпотентность", "Router Supervisor A2A" }[day.DayNumber % 3];
        var value = await ReadAsync(AgentTarget.Knowledge, "search_materials", JsonSerializer.SerializeToElement(new
        {
            query,
            limit = 1
        }), token);
        if (value is null)
        {
            return "Учебные материалы временно недоступны.";
        }

        var matches = value.Value.GetProperty("matches");
        if (matches.GetArrayLength() == 0)
        {
            return "Подходящих материалов нет.";
        }

        var hit = matches[0];
        return $"Повторите тему «{Clip(hit.GetProperty("title").GetString()!, 150)}». Источник: {hit.GetProperty("id").GetString()}.";
    }

    private async Task<JsonElement?> ReadAsync(AgentTarget specialist, string name, JsonElement arguments, CancellationToken token)
    {
        if (!policy.AllowsTool(specialist, name) || await mcp.GetCatalogAsync(token) is not Result<McpCatalog>.Success catalog)
        {
            return null;
        }

        var definition = catalog.Value.Tools.SingleOrDefault(tool => tool.Name == name && tool.ReadOnlyHint);
        if (definition is null || !schemas.IsValid(definition.InputSchema, arguments))
        {
            return null;
        }

        using var span = traces?.Start("mcp", "call_tool", name);
        var result = await mcp.CallReadToolAsync(new LlmToolCall($"briefing_{name}", name, arguments), token);
        if (result is Result<McpToolOutput>.Success { Value.IsError: false } success && schemas.IsValid(definition.OutputSchema, success.Value.Data))
        {
            return success.Value.Data;
        }

        span?.Fail(result is Result<McpToolOutput>.Failure failure ? failure.Error.Code.ToString() : "source_unavailable");
        return null;
    }

    private async Task<string> SectionAsync(string component, Func<CancellationToken, Task<string>> section, CancellationToken token)
    {
        using var span = traces?.Start(component, "briefing_section");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12), clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, timeout.Token);
        try
        {
            return await section(linked.Token).WaitAsync(linked.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            span?.Fail("section_timeout");
            return "Источник не ответил вовремя.";
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            span?.Fail("section_failed");
            return "Не удалось получить данные раздела.";
        }
    }

    private string Clip(string text, int max)
    {
        return text.Length <= max ? text : text[..(char.IsHighSurrogate(text[max - 1]) ? max - 1 : max)] + "…";
    }
}
