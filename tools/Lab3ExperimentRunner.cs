using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using ItmoBot.Application.Agent.Models;
using ItmoBot.Application.AgentLoop;
using ItmoBot.Application.Conversations.Context;
using ItmoBot.Application.Conversations.Prompts;
using ItmoBot.Application.Llm;
using ItmoBot.Application.Mcp;
using ItmoBot.Application.Specialists;
using ItmoBot.Configuration.Loading;
using ItmoBot.Configuration.Models;
using ItmoBot.Infrastructure.Llm;
using ItmoBot.Infrastructure.Mcp;
using ItmoBot.Shared.Results;
using Microsoft.Extensions.Logging.Abstractions;

namespace ItmoBot.Tools;

public sealed class Lab3ExperimentRunner
{
    public async Task<int> RunAsync(string[] args)
    {
        if (args.Length is < 2 or > 3 || (File.Exists(args[1]) && args.ElementAtOrDefault(2) != "--resume"))
        {
            Console.Error.WriteLine("Укажите новый файл результата и при необходимости предыдущий JSON.");
            return 1;
        }

        if (new SettingsLoader(new EnvironmentFileReader()).Load(".env") is not Result<Settings>.Success loaded)
        {
            Console.Error.WriteLine("Не удалось загрузить конфигурацию эксперимента.");
            return 1;
        }

        const string path = "docs/evaluation/lab3-routing.json";
        var bytes = await File.ReadAllBytesAsync(path);
        using var dataset = JsonDocument.Parse(bytes);
        var context = dataset.RootElement.GetProperty("evaluation_context");
        var now = DateTimeOffset.Parse(context.GetProperty("now").GetString()!, CultureInfo.InvariantCulture);
        var zone = new UserTimeZone(context.GetProperty("timezone").GetString()!);
        var settings = loaded.Value;
        var clock = new EvaluationTimeProvider(now);
        var schema = new ToolSchemaValidator();
        var parser = new AgentReplyParser(schema);
        var requests = new AgentRequestBuilder(clock, new Utf8ContextTokenEstimator(),
            new ContextBudget(settings.Llm.ContextTokenLimit, settings.Llm.MaxOutputTokens, settings.Llm.HistoryMessageLimit), parser);
        await using var runtime = new McpRuntime(new StdioMcpClient(settings.Mcp, new StdioMcpTransportFactory(),
            new McpErrorMapper(), TimeProvider.System, NullLogger.Instance, new McpCatalogReader(new McpCatalogMapper())), NullLogger.Instance);
        if (await runtime.InitializeAsync(CancellationToken.None) is not Result<McpCatalog>.Success)
        {
            Console.Error.WriteLine("Каталог MCP недоступен.");
            return 1;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args[1]))!);
        using var llm = new OpenRouterLlmClient(settings.Llm, OpenRouterLlmClient.CreateHttpClient(settings.Llm), NullLogger.Instance, requests);
        var router = new AgentRouter(llm, schema);
        var rows = new JsonArray();
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        var report = new JsonObject
        {
            ["status"] = "incomplete",
            ["model"] = settings.Llm.Model,
            ["structured_output_mode"] = settings.Llm.StructuredOutputMode.ToString(),
            ["temperature"] = 0,
            ["dataset_sha256"] = hash,
            ["evaluation_context"] = JsonNode.Parse(context.GetRawText()),
            ["retry_of"] = args.ElementAtOrDefault(2),
            ["cases"] = rows,
        };
        var cases = dataset.RootElement.GetProperty("cases").EnumerateArray().ToArray();
        int correct = 0;
        int expectedTotal = cases.Length;
        if (args.ElementAtOrDefault(2) == "--resume")
        {
            using var partial = JsonDocument.Parse(await File.ReadAllTextAsync(args[1]));
            var root = partial.RootElement;
            if (root.GetProperty("status").GetString() != "incomplete"
                || root.GetProperty("model").GetString() != settings.Llm.Model
                || root.GetProperty("structured_output_mode").GetString() != settings.Llm.StructuredOutputMode.ToString()
                || root.GetProperty("dataset_sha256").GetString() != hash
                || root.GetProperty("temperature").GetDecimal() != 0)
            {
                return 1;
            }

            foreach (var row in root.GetProperty("cases").EnumerateArray().Where(item => item.TryGetProperty("correct", out _)))
            {
                rows.Add(JsonNode.Parse(row.GetRawText()));
                correct += row.GetProperty("correct").GetBoolean() ? 1 : 0;
            }

            var done = rows.Select(row => row!["id"]!.GetValue<string>()).ToHashSet();
            cases = cases.Where(item => !done.Contains(item.GetProperty("id").GetString()!)).ToArray();
            report["retry_of"] = null;
        }
        else if (args.Length == 3)
        {
            using var prior = JsonDocument.Parse(await File.ReadAllTextAsync(args[2]));
            if (prior.RootElement.GetProperty("status").GetString() != "completed"
                || prior.RootElement.GetProperty("model").GetString() != settings.Llm.Model
                || prior.RootElement.GetProperty("dataset_sha256").GetString() != hash
                || prior.RootElement.GetProperty("structured_output_mode").GetString() != settings.Llm.StructuredOutputMode.ToString()
                || prior.RootElement.GetProperty("temperature").GetDecimal() != 0)
            {
                Console.Error.WriteLine("Повтор требует завершённого прогона того же набора и модели.");
                return 1;
            }

            var wrong = prior.RootElement.GetProperty("cases").EnumerateArray().Where(row => !row.GetProperty("correct").GetBoolean())
                .Select(row => row.GetProperty("id").GetString()).ToHashSet();
            cases = cases.Where(row => wrong.Contains(row.GetProperty("id").GetString())).ToArray();
            expectedTotal = cases.Length;
        }

        foreach (var item in cases)
        {
            var row = JsonNode.Parse(item.GetRawText())!.AsObject();
            rows.Add(row);
            var watch = Stopwatch.StartNew();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(100));
            var run = new Lab3ExperimentContext(zone, settings.Llm.Model);
            try
            {
                var prompt = new StudyPrompt().Definition.Messages;
                var request = new LlmRequest(prompt.Append(new LlmMessage(LlmMessageRole.User, item.GetProperty("query").GetString()!)),
                    0, mandatoryMessageCount: prompt.Count);
                var decision = await router.RouteAsync(request, deadline.Token);
                if (decision.Error is not null)
                {
                    row["error_code"] = decision.Error.Code.ToString();
                    await SaveAsync(args[1], report);
                    return 1;
                }

                string actual = decision.Target.ToString().ToLowerInvariant();
                bool matched = actual == item.GetProperty("expected_target").GetString();
                correct += matched ? 1 : 0;
                row["actual_target"] = actual;
                row["correct"] = matched;
                row["confidence"] = decision.Confidence;
                row["router_input_tokens"] = decision.Usage?.InputTokens;
                row["router_output_tokens"] = decision.Usage?.OutputTokens;
                var completion = new AgentCompletionService(llm, runtime, run, requests, schema, run, run, clock, parser, TimeSpan.FromSeconds(90));
                var policy = new SpecialistPolicy();
                var turn = new AgentTurnContext(1, 1, rows.Count);
                var specialistRequest = new SpecialistRequest(Guid.NewGuid(), Guid.NewGuid(), now, request, turn, decision);
                AgentCompletionResult? result = decision.Target switch
                {
                    AgentTarget.Schedule => await new ScheduleAgent(completion, runtime, policy).RespondAsync(specialistRequest, deadline.Token),
                    AgentTarget.Knowledge => await new KnowledgeAgent(completion, runtime, policy).RespondAsync(specialistRequest, deadline.Token),
                    AgentTarget.Lifestyle => await completion.CompleteAsync(request, turn, deadline.Token, AgentTarget.Lifestyle,
                        resource: "Подтверждённый город пользователя: " + context.GetProperty("city").GetString()),
                    _ => null,
                };
                if (result is AgentCompletionResult.Failure failure)
                {
                    row["specialist_error"] = failure.Error.Code.ToString();
                }

                row["tools"] = JsonSerializer.SerializeToNode(run.Tools);
                row["duration_ms"] = watch.ElapsedMilliseconds;
                Console.WriteLine($"{item.GetProperty("id").GetString()}: {actual}, {matched}");
                await SaveAsync(args[1], report);
                if (item.GetProperty("id").GetString() != cases[^1].GetProperty("id").GetString())
                {
                    await Task.Delay(TimeSpan.FromSeconds(9));
                }
            }
            catch (Exception error) when (error is OperationCanceledException or System.Net.Sockets.SocketException)
            {
                row["error_code"] = error.GetType().Name;
                await SaveAsync(args[1], report);
                return 1;
            }
        }

        report["status"] = "completed";
        report["correct"] = correct;
        report["total"] = expectedTotal;
        report["routing_accuracy"] = expectedTotal == 0 ? null : (decimal)correct / expectedTotal;
        await SaveAsync(args[1], report);
        Console.WriteLine($"Верно: {correct}/{expectedTotal}.");
        return 0;
    }

    private Task SaveAsync(string path, JsonObject report)
    {
        return File.WriteAllTextAsync(path, report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
}
