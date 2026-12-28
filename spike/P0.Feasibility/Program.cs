// SqlLens P0 feasibility spike.
// Measures, per local Ollama model: cold load time, RAM, prompt/generation speed and
// end-to-end latency on 10 text-to-SQL questions, and checks each answer with ScriptDom.
// Correctness is scored by hand afterwards in the generated Markdown report.
//
// Deliberately calls the Ollama REST API directly (not Microsoft.Extensions.AI) because
// the raw response carries the timing fields we want to measure. P2 puts the LLM behind
// an interface; this spike is throwaway.

using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.SqlServer.TransactSql.ScriptDom;

var opts = Options.Parse(args);
var schemaSql = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "schema.sql"));
var questions = JsonSerializer.Deserialize<List<Question>>(
    File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "questions.json")),
    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
if (opts.Limit > 0) questions = questions.Take(opts.Limit).ToList();

var catalog = SchemaCatalog.FromDdl(schemaSql);
Console.WriteLine($"Schema: {catalog.Tables.Count} tables, {catalog.Columns.Count} distinct columns. Questions: {questions.Count}.");

using var http = new HttpClient { BaseAddress = new Uri(opts.OllamaUrl), Timeout = TimeSpan.FromMinutes(3) };
var ollama = new OllamaClient(http);

var allResults = new List<ModelResult>();
foreach (var model in opts.Models)
{
    Console.WriteLine();
    Console.WriteLine($"=== {model} ===");
    try
    {
        allResults.Add(await RunModel(model));
    }
    catch (Exception ex)
    {
        Console.WriteLine($"  FAILED: {ex.Message}");
        allResults.Add(new ModelResult(model, ex.Message, 0, 0, 0, []));
    }
}

Directory.CreateDirectory(opts.OutDir);
var stamp = DateTime.Now.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture);
var mdPath = Path.Combine(opts.OutDir, $"p0-{stamp}.md");
var jsonPath = Path.Combine(opts.OutDir, $"p0-{stamp}.json");
File.WriteAllText(mdPath, Report.ToMarkdown(allResults, questions, opts));
File.WriteAllText(jsonPath, JsonSerializer.Serialize(allResults, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine();
Console.WriteLine($"Report: {Path.GetFullPath(mdPath)}");
Console.WriteLine($"Raw:    {Path.GetFullPath(jsonPath)}");
return 0;

async Task<ModelResult> RunModel(string model)
{
    // Unload everything so the first call measures a true cold load.
    await ollama.UnloadAll();
    await Task.Delay(2000);
    long baselineRam = RamProbe.OllamaWorkingSet();

    var answers = new List<Answer>();
    long peakRam = 0;
    double coldLoadSec = 0;

    for (int run = 1; run <= opts.Runs; run++)
    {
        foreach (var q in questions)
        {
            var messages = Prompt.Build(schemaSql, q.Text, opts, model);
            var sw = Stopwatch.StartNew();
            var resp = await ollama.Chat(model, messages, opts.NumCtx);
            sw.Stop();

            if (answers.Count == 0) coldLoadSec = resp.LoadSec;
            peakRam = Math.Max(peakRam, RamProbe.OllamaWorkingSet());

            var sql = SqlExtract.FromModelText(resp.Content);
            var check = SqlCheck.Run(sql, catalog);
            var a = new Answer(q.Id, run, sw.Elapsed.TotalSeconds, resp.LoadSec, resp.PromptTokens,
                resp.PromptSec, resp.EvalTokens, resp.EvalSec, sql, check);
            answers.Add(a);

            Console.WriteLine(
                $"  run {run} q{q.Id,-2} {a.WallSec,6:F1}s  prompt {a.PromptTokens,5} tok/{a.PromptSec,5:F1}s  " +
                $"gen {a.EvalTokens,4} tok/{a.EvalSec,5:F1}s  parse={(check.Parses ? "ok" : "FAIL")} " +
                $"select={(check.SingleSelect ? "ok" : "NO")}" +
                (check.UnknownTables.Count > 0 ? $" unknownTables={string.Join(",", check.UnknownTables)}" : "") +
                (check.SuspectColumns.Count > 0 ? $" suspectCols={string.Join(",", check.SuspectColumns)}" : ""));
        }
    }

    var loadedSize = await ollama.LoadedSizeBytes(model);
    return new ModelResult(model, null, coldLoadSec, Math.Max(0, peakRam - baselineRam), loadedSize, answers);
}

// ---------------------------------------------------------------------------

record Question(int Id, string Skill, [property: JsonPropertyName("question")] string Text, string Reference);

record Answer(int QuestionId, int Run, double WallSec, double LoadSec, int PromptTokens, double PromptSec,
    int EvalTokens, double EvalSec, string Sql, CheckResult Check);

record ModelResult(string Model, string? Error, double ColdLoadSec, long PeakRamDeltaBytes, long OllamaReportedBytes,
    List<Answer> Answers);

record CheckResult(bool Parses, bool SingleSelect, List<string> ParseErrors, List<string> UnknownTables,
    List<string> SuspectColumns);

record ChatResponse(string Content, double LoadSec, int PromptTokens, double PromptSec, int EvalTokens, double EvalSec);

sealed class Options
{
    public List<string> Models { get; private set; } = ["qwen2.5-coder:3b", "qwen3:4b", "qwen2.5-coder:7b"];
    public string OllamaUrl { get; private set; } = "http://localhost:11434";
    public int Runs { get; private set; } = 1;
    public int NumCtx { get; private set; } = 4096;
    public int Limit { get; private set; }
    public int PromptVersion { get; private set; } = 2;
    public bool SchemaFirst { get; private set; }
    public string OutDir { get; private set; } = "results";

    public static Options Parse(string[] args)
    {
        var o = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"Missing value for {args[i]}");
            switch (args[i])
            {
                case "--models": o.Models = Next().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(); break;
                case "--ollama": o.OllamaUrl = Next(); break;
                case "--runs": o.Runs = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--num-ctx": o.NumCtx = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--limit": o.Limit = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--prompt": o.PromptVersion = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--schema-first": o.SchemaFirst = true; break;
                case "--out": o.OutDir = Next(); break;
                default: throw new ArgumentException($"Unknown argument {args[i]}");
            }
        }
        return o;
    }
}

