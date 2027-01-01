using System.Text.Json;
using System.Text.Json.Serialization;
using SqlLens.Core.Catalog;
using SqlLens.Core.Validation;

namespace SqlLens.Core.Examples;

/// <summary>A question with SQL that a person has checked. Shown to the model as a pattern to follow.</summary>
public sealed record Example(string Question, string Sql, string Source = "user", DateTimeOffset? AddedAt = null);

public interface IExampleSource
{
    IReadOnlyList<Example> Select(string question);
}

/// <summary>
/// Few-shot examples: a curated seed file (in the repo) plus examples the user verified (a local file).
/// Only examples whose SQL still passes the validator are kept, so a schema change cannot feed stale
/// patterns to the model. Selection is lexical, like table retrieval: shared content words.
/// The user file stays on this machine; it holds the user's own questions and never leaves it.
/// </summary>
public sealed class ExampleStore : IExampleSource
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // Words that say nothing about which pattern fits.
    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "how", "many", "much", "the", "what", "which", "who", "of", "in", "for", "each", "per", "show", "and", "a", "an",
        "is", "are", "were", "was", "did", "do", "does", "with", "by", "to", "from", "all", "number", "list", "give", "me",
        "that", "there", "their", "its", "on", "at", "or", "as", "be", "ha", "have", "had", "it", "name", "count", "total",
    };

    private readonly List<Example> _examples;
    private readonly string? _userPath;

    public int MaxExamples { get; init; } = 2;
    public int MinSharedWords { get; init; } = 2;
    public IReadOnlyList<Example> All => _examples;
    public IReadOnlyList<(Example Example, string Reason)> Rejected { get; }

    public ExampleStore(IEnumerable<Example> examples, ISqlValidator validator, string? userPath = null)
    {
        _userPath = userPath;
        var kept = new List<Example>();
        var rejected = new List<(Example, string)>();
        foreach (var e in examples)
        {
            var v = validator.Validate(e.Sql);
            if (v.IsValid) kept.Add(e); else rejected.Add((e, string.Join("; ", v.Errors)));
        }
        _examples = kept;
        Rejected = rejected;
    }

    public static async Task<ExampleStore> LoadAsync(string? seedPath, string? userPath, ISqlValidator validator, CancellationToken ct = default)
    {
        var all = new List<Example>();
        foreach (var (path, source) in new[] { (seedPath, "seed"), (userPath, "user") })
            if (path is not null && File.Exists(path))
                all.AddRange((JsonSerializer.Deserialize<List<Example>>(await File.ReadAllTextAsync(path, ct), Json) ?? [])
                    .Select(e => e with { Source = source }));
        return new ExampleStore(all, validator, userPath);
    }

    public IReadOnlyList<Example> Select(string question)
    {
        var words = ContentWords(question);
        return _examples
            .Select(e => (e, Shared: ContentWords(e.Question).Count(words.Contains)))
            .Where(x => x.Shared >= MinSharedWords)
            .OrderByDescending(x => x.Shared).ThenBy(x => x.e.Source == "user" ? 0 : 1) // the user's own first on ties
            .Take(MaxExamples)
            .Select(x => x.e)
            .ToList();
    }

    /// <summary>Saves a verified example to the local user file. Returns false if the same question is already there.</summary>
    public async Task<bool> AddAsync(string question, string sql, CancellationToken ct = default)
    {
        if (_userPath is null) throw new InvalidOperationException("No user examples file configured.");
        var key = Key(question);
        var user = File.Exists(_userPath)
            ? JsonSerializer.Deserialize<List<Example>>(await File.ReadAllTextAsync(_userPath, ct), Json) ?? []
            : [];
        if (user.Any(e => Key(e.Question) == key)) return false;
        var example = new Example(question.Trim(), sql.Trim(), "user", DateTimeOffset.Now);
        user.Add(example);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_userPath))!);
        await File.WriteAllTextAsync(_userPath, JsonSerializer.Serialize(user, Json), ct);
        _examples.Add(example);
        return true;
    }

    public static string DefaultUserPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SqlLens", "examples.json");

    private static string Key(string q) => string.Join(' ', TableRetriever.Words(q).Order());

    private static HashSet<string> ContentWords(string text) =>
        TableRetriever.Words(text).Where(w => !StopWords.Contains(w) && !int.TryParse(w, out _)).ToHashSet();
}
