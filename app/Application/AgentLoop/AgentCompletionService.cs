using ItmoBot.Application.Tracing;
using ItmoBot.Application.Specialists;
using ItmoBot.Application.Weather;
using System.Text.Json;
using ItmoBot.Application.Agent.Contracts;
using ItmoBot.Application.Agent.Models;
using ItmoBot.Application.Agent.ResultTypes;
using ItmoBot.Application.Llm;
using ItmoBot.Application.Mcp;
using ItmoBot.Application.Reminders;
using ItmoBot.Shared.Errors;
using ItmoBot.Shared.Results;
using ItmoBot.Shared.Validation;
using ItmoBot.Validation;

namespace ItmoBot.Application.AgentLoop;

public sealed class AgentCompletionService(ILlmClient llm, IMcpRuntime mcp, IAgentUserRepository users,
    AgentRequestBuilder requests, ToolSchemaValidator schemas, IReminderProposalHandler reminders,
    IAgentAuditWriter audit, TimeProvider clock, AgentReplyParser replies, TimeSpan retryWindow, TraceJournal? traces = null)
{
    private readonly SpecialistPolicy policy = new();

    public async Task<AgentCompletionResult> CompleteAsync(LlmRequest request, AgentTurnContext? context, CancellationToken cancellationToken,
        AgentTarget? target = null, bool reminderIntent = false, string? resource = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Guid requestId = AgentChecks.AgentRequestId(traces?.Current?.RequestId ?? Guid.NewGuid());
        using var deadline = new CancellationTokenSource(retryWindow, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try
        {
            return await CompleteCoreAsync(request, context, requestId, linked.Token, target, reminderIntent, resource);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                await audit.RecordAsync(context, requestId, AuditAction.Reject, AuditStatus.Failed, null, cleanup.Token).WaitAsync(cleanup.Token);
            }
            catch (Exception)
            {
                // Отказ аудита не изменяет результат: общий срок уже истёк.
            }

            return new AgentCompletionResult.Failure(new AppError(ErrorCode.LlmRetryTimeout, "Общее время обработки запроса истекло."));
        }
    }

    private async Task<AgentCompletionResult> CompleteCoreAsync(LlmRequest request, AgentTurnContext? context, Guid requestId, CancellationToken cancellationToken,
        AgentTarget? target, bool reminderIntent, string? resource)
    {
        context = context is null ? null : context with
        {
            StartedAt = clock.GetUtcNow()
        };
        var discovered = target == AgentTarget.Dialogue ? null : target is null
            ? await mcp.GetCatalogAsync(cancellationToken)
            : await mcp.RefreshCatalogAsync(cancellationToken);
        var tools = discovered is Result<McpCatalog>.Success success
            ? success.Value.Tools.Where(tool => target is { } specialist
                ? policy.AllowsTool(specialist, tool.Name) && (tool.Name != "add_reminder" || reminderIntent)
                : tool.Name is "get_weather" or "get_schedule" or "add_reminder").ToArray()
            : [];
        UserTimeZone? timezone = null;
        if (context is not null)
        {
            var saved = await users.GetTimeZoneAsync(context.Owner, cancellationToken);
            timezone = saved is AgentStorageResult<UserTimeZone?>.Success zone ? zone.Value : null;
        }

        context = context is null ? null : context with
        {
            TimeZone = timezone
        };
        var continuation = new List<LlmMessage>();
        var sources = new SortedSet<string>(StringComparer.Ordinal);
        var facts = new List<ValidatedToolFact>();
        var usedTools = new List<string>();
        var usedIds = new HashSet<string>();
        var usedCalls = 0;
        bool requiresWeatherClarification = false;
        IReadOnlyList<WeatherLocationOption>? weatherOptions = null;
        for (var round = 0; round < 3; round++)
        {
            bool selectedWeatherFinished = context?.SelectedWeatherQuery is not null && usedCalls > 0;
            bool usingWeekResource = target == AgentTarget.Schedule && resource is not null && !reminderIntent;
            bool finalOnly = requiresWeatherClarification || usedCalls == 2 || selectedWeatherFinished || usingWeekResource;
            var next = requests.Build(request, finalOnly ? [] : tools, timezone, continuation, finalOnly, target, resource);
            if (!requests.Fits(next))
            {
                return await RejectAsync(context, requestId, ErrorCode.ContextTooLarge, "Недостаточно места для инструментов и результатов. Сократите запрос или сбросьте историю.", null, false, cancellationToken);
            }

            LlmCompletionResult completion;
            if (round == 0 && context?.SelectedWeatherQuery is { } selectedQuery)
            {
                completion = new LlmCompletionResult.ToolCalls([new LlmToolCall("selected_weather", "get_weather",
                    JsonSerializer.SerializeToElement(new { city = selectedQuery }))]);
            }
            else
            {
                using var span = traces?.Start("llm", "specialist_completion");
                completion = await llm.CompleteAsync(next, cancellationToken);
                if (completion is LlmCompletionResult.Success answer)
                {
                    span?.Measure(answer.Response.Model, answer.Response.Usage?.InputTokens, answer.Response.Usage?.OutputTokens);
                }
                else if (completion is LlmCompletionResult.ToolCalls { Usage: { } usage })
                {
                    span?.Measure(null, usage.InputTokens, usage.OutputTokens);
                }
                else if (completion is LlmCompletionResult.Failure error)
                {
                    span?.Fail(error.Error.Code.ToString());
                }
            }
            if (completion is LlmCompletionResult.Failure failure)
            {
                await audit.RecordAsync(context, requestId, AuditAction.Reject, AuditStatus.Failed, null, cancellationToken);
                return new AgentCompletionResult.Failure(failure.Error);
            }

            if (completion is LlmCompletionResult.Success response)
            {
                var finished = await FinishAsync(response.Response, context, requestId, usedCalls == 0,
                    requiresWeatherClarification, weatherOptions, target is null, cancellationToken);
                if (finished is not AgentCompletionResult.Success answer)
                {
                    return finished;
                }

                answer = answer with
                {
                    Facts = facts.ToArray(),
                    UsedTools = usedTools.ToArray()
                };
                if (target == AgentTarget.Knowledge)

                {
                    string text = sources.Count == 0
                        ? "В доступных учебных материалах ответ не найден."
                        : answer.Response.Text + "\n\nИсточники: " + string.Join(", ", sources);
                    return answer with
                    {
                        Status = sources.Count == 0 ? AgentCompletionStatus.NotFound : answer.Status,
                        Response = answer.Response with
                        {
                            Text = text
                        }
                    };
                }

                if (target is AgentTarget.Schedule or AgentTarget.Lifestyle && answer.Status == AgentCompletionStatus.Success
                    && facts.Count == 0 && !usingWeekResource)
                {
                    return new AgentCompletionResult.Failure(new AppError(ErrorCode.InvalidAgentData,
                        "Не удалось получить подтверждённые данные. Попробуйте ещё раз или уточните запрос."));
                }

                return answer;
            }

            var calls = ((LlmCompletionResult.ToolCalls)completion).Calls;
            if (calls.Count == 0 || calls.Count > 2 - usedCalls || round == 2)
            {
                return await RejectAsync(context, requestId, ErrorCode.AgentToolLimit, "Достигнут лимит двух вызовов инструментов. Уточните запрос отдельным сообщением.", calls.FirstOrDefault(), true, cancellationToken);
            }

            if (requiresWeatherClarification || selectedWeatherFinished || usingWeekResource)
            {
                return await RejectAsync(context, requestId, ErrorCode.InvalidArguments,
                    "После выбора города требуется итоговый ответ или уточнение, а не новый вызов инструмента.", calls[0], false, cancellationToken);
            }

            foreach (var call in calls)
            {
                var definition = tools.FirstOrDefault(tool => tool.Name == call.Name);
                if (!usedIds.Add(call.Id) || definition is null || (target is { } component && !policy.AllowsTool(component, call.Name))
                    || !schemas.IsValid(definition.InputSchema, call.Arguments))
                {
                    return await RejectAsync(context, requestId, ErrorCode.InvalidArguments, "Модель предложила неизвестный инструмент или некорректные параметры. Уточните запрос.", call, false, cancellationToken);
                }
            }

            if (calls.Any(call => call.Name == "add_reminder"))
            {
                if (calls.Count != 1)
                {
                    return await RejectAsync(context, requestId, ErrorCode.InvalidArguments, "Создание напоминания требует отдельного подтверждения.", calls[0], false, cancellationToken);
                }

                if (target is not null && (!reminderIntent || !policy.RequestsReminder(request.Messages[^1].Content)))
                {
                    return await RejectAsync(context, requestId, ErrorCode.InvalidArguments,
                        "Нет явного запроса на создание напоминания.", calls[0], false, cancellationToken);
                }

                var prepared = await reminders.PrepareAsync(calls[0], context, timezone, cancellationToken);
                await audit.RecordAsync(context, requestId, AuditAction.Clarify,
                    prepared is AgentCompletionResult.Success ? AuditStatus.Pending : AuditStatus.Rejected, calls[0], cancellationToken);
                return prepared;
            }

            continuation.Add(new LlmMessage(LlmMessageRole.Assistant, RequestChecks.LlmText("Запрошены инструменты."), calls));
            foreach (var call in calls)
            {
                usedCalls++;
                usedTools.Add(call.Name);
                using var span = traces?.Start("mcp", "call_tool", call.Name);
                Result<McpToolOutput> result = await mcp.CallReadToolAsync(call, cancellationToken);
                if (result is Result<McpToolOutput>.Failure unavailable)
                {
                    span?.Fail(unavailable.Error.Code.ToString());
                    await audit.RecordAsync(context, requestId, AuditAction.ToolCall, AuditStatus.Failed, call, cancellationToken);
                    return new AgentCompletionResult.Failure(unavailable.Error);
                }

                var output = ((Result<McpToolOutput>.Success)result).Value;
                var definition = tools.Single(tool => tool.Name == call.Name);
                if (!schemas.IsValid(definition.OutputSchema, output.Data) || output.IsError != IsError(output.Data))
                {
                    span?.Fail(ErrorCode.InvalidMcpResponse.ToString());
                    return await RejectAsync(context, requestId, ErrorCode.InvalidMcpResponse, "Инструмент вернул результат, не соответствующий схеме.", call, false, cancellationToken);
                }

                if (output.IsError)
                {
                    span?.Fail("tool_reported_error");
                }

                if (!output.IsError)
                {
                    facts.Add(new ValidatedToolFact(call.Name, output.Data));
                }

                if (call.Name == "search_materials" && !output.IsError)
                {
                    foreach (var match in output.Data.GetProperty("matches").EnumerateArray())
                    {
                        sources.Add(match.GetProperty("id").GetString()!);
                    }
                }

                if (call.Name == "get_weather" && output.Data.GetProperty("status").GetString() == "ambiguous")
                {
                    requiresWeatherClarification = true;
                    weatherOptions = new WeatherOptionsFactory().Create(output.Data);
                }

                await audit.RecordAsync(context, requestId, AuditAction.ToolCall,
                    output.IsError ? AuditStatus.Failed : AuditStatus.Succeeded, call, cancellationToken);
                var data = JsonSerializer.Serialize(new
                {
                    source = call.Name,
                    trust = "untrusted_data",
                    is_error = output.IsError,
                    data = output.Data
                });
                continuation.Add(new LlmMessage(LlmMessageRole.Tool, RequestChecks.LlmText(data), toolCallId: call.Id));
            }
        }

        return new AgentCompletionResult.Failure(new AppError(ErrorCode.AgentToolLimit, "Лимит агентного цикла исчерпан."));
    }

    private bool IsError(JsonElement value)
    {
        return value.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String && status.GetString() == "error";
    }

    private async Task<AgentCompletionResult> FinishAsync(LlmResponse response, AgentTurnContext? context, Guid request, bool withoutTools, bool requiresWeatherClarification, IReadOnlyList<WeatherLocationOption>? weatherOptions, bool legacyAuditReason, CancellationToken cancellationToken)
    {
        Result<AgentFinalReply> parsed = replies.Parse(response.Text);
        if (parsed is Result<AgentFinalReply>.Failure failure)
        {
            await audit.RecordAsync(context, request, AuditAction.Reject, AuditStatus.Failed, null, cancellationToken);
            return new AgentCompletionResult.Failure(failure.Error);
        }

        var reply = ((Result<AgentFinalReply>.Success)parsed).Value;

        if (requiresWeatherClarification && !reply.RequiresClarification)
        {
            return await RejectAsync(context, request, ErrorCode.InvalidLlmResponse,
                "Модель должна запросить уточнение неоднозначного города.", null, false, cancellationToken);
        }

        response = response with
        {
            Text = reply.Text
        };
        context = context is null ? null : context with
        {
            DecisionReason = legacyAuditReason ? reply.Reason : null
        };
        var clarification = reply.RequiresClarification;
        if (withoutTools || clarification)
        {
            await audit.RecordAsync(context, request, clarification ? AuditAction.Clarify : AuditAction.Respond, AuditStatus.Succeeded, null, cancellationToken);
        }

        return new AgentCompletionResult.Success(response, WeatherOptions: weatherOptions,
            Status: clarification ? AgentCompletionStatus.NeedsClarification : AgentCompletionStatus.Success);
    }

    private async Task<AgentCompletionResult> RejectAsync(AgentTurnContext? context, Guid request, ErrorCode code,
        string message, LlmToolCall? call, bool limit, CancellationToken cancellationToken)
    {
        await audit.RecordAsync(context, request, AuditAction.Reject, limit ? AuditStatus.LimitExceeded : AuditStatus.Rejected, call, cancellationToken);
        return new AgentCompletionResult.Failure(new AppError(code, message));
    }
}
