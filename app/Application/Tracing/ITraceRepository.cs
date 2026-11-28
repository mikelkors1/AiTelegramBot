using ItmoBot.Shared.Results;

namespace ItmoBot.Application.Tracing;

public interface ITraceRepository
{
    Task<Result<bool>> SaveAsync(BotTrace trace, CancellationToken token);
    Task<Result<BotTrace?>> ReadAsync(long actor, Guid? trace, CancellationToken token);
}
