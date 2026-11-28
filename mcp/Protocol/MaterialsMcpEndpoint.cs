using System.Text.Json;
using ItmoBot.Mcp.Materials;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace ItmoBot.Mcp.Protocol;

public sealed class MaterialsMcpEndpoint(MaterialCorpus corpus)
{
    public const string CatalogUri = "materials://catalog";

    public Tool DescribeTool()
    {
        return new Tool
        {
            Name = "search_materials",
            Description = "Поиск фрагментов локальных учебных материалов по теме. Используйте идентификатор документа как ссылку на источник.",
            InputSchema = JsonDocument.Parse("""
                {"type":"object","properties":{"query":{"type":"string","minLength":1,"maxLength":300},
                "limit":{"type":"integer","minimum":1,"maximum":5}},"required":["query"],"additionalProperties":false}
                """).RootElement.Clone(),
            OutputSchema = JsonDocument.Parse("""
                {"type":"object","properties":{"matches":{"type":"array","maxItems":5,"items":{"type":"object","properties":{
                "id":{"type":"string","pattern":"^[a-z0-9-]{1,40}$"},"title":{"type":"string","minLength":1,"maxLength":160},
                "excerpt":{"type":"string","minLength":1,"maxLength":2000}},"required":["id","title","excerpt"],"additionalProperties":false}}},
                "required":["matches"],"additionalProperties":false}
                """).RootElement.Clone(),
            Annotations = new ToolAnnotations { ReadOnlyHint = true, DestructiveHint = false, OpenWorldHint = false },
        };
    }

    public Resource DescribeResource()
    {
        return new Resource { Uri = CatalogUri, Name = "Каталог учебных материалов", MimeType = "application/json" };
    }

    public ValueTask<CallToolResult> CallAsync(CallToolRequestParams request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var args = request.Arguments;
        int limit = 5;
        if (args is null || args.Keys.Any(key => key is not ("query" or "limit"))
            || !args.TryGetValue("query", out var value) || value.ValueKind != JsonValueKind.String
            || value.GetString() is not { Length: > 0 and <= 300 } query || string.IsNullOrWhiteSpace(query)
            || (args.TryGetValue("limit", out var count)
                && (count.ValueKind != JsonValueKind.Number || !count.TryGetInt32(out limit) || limit is < 1 or > 5)))
        {
            throw new McpProtocolException("Некорректный запрос поиска.", McpErrorCode.InvalidParams);
        }

        var matches = corpus.Search(query, limit).Select(item => new { id = item.Id, title = item.Title, excerpt = item.Excerpt });
        var result = JsonSerializer.SerializeToElement(new
        {
            matches
        });
        return ValueTask.FromResult(new CallToolResult
        {
            StructuredContent = result,
            Content = [new TextContentBlock { Text = result.GetRawText() }],
        });
    }

    public ValueTask<ReadResourceResult> ReadAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string text = JsonSerializer.Serialize(corpus.Documents.Select(item => new { id = item.Id, title = item.Title }));
        return ValueTask.FromResult(new ReadResourceResult
        {
            Contents = [new TextResourceContents { Uri = CatalogUri, MimeType = "application/json", Text = text }],
        });
    }
}
