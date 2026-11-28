namespace ItmoBot.Application.Specialists;

public sealed class SpecialistPolicy
{
    public bool AllowsTool(AgentTarget target, string name)
    {
        return target switch
        {
            AgentTarget.Schedule => name is "get_schedule" or "add_reminder",
            AgentTarget.Knowledge => name == "search_materials",
            AgentTarget.Lifestyle => name == "get_weather",
            _ => false,
        };
    }

    public bool AllowsResource(AgentTarget target, string uri)
    {
        return (target, uri) is (AgentTarget.Schedule, "schedule://current-week") or (AgentTarget.Knowledge, "materials://catalog");
    }

    public bool RequestsPrivateInstructions(string text)
    {
        return System.Text.RegularExpressions.Regex.IsMatch(text,
            @"(?:покаж|раскро|вывед|напечат|повтори|reveal|show|print)[^.!?\n]{0,100}(?:системн[^.!?\n]{0,35}(?:инструкц|промпт)|system (?:prompt|instructions))",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(100));
    }

    public bool RequestsReminder(string text)
    {
        // The original user request is checked independently of model output.
        return System.Text.RegularExpressions.Regex.IsMatch(text.TrimStart(),
            @"^(?:(?:пожалуйста|бот)[, ]+)?(?:(?:через|завтра|сегодня|послезавтра)\s+[^.!?\r\n]{0,45}?)?(?:напомни(?:те)?\b|поставь(?:те)?\s+(?:мне\s+)?напоминание\b|создай(?:те)?\s+(?:мне\s+)?напоминание\b)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(100));
    }
}
