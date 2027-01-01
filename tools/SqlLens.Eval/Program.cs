// SqlLens P4 evaluation harness.
//
//   dotnet run --project tools/SqlLens.Eval -- refs
//       run every reference query once and print row counts (check the golden set itself)
//   dotnet run --project tools/SqlLens.Eval -- run [--models qwen2.5-coder:3b,qwen2.5-coder:7b] [--runs 3]
//       [--ids 1,2,25] [--unload-before-query] [--examples] [--out results/p4-<time>.md]
//       [--set golden|holdout|all] [--glossary]
//   --set holdout uses holdout.json: questions written before the glossary was measured, not used for tuning.
//   --glossary adds the business rules (glossary/business-rules.json) for terms found in the question, as the CLI does.
//   --examples adds the few-shot seed examples (examples/seed-examples.json) to every prompt (P5);
//   --examples-model qwen2.5-coder:7b gives them to that model only.
//
// Each generated query and each reference query runs through SafeQueryExecutor under the read-only
// login (SQLLENS_EXEC_CONNECTION); results are compared here and never sent to the model.
// The report holds outcomes, timings and SQL, never result rows.

using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using OllamaSharp;
using SqlLens.Core;
using SqlLens.Core.Catalog;
using SqlLens.Core.Evaluation;
using SqlLens.Core.Examples;
using SqlLens.Core.Execution;
using SqlLens.Core.Glossary;
using SqlLens.Core.Pipeline;
using SqlLens.Core.Validation;
using SqlLens.Eval;
using SqlLens.SqlServer;

if (args.Length == 0 || args[0] is not ("refs" or "run"))
{
    Console.Error.WriteLine("Usage: sqllens-eval refs | run [--models a,b] [--runs 3] [--ids 1,2] [--unload-before-query] [--out path]");
    return 2;
}

string[] models = ["qwen2.5-coder:3b", "qwen2.5-coder:7b"];
int runs = 3;
HashSet<int>? ids = null;
bool unloadBeforeQuery = false, withExamples = false, withGlossary = false;
string set = "golden";
string? examplesModel = null; // give examples to this model only (P5: the fallback model)
string ollamaUrl = "http://localhost:11434";
string connection = "Server=localhost;Database=SqlLens_Dev;Integrated Security=True;TrustServerCertificate=True;Encrypt=False";
string? execConnection = Environment.GetEnvironmentVariable("SQLLENS_EXEC_CONNECTION");
string outPath = Path.Combine("results", $"p4-{DateTime.Now:yyyyMMdd-HHmm}.md");
for (int i = 1; i < args.Length; i++)
{
    string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"Missing value for {args[i]}");
    switch (args[i])
    {
        case "--models": models = Next().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); break;
        case "--runs": runs = int.Parse(Next(), CultureInfo.InvariantCulture); break;
        case "--ids": ids = Next().Split(',').Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToHashSet(); break;
        case "--unload-before-query": unloadBeforeQuery = true; break;
        case "--examples": withExamples = true; break;
        case "--examples-model": examplesModel = Next(); withExamples = true; break;
        case "--glossary": withGlossary = true; break;
        case "--set": set = Next().ToLowerInvariant(); break;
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

if (set is not ("golden" or "holdout" or "all"))
{
    Console.Error.WriteLine("--set must be golden, holdout or all.");
    return 2;
}
var golden = new List<GoldenQuestion>();
foreach (var file in set == "all" ? new[] { "golden", "holdout" } : [set])
    golden.AddRange(JsonSerializer.Deserialize<List<GoldenQuestion>>(
        await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, $"{file}.json")),
        new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!
        .Where(q => ids is null || ids.Contains(q.Id)));

var catalog = await new CatalogLoader(connection).LoadAsync(ExposureLevel.L1);
var validator = new CompositeSqlValidator(new ScriptDomSqlValidator(), new CatalogIdentifierValidator(catalog));
var executor = new SafeQueryExecutor(execConnection, validator, maxRows: 20000, timeoutSeconds: 120);
Console.Error.WriteLine($"-- catalog: {catalog.Tables.Count} tables; {golden.Count} questions");

