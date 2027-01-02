using System.Text.Json;
using SqlLens.Core.Catalog;
using SqlLens.Core.Validation;

namespace SqlLens.Core.Glossary;

/// <summary>
/// One business term and what it means in SQL. Set exactly one of <see cref="Filter"/> (a condition, such as
/// RPT_STAT IN ('F', 'A')) and <see cref="Column"/> (an expression to use, such as SIGN_DT).
/// A phrase matches when its words appear in the question in order, close together.
/// </summary>
public sealed record GlossaryEntry(
    string Term,
    IReadOnlyList<string> Phrases,
    IReadOnlyList<string> Tables,
    string? Filter = null,
    string? Column = null,
    string? Note = null);

public interface IGlossary
{
    IReadOnlyList<GlossaryEntry> Select(string question);
}

/// <summary>
/// Business terms: a seed file (in the repo) plus the user's own local file, which wins on the same term.
/// Only entries whose term is in the question reach the prompt: that keeps prompts small (reading them is the
/// main cost on a CPU) and keeps rules away from questions they do not apply to. Entries are checked against the
/// catalog, so a rule about a renamed or hidden column is dropped instead of misleading the model.
/// </summary>
public sealed class BusinessGlossary : IGlossary
{
    private const int MaxWordsBetween = 2; // "final CT reports" and "reports that are final" still match

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private readonly List<GlossaryEntry> _entries = [];

    public int MaxEntries { get; init; } = 4;
    public IReadOnlyList<GlossaryEntry> All => _entries;
    public IReadOnlyList<(GlossaryEntry Entry, string Reason)> Rejected { get; }

    public BusinessGlossary(IEnumerable<GlossaryEntry> entries, ISqlValidator validator, string schemaName = "lens")
    {
        var rejected = new List<(GlossaryEntry, string)>();
        foreach (var e in entries)
        {
            if (Check(e, validator, schemaName) is { } problem) rejected.Add((e, problem));
            else _entries.Add(e);
        }
        Rejected = rejected;
    }

    public static async Task<BusinessGlossary> LoadAsync(string? seedPath, string? userPath, ISqlValidator validator,
        string schemaName = "lens", CancellationToken ct = default)
    {
        var byTerm = new Dictionary<string, GlossaryEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in new[] { seedPath, userPath })
            if (path is not null && File.Exists(path))
                foreach (var e in JsonSerializer.Deserialize<List<GlossaryEntry>>(await File.ReadAllTextAsync(path, ct), Json) ?? [])
                    byTerm[e.Term ?? ""] = e;
        return new BusinessGlossary(byTerm.Values, validator, schemaName);
    }

    public IReadOnlyList<GlossaryEntry> Select(string question)
    {
        var words = TableRetriever.WordList(question);
        return _entries.Where(e => e.Phrases.Any(p => Contains(words, TableRetriever.WordList(p)))).Take(MaxEntries).ToList();
    }

    public static string DefaultUserPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SqlLens", "glossary.json");

    private static string? Check(GlossaryEntry e, ISqlValidator validator, string schemaName)
    {
        if (string.IsNullOrWhiteSpace(e.Term)) return "no term";
        if (e.Phrases is not { Count: > 0 } || e.Phrases.Any(p => TableRetriever.WordList(p).Count == 0)) return "needs at least one phrase, none of them empty";
        if (e.Tables is not { Count: > 0 }) return "no tables";
        if (string.IsNullOrWhiteSpace(e.Filter) == string.IsNullOrWhiteSpace(e.Column)) return "set either filter or column";
        // Newlines and comments could hide text from the check below but still reach the prompt.
        if (new[] { e.Term, e.Filter, e.Column, e.Note }.Any(s => s is not null && (s.Contains('\n') || s.Contains("--") || s.Contains("/*"))))
            return "line breaks and SQL comments are not allowed";

        var from = string.Join(" CROSS JOIN ", e.Tables.Select(t => $"{schemaName}.{t}"));
        var result = validator.Validate(e.Filter is not null
            ? $"SELECT 1 AS ok FROM {from} WHERE ({e.Filter})"
            : $"SELECT ({e.Column}) AS v FROM {from}");
        return result.IsValid ? null : string.Join("; ", result.Errors);
    }

    /// <summary>True when the phrase's words appear in order with at most a few words between neighbours.</summary>
    private static bool Contains(IReadOnlyList<string> words, IReadOnlyList<string> phrase)
    {
        bool From(int start, int part)
        {
            if (part == phrase.Count) return true;
            for (int i = start; i < words.Count && i <= start + MaxWordsBetween; i++)
                if (words[i] == phrase[part] && From(i + 1, part + 1)) return true;
            return false;
        }
        for (int i = 0; i < words.Count; i++)
            if (words[i] == phrase[0] && From(i + 1, 1)) return true;
        return false;
    }
}
