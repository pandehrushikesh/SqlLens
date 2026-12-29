// SqlLens CLI (thin host). Turns a plain-English question into a validated T-SQL SELECT.
// It only prints the SQL. Nothing is executed against the database yet.
//
//   dotnet run --project src/SqlLens.Cli -- "How many completed CT studies were done in 2026?"
//   dotnet run --project src/SqlLens.Cli -- --show-context "..."        print the schema slice sent to the model
//   dotnet run --project src/SqlLens.Cli -- --export-catalog catalog.json
//
// Options: --model qwen2.5-coder:3b  --ollama http://localhost:11434  --exposure L1|L0
//          --connection "<SQL Server connection string>"  --schema-file path (use a DDL file instead of the DB)

using System.Diagnostics;
using OllamaSharp;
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
bool showContext = false;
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

using var chatClient = new OllamaApiClient(new Uri(ollamaUrl), model);
var pipeline = new SqlLensPipeline(chatClient, schemaProvider, validator);

var timer = Stopwatch.StartNew();
var result = await pipeline.AskAsync(question);
var seconds = timer.Elapsed.TotalSeconds;

if (result.Succeeded)
{
    foreach (var (attempt, n) in result.Attempts.SkipLast(1).Select((a, n) => (a, n + 1)))
        Console.Error.WriteLine($"-- attempt {n} rejected: {string.Join("; ", attempt.Errors)}");
    Console.WriteLine(result.Sql);
    Console.Error.WriteLine($"-- {model}, {result.Attempts.Count} attempt(s), {seconds:F1} s. Not executed.");
    return 0;
}

Console.Error.WriteLine($"No valid SELECT after {result.Attempts.Count} attempts ({seconds:F1} s):");
foreach (var (attempt, n) in result.Attempts.Select((a, n) => (a, n + 1)))
{
    Console.Error.WriteLine($"Attempt {n}: {string.Join("; ", attempt.Errors)}");
    Console.Error.WriteLine(attempt.Sql);
}
return 1;
