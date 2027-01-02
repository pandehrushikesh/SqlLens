// SqlLens CLI (thin host). Turns a plain-English question into a validated T-SQL SELECT.
// By default it only prints the SQL. With --execute it shows the SQL, asks, and runs it under the
// read-only login (SQLLENS_EXEC_CONNECTION or --exec-connection). Results go to this console only,
// never back to the model.
//
// Models (P4 decision): qwen2.5-coder:3b first; qwen2.5-coder:7b when 3B gives no valid SQL or its SQL
// fails in the database. 7B is unloaded before its SQL runs, to leave SQL Server its memory.
// Few-shot (P5): verified examples from examples/seed-examples.json and your own local file are added
// to the fallback model's prompt only (--examples-for fallback|all|none). In the P5 evaluation, examples
// helped 7B (92% -> 95%) but made 3B copy their filters into valid-but-wrong SQL, which also stopped the
// fallback from firing (3B->7B: 90% without, 83% with examples for both, 93% estimated for 7B only).
// After a run, answering "y" to "Was this answer right?" saves it as a new example.
//
//   dotnet run --project src/SqlLens.Cli -- --execute "How many CT studies were completed in 2026?"
//   dotnet run --project src/SqlLens.Cli -- --show-context "..."        print the schema slice and examples sent
//   dotnet run --project src/SqlLens.Cli -- --export-catalog catalog.json
//
// Options: --model qwen2.5-coder:3b  --fallback-model qwen2.5-coder:7b  --no-fallback  --ollama http://localhost:11434
//          --exposure L1|L0  --connection "<owner connection, reads the catalog>"  --schema-file path
//          --execute  --yes (skip prompts; the SQL is still shown)  --max-rows 200  --timeout 30
//          --exec-connection "<read-only login>"  --audit path  --examples path (seed)  --user-examples path
//          --examples-for fallback|all|none (default fallback)  --no-examples (same as none)
//          --glossary path (seed)  --user-glossary path  --no-glossary
// Business terms (glossary/business-rules.json plus your own %LOCALAPPDATA%\SqlLens\glossary.json) are added to
// the prompt of both models, only when the question uses the term.

using System.Diagnostics;
using OllamaSharp;
using SqlLens.Core;
using SqlLens.Core.Audit;
using SqlLens.Core.Catalog;
using SqlLens.Core.Examples;
using SqlLens.Core.Glossary;
using SqlLens.Core.Pipeline;
using SqlLens.Core.Schema;
using SqlLens.Core.Validation;
using SqlLens.SqlServer;

string model = "qwen2.5-coder:3b";
string? fallbackModel = "qwen2.5-coder:7b";
string ollamaUrl = "http://localhost:11434";
string connection = "Server=localhost;Database=SqlLens_Dev;Integrated Security=True;TrustServerCertificate=True;Encrypt=False";
string? schemaFile = null, exportPath = null;
var exposure = ExposureLevel.L1;
bool showContext = false, execute = false, yes = false;
string examplesFor = "fallback";
int maxRows = 200, timeoutSeconds = 30;
string? execConnection = Environment.GetEnvironmentVariable("SQLLENS_EXEC_CONNECTION");
string auditPath = AuditLog.DefaultPath;
string seedExamples = Path.Combine(AppContext.BaseDirectory, "seed-examples.json");
string userExamples = ExampleStore.DefaultUserPath;
string seedGlossary = Path.Combine(AppContext.BaseDirectory, "business-rules.json");
string userGlossary = BusinessGlossary.DefaultUserPath;
bool useGlossary = true;
var questionParts = new List<string>();

for (int i = 0; i < args.Length; i++)
{
    string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"Missing value for {args[i]}");
    switch (args[i])
    {
        case "--model": model = Next(); break;
        case "--fallback-model": fallbackModel = Next(); break;
        case "--no-fallback": fallbackModel = null; break;
        case "--ollama": ollamaUrl = Next(); break;
        case "--connection": connection = Next(); break;
        case "--schema-file": schemaFile = Next(); break;
        case "--exposure": exposure = Enum.Parse<ExposureLevel>(Next(), ignoreCase: true); break;
        case "--show-context": showContext = true; break;
        case "--export-catalog": exportPath = Next(); break;
        case "--execute": execute = true; break;
        case "--yes": yes = true; break;
        case "--max-rows": maxRows = int.Parse(Next()); break;
        case "--timeout": timeoutSeconds = int.Parse(Next()); break;
        case "--exec-connection": execConnection = Next(); break;
        case "--audit": auditPath = Next(); break;
        case "--examples": seedExamples = Next(); break;
        case "--user-examples": userExamples = Next(); break;
        case "--no-examples": examplesFor = "none"; break;
        case "--examples-for": examplesFor = Next().ToLowerInvariant(); break;
        case "--glossary": seedGlossary = Next(); break;
        case "--user-glossary": userGlossary = Next(); break;
        case "--no-glossary": useGlossary = false; break;
        default: questionParts.Add(args[i]); break;
    }
}
if (fallbackModel == model) fallbackModel = null;

