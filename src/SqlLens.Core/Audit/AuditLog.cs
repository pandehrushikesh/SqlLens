using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace SqlLens.Core.Audit;

/// <summary>
/// One line per question. It records what was asked for and what happened, in counts:
/// never result rows, never the question text (only its hash), and SQL with string literals
/// replaced by '?', because a literal such as a name typed into the question can be PHI.
/// Database error messages are not stored either (they can quote data values); only the number.
/// </summary>
public sealed record AuditEntry(
    DateTimeOffset At,
    string Model,
    string QuestionSha256,
    int QuestionLength,
    int Attempts,
    bool Accepted,
    string? Sql,
    bool Executed = false,
    bool Declined = false,
    int? RowCount = null,
    bool Truncated = false,
    long? ElapsedMs = null,
    int? ErrorNumber = null,
    bool UsedFallback = false,
    bool SavedExample = false)
{
    public static AuditEntry ForQuestion(string model, string question, int attempts, bool accepted, string? sql) =>
        new(DateTimeOffset.Now, model, Hash(question), question.Length, attempts, accepted,
            sql is null ? null : SqlRedactor.RedactLiterals(sql));

    private static string Hash(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
}

public static class SqlRedactor
{
    /// <summary>Replaces every string literal token with '?'. Numbers, names and structure stay.</summary>
    public static string RedactLiterals(string sql)
    {
        var tokens = new TSql160Parser(initialQuotedIdentifiers: true).GetTokenStream(new StringReader(sql), out var errors);
        if (errors.Count > 0) return "-- unparsable SQL not logged";
        var sb = new StringBuilder(sql.Length);
        foreach (var t in tokens)
        {
            if (t.TokenType == TSqlTokenType.EndOfFile) break;
            sb.Append(t.TokenType is TSqlTokenType.AsciiStringLiteral or TSqlTokenType.UnicodeStringLiteral ? "'?'" : t.Text);
        }
        return sb.ToString();
    }
}

public sealed class AuditLog(string path)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public string Path { get; } = path;

    public static string DefaultPath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SqlLens", "audit.jsonl");

    public async Task WriteAsync(AuditEntry entry, CancellationToken ct = default)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
        await File.AppendAllTextAsync(Path, JsonSerializer.Serialize(entry, Json) + Environment.NewLine, ct);
    }
}
