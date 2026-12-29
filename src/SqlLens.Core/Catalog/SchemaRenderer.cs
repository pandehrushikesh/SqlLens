using System.Text;

namespace SqlLens.Core.Catalog;

/// <summary>
/// Renders tables as compact, DDL-like text for the prompt. Compact on purpose: on CPU, every prompt
/// token costs time (P0: reading the prompt dominated latency).
/// </summary>
public static class SchemaRenderer
{
    private const int MaxInlineValues = 12;

    public static string Render(SchemaCatalog catalog, IEnumerable<TableInfo> tables)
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
                sb.AppendLine($"  rows: {string.Join("; ", rows.Select(row => string.Join(" | ", row)))}");
        }
        return sb.ToString().TrimEnd();
    }
}
