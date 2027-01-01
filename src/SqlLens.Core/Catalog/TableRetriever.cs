using System.Text.RegularExpressions;

namespace SqlLens.Core.Catalog;

/// <summary>
/// Picks the tables relevant to a question with cheap lexical matching (no embeddings: CPU budget).
/// Signals: table aliases and descriptions, column descriptions, and L1 values (e.g. "CT" or "ultrasound").
/// Then adds the one-hop "bridge" tables needed to join the picks, following foreign keys.
/// </summary>
public static partial class TableRetriever
{
    public const int DefaultMaxTables = 5;
    private const int MaxWithBridges = 8;
    private const string FallbackTable = "STDY_HDR";
    // At least one alias or value hit. Description words alone ("... for a study") are too weak.
    private const double MinScore = 2;

    public static IReadOnlyList<TableInfo> Select(SchemaCatalog catalog, string question, int maxTables = DefaultMaxTables,
        IEnumerable<string>? required = null)
    {
        var words = Words(question);
        var scored = catalog.Tables
            .Select(t => (Table: t, Score: Score(t, words)))
            .Where(x => x.Score >= MinScore)
            .OrderByDescending(x => x.Score).ThenBy(x => x.Table.Name, StringComparer.Ordinal)
            .Take(maxTables)
            .Select(x => x.Table)
            .ToList();

        // Nothing matched, or only lookup tables matched ("how many CT last year?"): add the hub table.
        if ((scored.Count == 0 || scored.All(t => t.IsLookup)) && catalog.Find(FallbackTable) is { } fallback && !scored.Contains(fallback))
            scored.Add(fallback);

        // Tables a matched glossary rule needs, even if no word in the question names them.
        foreach (var name in required ?? [])
            if (catalog.Find(name) is { } table && !scored.Contains(table)) scored.Add(table);

        AddBridges(catalog, scored);
        return scored.OrderBy(t => t.Name, StringComparer.Ordinal).ToList(); // stable order helps prompt caching
    }

    internal static double Score(TableInfo table, HashSet<string> words)
    {
        double score = 0;
        foreach (var alias in table.Aliases)
            if (words.Contains(Normalize(alias))) score += 3;

        if (table.Description is { } d)
            score += Words(d).Count(words.Contains) * 0.5;

        foreach (var col in table.Columns)
        {
            if (col.Description is { } cd) score += Words(cd).Count(words.Contains) * 0.25;
            // Value hits count only where the domain lives: a foreign key column ("MOD_CD -> MOD_LKP") leaves
            // the hit to the lookup table, so one "CT" doesn't drag in every table that mentions a modality.
            if (col.Values is { } values && col.References is null)
                foreach (var v in values)
                    if (v.Length >= 2 && words.Contains(Normalize(v))) score += 2;
        }

        if (table.LookupRows is { } rows)
            foreach (var row in rows)
                foreach (var cell in row.Skip(1))   // descriptions, e.g. "Ultrasound"
                    if (Words(cell).Any(w => w.Length >= 4 && words.Contains(w))) { score += 2; break; }

        return score;
    }

    /// <summary>
    /// Greedily adds tables that join otherwise disconnected picks (one hop each), preferring a bridge
    /// that touches more picked tables, then a non-lookup table, then name order (deterministic).
    /// </summary>
    private static void AddBridges(SchemaCatalog catalog, List<TableInfo> picked)
    {
        while (picked.Count < MaxWithBridges)
        {
            var components = Components(picked);
            if (components.Count <= 1) return;

            var best = catalog.Tables
                .Where(t => !picked.Contains(t))
                .Select(t => (Table: t,
                    Comps: components.Count(comp => comp.Any(p => Adjacent(t, p))),
                    Touches: picked.Count(p => Adjacent(t, p))))
                .Where(x => x.Comps >= 2)
                .OrderByDescending(x => x.Comps).ThenByDescending(x => x.Touches)
                .ThenBy(x => x.Table.IsLookup).ThenBy(x => x.Table.Name, StringComparer.Ordinal)
                .Select(x => x.Table)
                .FirstOrDefault();
            if (best is null) return;
            picked.Add(best);
        }
    }

    private static List<List<TableInfo>> Components(List<TableInfo> tables)
    {
        var result = new List<List<TableInfo>>();
        var seen = new HashSet<TableInfo>();
        foreach (var start in tables)
        {
            if (!seen.Add(start)) continue;
            var comp = new List<TableInfo> { start };
            var queue = new Queue<TableInfo>([start]);
            while (queue.Count > 0)
            {
                var cur = queue.Dequeue();
                foreach (var next in tables.Where(t => !seen.Contains(t) && Adjacent(cur, t)))
                {
                    seen.Add(next);
                    comp.Add(next);
                    queue.Enqueue(next);
                }
            }
            result.Add(comp);
        }
        return result;
    }

    private static bool Adjacent(TableInfo a, TableInfo b) =>
        a.Columns.Any(c => Same(c.References, b.Name)) || b.Columns.Any(c => Same(c.References, a.Name));

    private static bool Same(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    internal static HashSet<string> Words(string text) => WordList(text).ToHashSet();

    internal static List<string> WordList(string text) =>
        WordPattern().Matches(text).Select(m => Normalize(m.Value)).Where(w => w.Length > 0).ToList();

    // Lowercase, and a crude singular so "studies" ~ "study" and "reports" ~ "report".
    internal static string Normalize(string word)
    {
        var w = word.ToLowerInvariant();
        if (w.Length > 4 && w.EndsWith("ies")) return w[..^3] + "y";
        if (w.Length > 3 && w.EndsWith('s') && !w.EndsWith("ss")) return w[..^1];
        return w;
    }

    [GeneratedRegex(@"[A-Za-z0-9\-]+")]
    private static partial Regex WordPattern();
}