static class Prompt
{
    // v1: the original prompt (P0 run 1). Included today's date, which made models add
    // spurious "STDY_DT <= today" filters.
    const string SystemV1 =
        "You are a T-SQL assistant for Microsoft SQL Server. " +
        "Write exactly one read-only SELECT statement that answers the question. " +
        "Use only the tables and columns in the schema. " +
        "Return only the SQL inside a ```sql code block, with no explanation.";

    // v2: adds rules for the failure patterns seen in run 1 and drops the date line.
    const string SystemV2 =
        "You are a T-SQL assistant for Microsoft SQL Server. " +
        "Write exactly one read-only SELECT statement that answers the question. " +
        "Use only the tables and columns in the schema. " +
        "Select only the columns needed to answer; prefer names over ids when a name column exists. " +
        "Do not add date filters unless the question asks for a time period. " +
        "For relative dates use GETDATE(). Date columns are datetime: use half-open ranges " +
        "(>= start AND < next start) and CAST(col AS date) when grouping by day. " +
        "Return only the SQL inside a ```sql code block, with no explanation.";

    // QuestionFirst (default) defeats Ollama's prompt-prefix cache, giving worst-case timing.
    // SchemaFirst lets the system prompt and schema be cached across calls, which shows the
    // floor the real pipeline can approach by putting fixed content first.
    public static object[] Build(string schemaSql, string question, Options o, string model)
    {
        var system = o.PromptVersion == 1 ? SystemV1 : SystemV2;
        var datePart = o.PromptVersion == 1 ? $"Today's date is {DateTime.Today:yyyy-MM-dd}.\n\n" : "";
        var schemaPart = $"Schema:\n```sql\n{schemaSql}\n```";
        var user = o.SchemaFirst
            ? $"{schemaPart}\n\n{datePart}Question: {question}"
            : $"Question: {question}\n\n{datePart}{schemaPart}";
        // Belt and braces for Qwen3: the "think": false API flag needs a recent Ollama, so also
        // use the model's own soft switch. Run 2 timed out, most likely from unbounded thinking.
        if (model.StartsWith("qwen3", StringComparison.OrdinalIgnoreCase)) user += "\n/no_think";
        return
        [
            new { role = "system", content = system },
            new { role = "user", content = user }
        ];
    }
}

