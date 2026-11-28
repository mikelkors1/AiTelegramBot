using System.Text.RegularExpressions;

namespace ItmoBot.Mcp.Materials;

public sealed class MaterialCorpus
{
    public MaterialCorpus()
    {
        Documents = Array.AsReadOnly(new[] { "mcp", "sql", "agents" }.Select(Load).ToArray());
    }

    public IReadOnlyList<StudyMaterial> Documents
    {
        get;
    }

    public IReadOnlyList<StudyMaterial> Search(string query, int limit)
    {
        var words = Words(query).ToHashSet(StringComparer.Ordinal);
        return Documents.Select(document => (Document: document, Score: Words(document.Title + " " + document.Excerpt)
                .Distinct().Count(word => words.Contains(word))))
            .Where(hit => hit.Score > 0).OrderByDescending(hit => hit.Score)
            .ThenBy(hit => hit.Document.Id, StringComparer.Ordinal).Take(limit)
            .Select(hit => hit.Document).ToArray();
    }

    private IEnumerable<string> Words(string text)
    {
        return Regex.Matches(text.ToLowerInvariant(), @"[\p{L}\p{N}]{3,}", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))
            .Select(match => match.Value[..Math.Min(match.Length, 5)])
            .Where(word => word is not ("как" or "что" or "такое" or "какие" or "расск" or "объяс"));
    }

    private StudyMaterial Load(string id)
    {
        using var stream = typeof(MaterialCorpus).Assembly.GetManifestResourceStream($"ItmoBot.Mcp.Materials.{id}.md")
            ?? throw new InvalidOperationException("Учебный материал не найден в сборке.");
        using var reader = new StreamReader(stream);
        string title = reader.ReadLine()!.TrimStart('#', ' ');
        return new StudyMaterial(id, title, reader.ReadToEnd().Trim());
    }
}
