// SqlLens CLI (thin host). Turns a plain-English question into a validated T-SQL SELECT.
// By default it only prints the SQL. With --execute it shows the SQL, asks, and runs it under the
// read-only login (SQLLENS_EXEC_CONNECTION or --exec-connection). Results go to this console only,
// never back to the model.
//
//   dotnet run --project src/SqlLens.Cli -- --execute "How many CT studies were done in 2026?"
//   dotnet run --project src/SqlLens.Cli -- "How many completed CT studies were done in 2026?"
//   dotnet run --project src/SqlLens.Cli -- --show-context "..."        print the schema slice sent to the model
//   dotnet run --project src/SqlLens.Cli -- --export-catalog catalog.json
//
// Options: --model qwen2.5-coder:3b  --ollama http://localhost:11434  --exposure L1|L0
//          --connection "<SQL Server connection string>"  --schema-file path (use a DDL file instead of the DB)
//          --execute  --yes (skip the prompt; the SQL is still shown)  --max-rows 200  --timeout 30
//          --exec-connection "<read-only login connection string>"  --audit path (default %LOCALAPPDATA%\SqlLens\audit.jsonl)

using System.Diagnostics;
using OllamaSharp;
using SqlLens.Core.Audit;
using SqlLens.Core.Catalog;
using SqlLens.Core.Pipeline;
using SqlLens.Core.Schema;
using SqlLens.Core.Validation;
using SqlLens.SqlServer;

string model = "qwen2.5-coder:3b";
string ollamaUrl = "http://localhost:11434";
string connection = "Server=localhost;Database=SqlLens_Dev;Integrated Security=True;TrustServerCertificate=True;Encrypt=False";
string? schemaFile = null, exportPath = null;
var exposure = ExposureLevel.L1;
bool showContext = false, execute = false, yes = false;
int maxRows = 200, timeoutSeconds = 30;
string? execConnection = Environment.GetEnvironmentVariable("SQLLENS_EXEC_CONNECTION");
string auditPath = AuditLog.DefaultPath;
var questionParts = new List<string>();

for (int i = 0; i < args.Length; i++)
{
    string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"Missing value for {args[i]}");
    switch (args[i])
    {
        case "--model": model = Next(); break;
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
        default: questionParts.Add(args[i]); break;
    }
}

ISchemaProvider schemaProvider;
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
    schemaProvider = new CatalogSchemaProvider(catalog);
    validator = new CompositeSqlValidator(new ScriptDomSqlValidator(), new CatalogIdentifierValidator(catalog));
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
    Console.Error.WriteLine("Usage: sqllens [--model name] [--exposure L1|L0] [--show-context] [--connection cs | --schema-file path] \"your question\"");
    Console.Error.WriteLine("       sqllens --export-catalog catalog.json");
    return 2;
}

if (showContext)
{
    var context = await schemaProvider.GetSchemaContextAsync(question);
    Console.Error.WriteLine($"-- schema context ({context.Length} chars, roughly {context.Length / 4} tokens):");
    Console.Error.WriteLine(context);
    Console.Error.WriteLine("--");
}

using var chatClient = new OllamaApiClient(new HttpClient { BaseAddress = new Uri(ollamaUrl), Timeout = TimeSpan.FromMinutes(5) }, model);
var pipeline = new SqlLensPipeline(chatClient, schemaProvider, validator);

var timer = Stopwatch.StartNew();
var result = await pipeline.AskAsync(question);
var seconds = timer.Elapsed.TotalSeconds;

var audit = new AuditLog(auditPath);
var entry = AuditEntry.ForQuestion(model, question, result.Attempts.Count, result.Succeeded, result.Succeeded ? result.Sql : null);

if (!result.Succeeded)
{
    await audit.WriteAsync(entry);
    Console.Error.WriteLine($"No valid SELECT after {result.Attempts.Count} attempts ({seconds:F1} s):");
    foreach (var (attempt, n) in result.Attempts.Select((a, n) => (a, n + 1)))
    {
        Console.Error.WriteLine($"Attempt {n}: {string.Join("; ", attempt.Errors)}");
        Console.Error.WriteLine(attempt.Sql);
    }
    return 1;
}

foreach (var (attempt, n) in result.Attempts.SkipLast(1).Select((a, n) => (a, n + 1)))
    Console.Error.WriteLine($"-- attempt {n} rejected: {string.Join("; ", attempt.Errors)}");
Console.WriteLine(result.Sql);
Console.Error.WriteLine($"-- {model}, {result.Attempts.Count} attempt(s), {seconds:F1} s.{(execute ? "" : " Not executed.")}");

if (!execute)
{
    await audit.WriteAsync(entry);
    return 0;
}

if (!yes)
{
    Console.Error.Write($"Run this query read-only (max {maxRows} rows, {timeoutSeconds} s)? [y/N] ");
    if (!string.Equals(Console.ReadLine()?.Trim(), "y", StringComparison.OrdinalIgnoreCase))
    {
        await audit.WriteAsync(entry with { Declined = true });
        Console.Error.WriteLine("-- not run.");
        return 0;
    }
}

var executor = new SafeQueryExecutor(execConnection!, validator, maxRows, timeoutSeconds);
var run = await executor.ExecuteAsync(result.Sql!);
await audit.WriteAsync(entry with
{
    Executed = run.Succeeded,
    RowCount = run.Succeeded ? run.Rows.Count : null,
    Truncated = run.Truncated,
    ElapsedMs = (long)run.Elapsed.TotalMilliseconds,
    ErrorNumber = run.ErrorNumber,
});

if (!run.Succeeded)
{
    Console.Error.WriteLine($"-- query failed: {run.Error}");
    return 1;
}

ResultTable.Print(run);
Console.Error.WriteLine($"-- {run.Rows.Count} row(s){(run.Truncated ? $", stopped at the {maxRows}-row cap" : "")}, {run.Elapsed.TotalSeconds:F1} s. Rolled back.");
return 0;
