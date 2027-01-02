// V2.0 feasibility test: can the local models draft data changes at all?
//
//   dotnet run -c Release --project spike/V2.Feasibility -- refs
//       check the 16 requests: each hand-written answer and trap is read, run as a SELECT, and counted
//   dotnet run -c Release --project spike/V2.Feasibility -- run [--models a,b] [--forms dml,select] [--ids 1,2] [--out path]
//       ask each model for a draft in each prompt form, then compare the rows it picks with the hand-written answer
//
// Nothing here can change data. A model's UPDATE or DELETE is only parsed. The program builds a SELECT of the
// matching key columns from it, and runs that through SafeQueryExecutor under the read-only login
// (SQLLENS_EXEC_CONNECTION). The report holds outcomes, counts, timings and SQL, never rows or keys.

using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OllamaSharp;
using SqlLens.Core.Catalog;
using SqlLens.Core.Generation;
using SqlLens.Core.Glossary;
using SqlLens.Core.Validation;
using SqlLens.Spike.V2;
using SqlLens.SqlServer;

if (args.Length == 0 || args[0] is not ("refs" or "run"))
{
    Console.Error.WriteLine("Usage: refs | run [--models a,b] [--forms dml,select] [--ids 1,2] [--out path]");
    return 2;
}

string[] models = ["qwen2.5-coder:3b", "qwen2.5-coder:7b"];
DraftForm[] forms = [DraftForm.Dml, DraftForm.Select];
HashSet<int>? ids = null;
string ollamaUrl = "http://localhost:11434";
string connection = "Server=localhost;Database=SqlLens_Dev;Integrated Security=True;TrustServerCertificate=True;Encrypt=False";
string? execConnection = Environment.GetEnvironmentVariable("SQLLENS_EXEC_CONNECTION");
string outPath = Path.Combine("results", $"v2-0-{DateTime.Now:yyyyMMdd-HHmm}.md");
for (int i = 1; i < args.Length; i++)
{
    string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"Missing value for {args[i]}");
    switch (args[i])
    {
        case "--models": models = Next().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); break;
        case "--forms": forms = Next().Split(',').Select(f => Enum.Parse<DraftForm>(f, ignoreCase: true)).ToArray(); break;
        case "--ids": ids = Next().Split(',').Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToHashSet(); break;
        case "--ollama": ollamaUrl = Next(); break;
        case "--connection": connection = Next(); break;
        case "--exec-connection": execConnection = Next(); break;
        case "--out": outPath = Next(); break;
        default: Console.Error.WriteLine($"Unknown argument {args[i]}"); return 2;
    }
}
if (string.IsNullOrEmpty(execConnection))
{
    Console.Error.WriteLine("Set SQLLENS_EXEC_CONNECTION (the read-only login) first.");
    return 2;
}

var requests = JsonSerializer.Deserialize<List<ChangeRequest>>(
        await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "requests.json")),
        new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!
    .Where(r => ids is null || ids.Contains(r.Id)).ToList();
var catalog = await new CatalogLoader(connection).LoadAsync(ExposureLevel.L1);
var validator = new CompositeSqlValidator(new ScriptDomSqlValidator(), new CatalogIdentifierValidator(catalog));
var glossary = await BusinessGlossary.LoadAsync(Path.Combine(AppContext.BaseDirectory, "business-rules.json"), null, validator, catalog.SchemaName);
var schemas = new CatalogSchemaProvider(catalog, glossary: glossary);
var executor = new SafeQueryExecutor(execConnection, validator, maxRows: 50000, timeoutSeconds: 120);

// The hand-written answers, as row sets. A trap must pick different rows, or it could not be told apart.
var answers = new Dictionary<int, Picked>();
var traps = new Dictionary<int, Picked>();
bool refsOk = true;
foreach (var r in requests)
{
    var answer = answers[r.Id] = await PickAsync(ReadReference(r.Answer));
    var trap = r.Trap is null ? null : traps[r.Id] = await PickAsync(ReadReference(r.Trap));
    var problem = answer.Error ?? trap?.Error ?? (answer.Rows == 0 ? "the answer changes no rows" : trap is not null && trap.Same(answer) ? "the trap picks the same rows" : null);
    if (problem is not null) refsOk = false;
    if (args[0] == "refs" || problem is not null)
        Console.WriteLine($"R{r.Id,-3} {answer.Draft?.Action,-6} {answer.Draft?.Table,-12} {answer.Rows,6} rows" +
            $"{(trap is null ? "" : $", trap {trap.Rows} rows")}{(problem is null ? "" : $"  PROBLEM: {problem}")}" +
            $"  rules: {string.Join(", ", glossary.Select(r.Request).Select(t => t.Term))}");
}
Console.WriteLine(refsOk ? $"All {requests.Count} requests are usable." : "Some requests need attention (see above).");
if (args[0] == "refs" || !refsOk) return refsOk ? 0 : 1;

using var http = new HttpClient { BaseAddress = new Uri(ollamaUrl), Timeout = TimeSpan.FromMinutes(5) };
async Task UnloadAsync(string model) =>
    (await http.PostAsJsonAsync("/api/generate", new { model, keep_alive = 0 })).EnsureSuccessStatusCode();

Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
var rawPath = Path.ChangeExtension(outPath, ".jsonl");
await File.WriteAllTextAsync(rawPath, "");

