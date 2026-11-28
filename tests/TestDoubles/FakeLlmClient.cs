using System.Text.Json;
using ItmoBot.Application.Llm;
using ItmoBot.Shared.Errors;
using ItmoBot.Validation;

namespace ItmoBot.Tests.TestDoubles;

internal sealed class FakeLlmClient : ILlmClient
{
    public bool UseAgentReplies
    {
        get; init;
    }

    public List<LlmRequest> Requests { get; } = [];
    public string Text { get; set; } = RequestChecks.LlmText("Ответ модели");
    public AppError? Error
    {
        get; set;
    }
    public int DisposeCalls
    {
        get; private set;
    }
    public Func<LlmRequest, CancellationToken, Task<LlmCompletionResult>>? OnComplete
    {
        get; set;
    }

    public async Task<LlmCompletionResult> CompleteAsync(LlmRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Requests.Add(request);
        if (OnComplete is not null)
        {
            return FormatReply(await OnComplete(request, cancellationToken));
        }

        if (Error is not null)
        {
            return new LlmCompletionResult.Failure(Error);
        }

        return FormatReply(new LlmCompletionResult.Success(new LlmResponse(Text, RequestChecks.ModelName("qwen/qwen3.8-27b:free"), null, null)));
    }

    private LlmCompletionResult FormatReply(LlmCompletionResult result)
    {
        if (UseAgentReplies && result is LlmCompletionResult.Success success)
        {
            var text = JsonSerializer.Serialize(new
            {
                action = "respond",
                text = success.Response.Text,
                reason = "Ответ на вопрос пользователя",
            });
            return new LlmCompletionResult.Success(success.Response with
            {
                Text = text
            });
        }

        return result;
    }

    public void Dispose()
    {
        DisposeCalls++;
    }
}