ISchemaProvider schemaProvider;
BusinessGlossary? glossary = null;
ISqlValidator validator = new ScriptDomSqlValidator();
if (schemaFile is not null)
{
    schemaProvider = new FileSchemaProvider(schemaFile);
}
else
{
    var sw = Stopwatch.StartNew();
    var catalog = await new CatalogLoader(connection).LoadAsync(exposure);
    Console.Error.WriteLine($"-- catalog: {catalog.Tables.Count} tables from schema '{catalog.SchemaName}', exposure {catalog.Exposure}, {sw.Elapsed.TotalSeconds:F1} s");
    if (exportPath is not null)
    {
        await File.WriteAllTextAsync(exportPath, catalog.ToJson());
        Console.Error.WriteLine($"-- wrote {Path.GetFullPath(exportPath)}");
        return 0;
    }
    validator = new CompositeSqlValidator(new ScriptDomSqlValidator(), new CatalogIdentifierValidator(catalog));
    if (useGlossary)
    {
        glossary = await BusinessGlossary.LoadAsync(seedGlossary, userGlossary, validator, catalog.SchemaName);
        foreach (var (e, why) in glossary.Rejected)
            Console.Error.WriteLine($"-- glossary rule skipped (not valid): {e.Term} ({why})");
    }
    schemaProvider = new CatalogSchemaProvider(catalog, glossary: glossary);
}

if (execute && (schemaFile is not null || string.IsNullOrEmpty(execConnection)))
{
    Console.Error.WriteLine("--execute needs the database catalog (no --schema-file) and the read-only login's connection string " +
                            "in SQLLENS_EXEC_CONNECTION or --exec-connection.");
    return 2;
}

var question = string.Join(' ', questionParts).Trim();
if (question.Length == 0)
{
    Console.Error.WriteLine("Usage: sqllens [--execute] [--model name] [--fallback-model name | --no-fallback] [--show-context] \"your question\"");
    Console.Error.WriteLine("       sqllens --export-catalog catalog.json");
    return 2;
}

ExampleStore? examples = null;
if (examplesFor is not ("fallback" or "all" or "none"))
{
    Console.Error.WriteLine("--examples-for must be fallback, all or none.");
    return 2;
}
if (examplesFor != "none" && schemaFile is null)
{
    examples = await ExampleStore.LoadAsync(seedExamples, userExamples, validator);
    foreach (var (e, why) in examples.Rejected)
        Console.Error.WriteLine($"-- example skipped (no longer valid): {e.Question} ({why})");
}

if (showContext)
{
    var context = await schemaProvider.GetSchemaContextAsync(question);
    Console.Error.WriteLine($"-- schema context ({context.Length} chars, roughly {context.Length / 4} tokens):");
    Console.Error.WriteLine(context);
    foreach (var t in glossary?.Select(question) ?? [])
        Console.Error.WriteLine($"-- business term: {t.Term} = {t.Filter ?? t.Column}");
    foreach (var e in examples?.Select(question) ?? [])
        Console.Error.WriteLine($"-- example ({e.Source}, for {(examplesFor == "all" ? "all models" : "the fallback model")}): {e.Question}");
    Console.Error.WriteLine("--");
}

