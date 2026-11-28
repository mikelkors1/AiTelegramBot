using System.Text.Json;
using ItmoBot.Application.Llm;
using ItmoBot.Application.Mcp;
using ItmoBot.Infrastructure.Mcp;
using ItmoBot.Shared.Results;
using ItmoBot.Tests.Support;
using ItmoBot.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ItmoBot.Tests.Integration.Mcp;

public sealed class McpRuntimeIntegrationTests
{
    [Fact]
    public async Task InitializeAsync_Runtime_OwnsRealStdioConnectionUntilDisposal()
    {
        // Arrange
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var settings = new McpTestSettings().Create();
        var transport = new CapturingMcpTransport(new StdioMcpTransportFactory().Create(settings));
        var client = new StdioMcpClient(settings, new FixedMcpTransportFactory(transport),
            new McpErrorMapper(), TimeProvider.System, NullLogger.Instance, new McpCatalogReader(new McpCatalogMapper()));
        await using var runtime = new McpRuntime(client, NullLogger.Instance);

        // Act
        var initialized = await runtime.InitializeAsync(timeout.Token);
        var catalog = await runtime.GetCatalogAsync(timeout.Token);
        await runtime.DisposeAsync();

        // Assert
        Assert.IsType<Result<McpCatalog>.Success>(initialized);
        Assert.Same(initialized, catalog);
        var discovered = Assert.IsType<Result<McpCatalog>.Success>(catalog).Value;
        Assert.Equal(new[] { "add_reminder", "get_schedule", "get_weather", "search_materials" },
            discovered.Tools.Select(tool => tool.Name).OrderBy(name => name));
        Assert.Equal("schedule://current-week", Assert.Single(discovered.Resources, resource => resource.Uri == "schedule://current-week").Uri);
        Assert.NotNull(transport.Connection);
        Assert.True(transport.Connection.MessageReader.Completion.IsCompleted);
    }

    [Fact]
    public async Task ReadResourceAsync_MaterialsDiscovered_ReturnsCatalogAndSearchMatches()
    {
        // Arrange
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var settings = new McpTestSettings().Create();
        var client = new StdioMcpClient(settings, new StdioMcpTransportFactory(), new McpErrorMapper(),
            TimeProvider.System, NullLogger.Instance, new McpCatalogReader(new McpCatalogMapper()));
        await using var runtime = new McpRuntime(client, NullLogger.Instance);
        var discovery = await runtime.InitializeAsync(timeout.Token);

        // Act
        var catalog = await runtime.ReadResourceAsync("materials://catalog", timeout.Token);
        var matches = await runtime.CallReadToolAsync(new LlmToolCall("test_pick", "search_materials",
            JsonSerializer.SerializeToElement(new
            {
                query = "идемпотентность",
                limit = 1
            })), timeout.Token);
        var unknown = await runtime.ReadResourceAsync("materials://unknown", timeout.Token);

        // Assert
        Assert.Contains(Assert.IsType<Result<McpCatalog>.Success>(discovery).Value.Resources, item => item.Uri == "materials://catalog");
        using var document = JsonDocument.Parse(Assert.IsType<Result<string>.Success>(catalog).Value);
        Assert.True(document.RootElement.GetArrayLength() >= 3);
        var hit = Assert.Single(Assert.IsType<Result<McpToolOutput>.Success>(matches).Value.Data.GetProperty("matches").EnumerateArray());
        Assert.Contains(document.RootElement.EnumerateArray(),
            entry => entry.GetProperty("id").GetString() == hit.GetProperty("id").GetString());
        Assert.IsType<Result<string>.Failure>(unknown);
    }
}