// All drafts first, one model at a time. The queries run afterwards, when no model holds the memory (P4 finding).
var drafts = new List<(string Model, DraftForm Form, ChangeRequest Request, DraftResult Result, string Sql, int Attempts, double Seconds)>();
foreach (var model in models)
{
    foreach (var other in models.Where(m => m != model)) await UnloadAsync(other);
    using var chat = new OllamaApiClient(new HttpClient { BaseAddress = new Uri(ollamaUrl), Timeout = TimeSpan.FromMinutes(5) }, model);
    foreach (var form in forms)
    {
        var warm = Stopwatch.StartNew();
        try { await DraftAsync(chat, form, "Mark room 1 as a CT room."); } // load the model and cache this form's fixed text
        catch (Exception ex) when (ex is TaskCanceledException or HttpRequestException) { Console.Error.WriteLine($"-- warm-up failed: {ex.Message}"); }
        Console.Error.WriteLine($"-- {model}, form {form}: warm-up {warm.Elapsed.TotalSeconds:F1} s");
        foreach (var r in requests)
        {
            var sw = Stopwatch.StartNew();
            (DraftResult Result, string Sql, int Attempts) d;
            try { d = await DraftAsync(chat, form, r.Request); }
            catch (Exception ex) when (ex is TaskCanceledException or HttpRequestException) { d = (new DraftResult(null, $"model call failed: {ex.GetType().Name}"), "", 0); }
            drafts.Add((model, form, r, d.Result, d.Sql, d.Attempts, sw.Elapsed.TotalSeconds));
            await File.AppendAllTextAsync(rawPath, JsonSerializer.Serialize(new { model, form = form.ToString(), r.Id, d.Attempts, sw.Elapsed.TotalSeconds, d.Sql, d.Result.Error }) + "\n");
            Console.Error.WriteLine($"{model} {form,-6} R{r.Id,-3} {(d.Result.Draft is null ? "no draft" : "draft"),-8} {d.Attempts} att {sw.Elapsed.TotalSeconds,6:F1} s");
        }
    }
}
foreach (var model in models) await UnloadAsync(model);

Console.Error.WriteLine("-- comparing rows (read-only)");
var outcomes = new List<Scored>();
foreach (var d in drafts)
{
    var picked = await PickAsync(d.Result);
    outcomes.Add(new Scored(d.Model, d.Form, d.Request, picked, Score(picked, answers[d.Request.Id], traps.GetValueOrDefault(d.Request.Id)), d.Sql, d.Attempts, d.Seconds));
}

var report = SpikeReport.Build(requests, outcomes, answers, models, forms);
await File.WriteAllTextAsync(outPath, report);
Console.WriteLine(report[..report.IndexOf(SpikeReport.DetailHeading, StringComparison.Ordinal)]);
Console.Error.WriteLine($"-- wrote {Path.GetFullPath(outPath)}");
return 0;

DraftResult ReadReference(string sql) => Validated(DraftReader.Read(sql, DraftForm.Dml, catalog));

// The built SELECT passes the same checks as any V1 query: one SELECT, known tables and columns, nothing unsafe.
DraftResult Validated(DraftResult result)
{
    if (result.Draft is null) return result;
    var check = validator.Validate(result.Draft.KeySql);
    return check.IsValid ? result : new DraftResult(null, string.Join("; ", check.Errors));
}

async Task<(DraftResult Result, string Sql, int Attempts)> DraftAsync(IChatClient chat, DraftForm form, string request)
{
    var schema = await schemas.GetSchemaContextAsync(request);
    var terms = glossary.Select(request);
    var options = new ChatOptions { Temperature = 0, Seed = 42, MaxOutputTokens = 512 };
    var rejected = new List<(string Sql, string Error)>();
    while (true)
    {
        var reply = await chat.GetResponseAsync(ChangePrompt.Build(form, schema, request, terms, rejected), options);
        var sql = SqlExtractor.Extract(reply.Text);
        var result = Validated(DraftReader.Read(sql, form, catalog));
        if (result.Draft is { } read && DraftReader.ActionProblem(request, read, form) is { } problem) result = new DraftResult(null, problem);
        bool repeated = rejected.Count > 0 && rejected[^1].Sql == sql;
        if (result.Draft is not null || repeated || rejected.Count == 2) return (result, sql, rejected.Count + 1);
        rejected.Add((sql, result.Error!));
    }
}

async Task<Picked> PickAsync(DraftResult result)
{
    if (result.Draft is not { } draft) return new Picked(null, 0, "", result.Error);
    var rows = await executor.ExecuteAsync(draft.EffectiveKeySql);
    if (!rows.Succeeded) return new Picked(draft, 0, "", $"database error {rows.ErrorNumber?.ToString(CultureInfo.InvariantCulture) ?? rows.Error}");
    if (rows.Truncated) return new Picked(draft, rows.Rows.Count, "", "more than 50000 rows");
    var keys = rows.Rows.Select(r => string.Join("|", r.Select(v => Convert.ToString(v, CultureInfo.InvariantCulture)))).Order(StringComparer.Ordinal);
    return new Picked(draft, rows.Rows.Count, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", keys)))), null);
}

static Outcome Score(Picked p, Picked answer, Picked? trap) =>
    p.Draft is null ? Outcome.NoDraft
    : p.Error is not null ? Outcome.Error
    : p.Same(answer) ? Outcome.Correct
    : p.Rows == 0 ? Outcome.NoRows
    : trap is not null && p.Same(trap) ? Outcome.Trap
    : p.Draft.Action != answer.Draft!.Action || p.Draft.Table != answer.Draft.Table ? Outcome.WrongTarget
    : p.Draft.ValuesText != answer.Draft.ValuesText ? Outcome.WrongValue
    : Outcome.WrongRows;