async Task<AskResult> AskWith(string m)
{
    using var client = new OllamaApiClient(new HttpClient { BaseAddress = new Uri(ollamaUrl), Timeout = TimeSpan.FromMinutes(5) }, m);
    bool shots = examplesFor == "all" || (examplesFor == "fallback" && m == fallbackModel);
    var pipeline = new SqlLensPipeline(client, schemaProvider, validator, examples: shots ? examples : null, glossary: glossary);
    var sw = Stopwatch.StartNew();
    var r = await pipeline.AskAsync(question);
    foreach (var (attempt, n) in (r.Succeeded ? r.Attempts.SkipLast(1) : r.Attempts).Select((a, n) => (a, n + 1)))
        Console.Error.WriteLine($"-- {m} attempt {n} rejected: {string.Join("; ", attempt.Errors)}");
    Console.Error.WriteLine($"-- {m}: {(r.Succeeded ? "valid SQL" : "no valid SQL")} after {r.Attempts.Count} attempt(s), {sw.Elapsed.TotalSeconds:F1} s");
    return r;
}

var audit = new AuditLog(auditPath);
string usedModel = model;
var result = await AskWith(model);
if (!result.Succeeded && fallbackModel is not null)
{
    Console.Error.WriteLine($"-- trying {fallbackModel}...");
    usedModel = fallbackModel;
    result = await AskWith(fallbackModel);
}
var entry = AuditEntry.ForQuestion(usedModel, question, result.Attempts.Count, result.Succeeded, result.Succeeded ? result.Sql : null)
    with { UsedFallback = usedModel != model };

if (!result.Succeeded)
{
    await audit.WriteAsync(entry);
    Console.Error.WriteLine("No valid SELECT. Last attempt:");
    Console.Error.WriteLine(result.Attempts[^1].Sql);
    return 1;
}

Console.WriteLine(result.Sql);
if (!execute)
{
    Console.Error.WriteLine("-- not executed (add --execute to run it).");
    await audit.WriteAsync(entry);
    return 0;
}

bool Confirm(string prompt)
{
    if (yes) return true;
    Console.Error.Write(prompt);
    return string.Equals(Console.ReadLine()?.Trim(), "y", StringComparison.OrdinalIgnoreCase);
}

var executor = new SafeQueryExecutor(execConnection!, validator, maxRows, timeoutSeconds);
while (true)
{
    if (!Confirm($"Run this query read-only (max {maxRows} rows, {timeoutSeconds} s)? [y/N] "))
    {
        await audit.WriteAsync(entry with { Declined = true });
        Console.Error.WriteLine("-- not run.");
        return 0;
    }
    if (fallbackModel is not null && usedModel == fallbackModel) await ModelControl.UnloadAsync(ollamaUrl, fallbackModel);

    var run = await executor.ExecuteAsync(result.Sql!);
    entry = entry with
    {
        Executed = run.Succeeded,
        RowCount = run.Succeeded ? run.Rows.Count : null,
        Truncated = run.Truncated,
        ElapsedMs = (long)run.Elapsed.TotalMilliseconds,
        ErrorNumber = run.ErrorNumber,
    };

    if (run.Succeeded)
    {
        ResultTable.Print(run);
        Console.Error.WriteLine($"-- {run.Rows.Count} row(s){(run.Truncated ? $", stopped at the {maxRows}-row cap" : "")}, {run.Elapsed.TotalSeconds:F1} s. Rolled back.");
        // Learning loop: only a person who has seen the rows can say the SQL is right.
        if (!yes && examples is not null && Confirm("Was this answer right? Save it as an example for similar questions [y/N] "))
        {
            bool added = await examples.AddAsync(question, result.Sql!);
            Console.Error.WriteLine(added ? $"-- saved to {userExamples}" : "-- this question is already saved.");
            entry = entry with { SavedExample = added };
        }
        await audit.WriteAsync(entry);
        return 0;
    }

    Console.Error.WriteLine($"-- query failed: {run.Error}");
    // A database error from the first model: ask the larger one. It gets only the question again,
    // never the error text (that can quote data values).
    if (usedModel != model || fallbackModel is null || run.ErrorNumber is null)
    {
        await audit.WriteAsync(entry);
        return 1;
    }
    await audit.WriteAsync(entry);
    Console.Error.WriteLine($"-- trying {fallbackModel}...");
    usedModel = fallbackModel;
    result = await AskWith(fallbackModel);
    entry = AuditEntry.ForQuestion(usedModel, question, result.Attempts.Count, result.Succeeded, result.Succeeded ? result.Sql : null)
        with { UsedFallback = true };
    if (!result.Succeeded)
    {
        await audit.WriteAsync(entry);
        Console.Error.WriteLine("No valid SELECT from the fallback model either.");
        return 1;
    }
    Console.WriteLine(result.Sql);
}
