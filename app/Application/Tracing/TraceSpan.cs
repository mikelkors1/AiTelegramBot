namespace ItmoBot.Application.Tracing;

public sealed class TraceSpan(Guid id, Action<TraceSpan> close) : IDisposable
{
    public Guid Id { get; } = id;
    public string? Error
    {
        get; private set;
    }
    public string? Model
    {
        get; private set;
    }
    public int? InputTokens
    {
        get; private set;
    }
    public int? OutputTokens
    {
        get; private set;
    }

    public void Fail(string code)
    {
        Error = code;
    }

    public void Measure(string? model, int? input, int? output)
    {
        Model = model;
        InputTokens = input;
        OutputTokens = output;
    }

    public void Dispose()
    {
        close(this);
    }
}