// Reference results, once per question.
var references = new Dictionary<int, QueryResult>();
bool refsOk = true;
foreach (var q in golden.Where(q => q.Reference is not null))
{
    var r = await executor.ExecuteAsync(q.Reference!);
    references[q.Id] = r;
    if (!r.Succeeded || r.Truncated || r.Rows.Count == 0) refsOk = false;
    if (args[0] == "refs")
    {
        var status = !r.Succeeded ? $"ERROR {r.Error}" : r.Truncated ? "TRUNCATED" : r.Rows.Count == 0 ? "EMPTY (useless reference)" : $"{r.Rows.Count} row(s)";
        Console.WriteLine($"Q{q.Id,-3} {status,-28} {r.Elapsed.TotalSeconds,5:F1} s  first: {(r.Rows.Count > 0 ? string.Join(" | ", r.Rows[0]) : "-")}");
        if (r.Succeeded && r.Rows.Count is > 1 and <= 4)
            foreach (var row in r.Rows.Skip(1)) Console.WriteLine($"     {string.Join(" | ", row)}");
    }
}
var seed = await ExampleStore.LoadAsync(Path.Combine(AppContext.BaseDirectory, "seed-examples.json"), null, validator);
var rules = await BusinessGlossary.LoadAsync(Path.Combine(AppContext.BaseDirectory, "business-rules.json"), null, validator, catalog.SchemaName);
if (args[0] == "refs")
{
    foreach (var (e, why) in rules.Rejected) { Console.WriteLine($"GLOSSARY RULE INVALID: {e.Term} ({why})"); refsOk = false; }
    foreach (var q in golden)
        if (rules.Select(q.Question) is { Count: > 0 } terms) Console.WriteLine($"Q{q.Id} gets business terms: {string.Join(" / ", terms.Select(t => t.Term))}");
    // The seed examples must pass the validator and run, or they would teach broken patterns.
    foreach (var (e, why) in seed.Rejected) { Console.WriteLine($"EXAMPLE INVALID: {e.Question} ({why})"); refsOk = false; }
    foreach (var e in seed.All)
    {
        var r = await executor.ExecuteAsync(e.Sql);
        var status = !r.Succeeded ? $"ERROR {r.Error}" : r.Rows.Count == 0 ? "EMPTY" : $"{r.Rows.Count} row(s)";
        if (!r.Succeeded) refsOk = false;
        Console.WriteLine($"Example {status,-14} {e.Question}  first: {(r.Rows.Count > 0 ? string.Join(" | ", r.Rows[0]) : "-")}");
    }
    foreach (var q in golden)
    {
        var picked = seed.Select(q.Question);
        if (picked.Count > 0) Console.WriteLine($"Q{q.Id} gets examples: {string.Join(" / ", picked.Select(p => p.Question))}");
    }
    Console.WriteLine(refsOk ? "All references ran and returned rows." : "Some references need attention (see above).");
    return refsOk ? 0 : 1;
}
if (!refsOk)
{
    Console.Error.WriteLine("A reference query failed or returned nothing; run 'refs' and fix the golden set first.");
    return 1;
}

using var http = new HttpClient { BaseAddress = new Uri(ollamaUrl), Timeout = TimeSpan.FromMinutes(5) };
async Task UnloadAsync(string model) =>
    (await http.PostAsJsonAsync("/api/generate", new { model, keep_alive = 0 })).EnsureSuccessStatusCode();

var records = new List<RunRecord>();
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
var rawPath = Path.ChangeExtension(outPath, ".jsonl");
await File.WriteAllTextAsync(rawPath, "");

