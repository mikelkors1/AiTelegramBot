using ModelContextProtocol.Protocol;
using ModelContextProtocol;

namespace ItmoBot.Mcp.Protocol;

// Пофиксить код в будущем, тоже плохо написано
public sealed class McpRequestDispatcher(ScheduleMcpEndpoint schedule, WeatherMcpEndpoint weather, ReminderMcpEndpoint reminders, MaterialsMcpEndpoint materials)
{
    public ValueTask<ListToolsResult> ListToolsAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(new ListToolsResult { Tools = [ScheduleMcpEndpoint.GetTool(), WeatherMcpEndpoint.GetTool(), ReminderMcpEndpoint.GetTool(), materials.DescribeTool()] });
    }

    public ValueTask<CallToolResult> CallAsync(CallToolRequestParams? request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return request?.Name switch
        {
            "get_schedule" => schedule.CallAsync(request, cancellationToken),
            "get_weather" => weather.CallAsync(request, cancellationToken),
            "search_materials" => materials.CallAsync(request, cancellationToken),
            "add_reminder" => reminders.CallAsync(request, cancellationToken),
            _ => throw new McpProtocolException("Неизвестный инструмент.", McpErrorCode.InvalidParams),
        };
    }

    public ValueTask<ListResourcesResult> ListResourcesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(new ListResourcesResult { Resources = [ScheduleMcpEndpoint.GetResource(), materials.DescribeResource()] });
    }

    public ValueTask<ReadResourceResult> ReadAsync(ReadResourceRequestParams? request, CancellationToken cancellationToken)
    {
        return request?.Uri == MaterialsMcpEndpoint.CatalogUri
            ? materials.ReadAsync(cancellationToken)
            : schedule.ReadAsync(request, cancellationToken);
    }
}
