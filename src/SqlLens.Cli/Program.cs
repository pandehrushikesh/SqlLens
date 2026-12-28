// SqlLens CLI (thin host). Turns a plain-English question into a validated T-SQL SELECT.
// It only prints the SQL. Nothing is executed against a database yet.
//
//   dotnet run --project src/SqlLens.Cli -- "How many completed CT studies were done in 2026?"
//   dotnet run --project src/SqlLens.Cli -- --model qwen2.5-coder:7b "..."

using OllamaSharp;
using SqlLens.Core.Pipeline;
using SqlLens.Core.Schema;
using SqlLens.Core.Validation;

string model = "qwen2.5-coder:3b";
string ollamaUrl = "http://localhost:11434";
string schemaPath = Path.Combine("schema", "dev-schema.sql");
var questionParts = new List<string>();

for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--model" when i + 1 < args.Length: model = args[++i]; break;
        case "--ollama" when i + 1 < args.Length: ollamaUrl = args[++i]; break;
        case "--schema" when i + 1 < args.Length: schemaPath = args[++i]; break;
        default: questionParts.Add(args[i]); break;
    }
}

var question = string.Join(' ', questionParts).Trim();
if (question.Length == 0)
{
    Console.Error.WriteLine("Usage: sqllens [--model name] [--ollama url] [--schema path] \"your question\"");
    return 2;
}
if (!File.Exists(schemaPath))
{
    Console.Error.WriteLine($"Schema file not found: {Path.GetFullPath(schemaPath)}. Run from the repo root or pass --schema.");
    return 2;
}

using var chatClient = new OllamaApiClient(new Uri(ollamaUrl), model);
var pipeline = new SqlLensPipeline(chatClient, new FileSchemaProvider(schemaPath), new ScriptDomSqlValidator());

var started = DateTime.UtcNow;
var result = await pipeline.AskAsync(question);
var seconds = (DateTime.UtcNow - started).TotalSeconds;

if (result.Succeeded)
{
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