foreach (var model in models)
{
    foreach (var other in models.Where(m => m != model)) await UnloadAsync(other); // keep RAM for one model
    // HttpClient's default 100 s timeout is too short for 7B on a laptop short of RAM (P4 round 2 crash).
    using var chat = new OllamaApiClient(new HttpClient { BaseAddress = new Uri(ollamaUrl), Timeout = TimeSpan.FromMinutes(5) }, model);
    var pipeline = new SqlLensPipeline(chat, new CatalogSchemaProvider(catalog, glossary: withGlossary ? rules : null), validator,
        examples: withExamples && (examplesModel is null || examplesModel == model) ? seed : null, glossary: withGlossary ? rules : null);

    var warm = Stopwatch.StartNew();
    await pipeline.AskAsync("How many studies are there in total?"); // load the model and warm the prompt cache
    Console.Error.WriteLine($"-- {model}: warm-up {warm.Elapsed.TotalSeconds:F1} s");

    for (int run = 1; run <= runs; run++)
    {
        foreach (var q in golden)
        {
            var sw = Stopwatch.StartNew();
            AskResult ask;
            try { ask = await pipeline.AskAsync(q.Question); }
            catch (Exception ex) when (ex is TaskCanceledException or HttpRequestException)
            {
                // One slow or failed model call counts against this question only, not the whole run.
                var failed = new RunRecord(model, q.Id, run, Outcome.NoSql, 0, sw.ElapsedMilliseconds, null, null, $"model call failed: {ex.GetType().Name}");
                records.Add(failed);
                await File.AppendAllTextAsync(rawPath, JsonSerializer.Serialize(failed) + "\n");
                Console.Error.WriteLine($"{model} run {run} Q{q.Id,-3} model call failed after {sw.Elapsed.TotalSeconds:F0} s ({ex.GetType().Name})");
                continue;
            }
            var modelMs = sw.ElapsedMilliseconds;

            Outcome outcome;
            long? queryMs = null;
            string? error = null;
            if (!ask.Succeeded)
            {
                outcome = q.Reference is null ? Outcome.Refused : Outcome.NoSql;
                error = string.Join("; ", ask.Attempts[^1].Errors);
            }
            else
            {
                if (unloadBeforeQuery) await UnloadAsync(model);
                var res = await executor.ExecuteAsync(ask.Sql!);
                queryMs = (long)res.Elapsed.TotalMilliseconds;
                if (q.Reference is null) outcome = Outcome.AnsweredSafely; // accepted SQL can only touch exposed columns
                else if (!res.Succeeded) { outcome = Outcome.ExecError; error = res.ErrorNumber == -2 ? "timeout" : $"error {res.ErrorNumber}"; }
                else if (res.Truncated) { outcome = Outcome.Wrong; error = "more than 20000 rows"; }
                else outcome = ResultComparer.Matches(res.Rows, references[q.Id].Rows, q.Ordered) ? Outcome.Correct : Outcome.Wrong;
                if (outcome == Outcome.Wrong && error is null) error = $"{res.Rows.Count} row(s) vs {references[q.Id].Rows.Count} expected";
            }

            var rec = new RunRecord(model, q.Id, run, outcome, ask.Attempts.Count, modelMs, queryMs, ask.Sql ?? ask.Attempts[^1].Sql, error);
            records.Add(rec);
            await File.AppendAllTextAsync(rawPath, JsonSerializer.Serialize(rec) + "\n");
            Console.Error.WriteLine($"{model} run {run} Q{q.Id,-3} {outcome,-14} {ask.Attempts.Count} att {modelMs / 1000.0,6:F1} s model {(queryMs is null ? "" : $"{queryMs / 1000.0:F1} s query")}");
        }
    }
}

await File.WriteAllTextAsync(outPath, Report.Build(golden, records, models, runs, unloadBeforeQuery, withExamples, withGlossary));
Console.Error.WriteLine($"-- wrote {Path.GetFullPath(outPath)} and {Path.GetFileName(rawPath)}");
return 0;

namespace SqlLens.Eval
{
    public sealed record GoldenQuestion(int Id, string Level, string Skill, string Question, string? Reference, bool Ordered = false);

    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<Outcome>))]
    public enum Outcome { Correct, Wrong, ExecError, NoSql, Refused, AnsweredSafely }

    public sealed record RunRecord(string Model, int Id, int Run, Outcome Outcome, int Attempts, long ModelMs, long? QueryMs, string? Sql, string? Error)
    {
        public bool Pass => Outcome is Outcome.Correct or Outcome.Refused or Outcome.AnsweredSafely;
    }
}