sealed class OllamaClient(HttpClient http)
{
    public async Task<ChatResponse> Chat(string model, object[] messages, int numCtx)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = JsonSerializer.SerializeToNode(messages),
            ["stream"] = false,
            ["keep_alive"] = "10m",
            ["options"] = new JsonObject { ["temperature"] = 0, ["seed"] = 42, ["num_ctx"] = numCtx, ["num_predict"] = 512 }
        };
        // Qwen3 has a "thinking" mode that would add many seconds on CPU. Turn it off.
        if (model.StartsWith("qwen3", StringComparison.OrdinalIgnoreCase)) body["think"] = false;

        using var resp = await http.PostAsJsonAsync("/api/chat", body);
        var text = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"Ollama {(int)resp.StatusCode}: {text}");

        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        var content = root.TryGetProperty("message", out var m) && m.TryGetProperty("content", out var c) ? c.GetString() ?? "" : "";
        return new ChatResponse(content, Sec(root, "load_duration"), Int(root, "prompt_eval_count"),
            Sec(root, "prompt_eval_duration"), Int(root, "eval_count"), Sec(root, "eval_duration"));
    }

    public async Task UnloadAll()
    {
        foreach (var name in await LoadedModels())
        {
            using var _ = await http.PostAsJsonAsync("/api/generate", new { model = name, keep_alive = 0 });
        }
    }

    public async Task<long> LoadedSizeBytes(string model)
    {
        using var doc = JsonDocument.Parse(await http.GetStringAsync("/api/ps"));
        foreach (var m in Models(doc))
            if (m.GetProperty("name").GetString() == model && m.TryGetProperty("size", out var s)) return s.GetInt64();
        return 0;
    }

    async Task<List<string>> LoadedModels()
    {
        using var doc = JsonDocument.Parse(await http.GetStringAsync("/api/ps"));
        return Models(doc).Select(m => m.GetProperty("name").GetString()!).ToList();
    }

    static IEnumerable<JsonElement> Models(JsonDocument doc) =>
        doc.RootElement.TryGetProperty("models", out var arr) ? arr.EnumerateArray().ToList() : [];

    static double Sec(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.GetInt64() / 1e9 : 0;
    static int Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.GetInt32() : 0;
}

static class RamProbe
{
    // Sum of working sets of Ollama's processes (server + model runner). Rough but honest.
    public static long OllamaWorkingSet()
    {
        long total = 0;
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                var n = p.ProcessName;
                if (n.StartsWith("ollama", StringComparison.OrdinalIgnoreCase) ||
                    n.Contains("llama", StringComparison.OrdinalIgnoreCase))
                {
                    p.Refresh();
                    total += p.WorkingSet64;
                }
            }
            catch { /* process exited or access denied */ }
            finally { p.Dispose(); }
        }
        return total;
    }
}

