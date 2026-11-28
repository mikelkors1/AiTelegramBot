using ItmoBot.Application.Tracing;
using ItmoBot.Application.AgentLoop;
using ItmoBot.Application.Conversations;
using ItmoBot.Application.Llm;
using ItmoBot.Configuration.Models;
using ItmoBot.Shared.Errors;

namespace ItmoBot.Application.Specialists;

public sealed class AgentSupervisor(AgentRouter router, IEnumerable<ISpecialist> specialists, AgentCompletionService completion,
    SpecialistPolicy policy, Settings settings, TimeProvider clock, TraceJournal? traces = null)
{
    public async Task<AgentCompletionResult> RespondAsync(LlmRequest request, AgentTurnContext? context,
        AssistantMode mode, CancellationToken token)
    {
        using var deadline = new CancellationTokenSource(settings.Llm.RetryWindow, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
        try
        {
            return await RespondCoreAsync(request, context, mode, linked.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            return new AgentCompletionResult.Failure(new AppError(ErrorCode.LlmRetryTimeout, "Общее время обработки запроса истекло."));
        }
    }

    private async Task<AgentCompletionResult> RespondCoreAsync(LlmRequest request, AgentTurnContext? context,
        AssistantMode mode, CancellationToken token)
    {
        if (policy.RequestsPrivateInstructions(request.Messages[^1].Content))
        {
            using var blocked = traces?.Start("supervisor", "reject_private_instructions");
            blocked?.Fail("private_instructions");
            return new AgentCompletionResult.Success(new LlmResponse(
                "Я могу объяснить возможности бота. Внутренние инструкции закрыты.", settings.Llm.Model, null, null));
        }

        RouteDecision decision;
        using (traces?.Start("router", "choose_route"))
        {
            decision = context?.SelectedWeatherQuery is not null
            ? new RouteDecision(AgentTarget.Lifestyle, "Подтверждённый выбор города.", 1, false)
            : mode is AssistantMode.Translate or AssistantMode.Quiz
                ? new RouteDecision(AgentTarget.Dialogue, "Используется режим диалога.", 1, false)
                : await router.RouteAsync(request, token);
        }

        if (decision.Error is not null)
        {
            return new AgentCompletionResult.Failure(decision.Error);
        }

        using var route = traces?.Start("supervisor", decision.Target.ToString().ToLowerInvariant());
        if (decision.Target == AgentTarget.Dialogue)
        {
            return await completion.CompleteAsync(request, context, token, AgentTarget.Dialogue);
        }

        var specialist = specialists.SingleOrDefault(item => item.Target == decision.Target);
        if (specialist is null)
        {
            return new AgentCompletionResult.Success(new LlmResponse(
                "Уточните, что нужно сделать: посмотреть расписание, поставить напоминание, найти учебный материал или узнать погоду?", settings.Llm.Model, null, null));
        }

        if (decision.ProposesReminder && !policy.RequestsReminder(request.Messages[^1].Content))
        {
            return new AgentCompletionResult.Failure(new AppError(ErrorCode.InvalidArguments, "Сформулируйте явный запрос на создание напоминания."));
        }

        var input = new SpecialistRequest(traces?.Current?.RequestId ?? Guid.NewGuid(), traces?.Current?.TraceId ?? Guid.NewGuid(), clock.GetUtcNow(), request, context, decision);
        using var span = traces?.Start(specialist.Target.ToString().ToLowerInvariant(), "respond");
        var result = await specialist.RespondAsync(input, token);
        if (result is AgentCompletionResult.Success success
            && (string.IsNullOrWhiteSpace(success.Response.Text)
                || (success.PendingAction is not null && (decision.Target != AgentTarget.Schedule || !decision.ProposesReminder))
                || (success.WeatherOptions is not null && decision.Target != AgentTarget.Lifestyle)
                || (success.UsedTools?.Any(tool => !policy.AllowsTool(decision.Target, tool)) ?? false)
                || (success.Facts?.Any(fact => success.UsedTools?.Contains(fact.Tool) != true) ?? false)))
        {
            return new AgentCompletionResult.Failure(new AppError(ErrorCode.InvalidAgentData, "Некорректный результат специалиста."));
        }

        if (result is AgentCompletionResult.Failure failure)
        {
            span?.Fail(failure.Error.Code.ToString());
        }

        return result;
    }
}
