using System.Text;

namespace SqlLens.Core.Catalog;

/// <summary>
/// Renders tables as compact, DDL-like text for the prompt. Compact on purpose: on CPU, every prompt
/// token costs time (P0: reading the prompt dominated latency).
/// </summary>
public static class SchemaRenderer
{
    private const int MaxInlineValues = 12;
    private const int MaxLookupRows = 12;
    private const int MaxLookupColumns = 3;

    /// <summary>
    /// Renders the given tables. Lookup rows are shown in full for small lookups; for bigger ones only
    /// the rows matching words of <paramref name="question"/> are shown (P2: a 23-row procedure list
    /// was a third of the prompt and not needed).
    /// </summary>
    public static string Render(SchemaCatalog catalog, IEnumerable<TableInfo> tables, string? question = null)
    {
        var sb = new StringBuilder();
        foreach (var t in tables)
        {
            sb.Append($"{catalog.SchemaName}.{t.Name}");
            if (t.Description is { } d) sb.Append($"  -- {d}");
            sb.AppendLine();
            foreach (var c in t.Columns)
            {
                sb.Append($"  {c.Name} {c.SqlType}");
                if (c.IsPrimaryKey) sb.Append(" PK");
                if (c.References is { } r) sb.Append($" -> {r}");
                if (c.IsNullable) sb.Append(" NULL");
                if (c.Values is { Count: > 0 } v && !t.IsLookup)
                    sb.Append($" values: {string.Join(", ", v.Take(MaxInlineValues))}{(v.Count > MaxInlineValues ? ", ..." : "")}");
                if (c.Description is { } cd) sb.Append($"  -- {cd}");
                sb.AppendLine();
            }
            if (t.LookupRows is { Count: > 0 } rows)
            {
                var shown = rows.Count <= MaxLookupRows ? rows : MatchingRows(rows, question);
                if (shown.Count > 0)
                    sb.AppendLine($"  rows: {string.Join("; ", shown.Select(row => string.Join(" | ", row.Take(MaxLookupColumns))))}" +
                                  (shown.Count < rows.Count ? $" (showing {shown.Count} of {rows.Count})" : ""));
            }
        }
        return sb.ToString().TrimEnd();
    }

    private static List<IReadOnlyList<string>> MatchingRows(IReadOnlyList<IReadOnlyList<string>> rows, string? question)
    {
        if (question is null) return [];
        var words = TableRetriever.Words(question);
        return rows.Where(row => row.Any(cell => TableRetriever.Words(cell).Any(w => w.Length >= 3 && words.Contains(w))))
                   .Take(MaxLookupRows).ToList();
    }
}