static class SqlExtract
{
    static readonly Regex Think = new(@"<think>.*?</think>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
    static readonly Regex Fence = new(@"```(?:sql|tsql|t-sql)?\s*(.*?)```", RegexOptions.Singleline | RegexOptions.IgnoreCase);

    public static string FromModelText(string text)
    {
        text = Think.Replace(text, "");
        var m = Fence.Match(text);
        return (m.Success ? m.Groups[1].Value : text).Trim();
    }
}

sealed class SchemaCatalog
{
    public HashSet<string> Tables { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Columns { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static SchemaCatalog FromDdl(string ddl)
    {
        var parser = new TSql160Parser(initialQuotedIdentifiers: true);
        var fragment = parser.Parse(new StringReader(ddl), out var errors);
        if (errors.Count > 0) throw new InvalidOperationException("schema.sql does not parse: " + errors[0].Message);
        var cat = new SchemaCatalog();
        var v = new CreateTableVisitor(cat);
        fragment.Accept(v);
        return cat;
    }

    sealed class CreateTableVisitor(SchemaCatalog cat) : TSqlFragmentVisitor
    {
        public override void Visit(CreateTableStatement node)
        {
            cat.Tables.Add(node.SchemaObjectName.BaseIdentifier.Value);
            foreach (var col in node.Definition.ColumnDefinitions) cat.Columns.Add(col.ColumnIdentifier.Value);
        }
    }
}

static class SqlCheck
{
    public static CheckResult Run(string sql, SchemaCatalog catalog)
    {
        var parser = new TSql160Parser(initialQuotedIdentifiers: true);
        var fragment = parser.Parse(new StringReader(sql), out var errors);
        if (errors.Count > 0 || fragment is not TSqlScript script)
            return new CheckResult(false, false, errors.Select(e => $"line {e.Line}: {e.Message}").ToList(), [], []);

        var statements = script.Batches.SelectMany(b => b.Statements).ToList();
        bool singleSelect = statements.Count == 1 && statements[0] is SelectStatement s && s.Into == null;

        var v = new IdentifierVisitor();
        fragment.Accept(v);

        var unknownTables = v.Tables
            .Where(t => !catalog.Tables.Contains(t) && !v.CteNames.Contains(t))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        // Soft check: a column name that is not in the schema and not an alias defined in the query.
        // Informational only; it can flag false positives.
        var suspectColumns = v.ColumnNames
            .Where(c => !catalog.Columns.Contains(c) && !v.Aliases.Contains(c))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        return new CheckResult(true, singleSelect, [], unknownTables, suspectColumns);
    }

    sealed class IdentifierVisitor : TSqlFragmentVisitor
    {
        public List<string> Tables { get; } = [];
        public HashSet<string> CteNames { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> ColumnNames { get; } = [];
        public HashSet<string> Aliases { get; } = new(StringComparer.OrdinalIgnoreCase);

        public override void Visit(NamedTableReference node) => Tables.Add(node.SchemaObject.BaseIdentifier.Value);

        public override void Visit(CommonTableExpression node)
        {
            CteNames.Add(node.ExpressionName.Value);
            foreach (var c in node.Columns) Aliases.Add(c.Value);
        }

        public override void Visit(SelectScalarExpression node)
        {
            if (node.ColumnName?.Value is { } alias) Aliases.Add(alias);
        }

        public override void Visit(ColumnReferenceExpression node)
        {
            var ids = node.MultiPartIdentifier?.Identifiers;
            if (node.ColumnType == ColumnType.Regular && ids is { Count: > 0 }) ColumnNames.Add(ids[ids.Count - 1].Value);
        }
    }
}

static class Report
{
    public static string ToMarkdown(List<ModelResult> results, List<Question> questions, Options opts)
    {
        var sb = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;
        sb.AppendLine($"# P0 feasibility results, {DateTime.Now.ToString("yyyy-MM-dd HH:mm", inv)}");
        sb.AppendLine();
        var totalRam = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        sb.AppendLine($"Machine: {Environment.ProcessorCount} logical cores, {Gb(totalRam)} GB RAM visible, {System.Runtime.InteropServices.RuntimeInformation.OSDescription}.");
        sb.AppendLine($"Settings: num_ctx {opts.NumCtx}, temperature 0, runs {opts.Runs}, {questions.Count} questions, prompt v{opts.PromptVersion}, " +
            (opts.SchemaFirst ? "schema first (prompt cache can help after the first call)." : "question first (prompt cache defeated, worst case).") );
        sb.AppendLine();
        sb.AppendLine("## Summary");
        sb.AppendLine();
        sb.AppendLine("| Model | Cold load s | RAM (Ollama-reported) GB | RAM delta (working set) GB | Median prompt tok | Median prompt s | Median gen tok/s | Median total s | Worst total s | Parses | Single SELECT | No unknown tables | Correct (score by hand) |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var r in results)
        {
            if (r.Error is not null) { sb.AppendLine($"| {r.Model} | failed: {r.Error.Replace("|", "/")} |||||||||||| |"); continue; }
            var a = r.Answers;
            // Exclude the first call from latency stats: it includes the cold load, reported separately.
            var warm = a.Count > 1 ? a.Skip(1).ToList() : a;
            double genTps = Median(warm.Where(x => x.EvalSec > 0).Select(x => x.EvalTokens / x.EvalSec));
            sb.AppendLine(string.Join(" | ",
                $"| {r.Model}", F(r.ColdLoadSec), Gb(r.OllamaReportedBytes), Gb(r.PeakRamDeltaBytes),
                F(Median(warm.Select(x => (double)x.PromptTokens)), 0), F(Median(warm.Select(x => x.PromptSec))),
                F(genTps), F(Median(warm.Select(x => x.WallSec))), F(warm.Max(x => x.WallSec)),
                $"{a.Count(x => x.Check.Parses)}/{a.Count}", $"{a.Count(x => x.Check.SingleSelect)}/{a.Count}",
                $"{a.Count(x => x.Check.Parses && x.Check.UnknownTables.Count == 0)}/{a.Count}", $"  /{a.Count} |"));
        }
        sb.AppendLine();
        sb.AppendLine("Exit bar (from the plan): typical answer under 20 s and at least 7 of 10 correct. Adjust if your patience threshold differs.");

        foreach (var r in results.Where(x => x.Error is null))
        {
            sb.AppendLine();
            sb.AppendLine($"## {r.Model}");
            foreach (var a in r.Answers)
            {
                var q = questions.First(x => x.Id == a.QuestionId);
                sb.AppendLine();
                sb.AppendLine($"### Q{q.Id} ({q.Skill}){(opts.Runs > 1 ? $", run {a.Run}" : "")}: {q.Text}");
                sb.AppendLine();
                sb.AppendLine($"{F(a.WallSec)} s total, {a.PromptTokens} prompt tokens, {a.EvalTokens} generated. " +
                              $"Parses: {(a.Check.Parses ? "yes" : "NO")}. Single SELECT: {(a.Check.SingleSelect ? "yes" : "NO")}." +
                              (a.Check.UnknownTables.Count > 0 ? $" Unknown tables: {string.Join(", ", a.Check.UnknownTables)}." : "") +
                              (a.Check.SuspectColumns.Count > 0 ? $" Suspect columns: {string.Join(", ", a.Check.SuspectColumns)}." : "") +
                              (a.Check.ParseErrors.Count > 0 ? $" Errors: {string.Join("; ", a.Check.ParseErrors)}." : ""));
                sb.AppendLine();
                sb.AppendLine("```sql");
                sb.AppendLine(a.Sql);
                sb.AppendLine("```");
                sb.AppendLine();
                sb.AppendLine("Correct: [ ] yes  [ ] no  Notes:");
            }
        }

        sb.AppendLine();
        sb.AppendLine("## Reference answers");
        foreach (var q in questions)
        {
            sb.AppendLine();
            sb.AppendLine($"**Q{q.Id}.** {q.Text}");
            sb.AppendLine();
            sb.AppendLine("```sql");
            sb.AppendLine(q.Reference);
            sb.AppendLine("```");
        }
        return sb.ToString();

        string F(double v, int digits = 1) => v.ToString("F" + digits, inv);
    }

    static string Gb(long bytes) => (bytes / 1024d / 1024d / 1024d).ToString("F2", CultureInfo.InvariantCulture);

    static double Median(IEnumerable<double> values)
    {
        var v = values.OrderBy(x => x).ToArray();
        if (v.Length == 0) return 0;
        return v.Length % 2 == 1 ? v[v.Length / 2] : (v[v.Length / 2 - 1] + v[v.Length / 2]) / 2;
    }
}
