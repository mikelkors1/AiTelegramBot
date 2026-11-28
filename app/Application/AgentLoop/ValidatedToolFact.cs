using System.Text.Json;

namespace ItmoBot.Application.AgentLoop;

public sealed record class ValidatedToolFact(string Tool, JsonElement Data);
