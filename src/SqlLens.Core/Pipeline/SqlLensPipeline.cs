using Microsoft.Extensions.AI;
using SqlLens.Core.Examples;
using SqlLens.Core.Generation;
using SqlLens.Core.Glossary;
using SqlLens.Core.Prompting;
using SqlLens.Core.Schema;
using SqlLens.Core.Validation;

namespace SqlLens.Core.Pipeline;

public sealed record PipelineOptions
{
    /// <summary>Retries after the first attempt. The plan allows at most 2.</summary>
    public int MaxRetries { get; init; } = 2;
    public int MaxOutputTokens { get; init; } = 512;
}

/// <summary>
/// The fixed pipeline: retrieve schema, generate, validate, retry with feedback (max 2).
/// Optional few-shot examples (verified question/SQL pairs) are added to the prompt.
/// Glossary rules for business terms in the question are added the same way.
/// It never executes SQL; execution has its own guardrails (SafeQueryExecutor).
/// </summary>
public sealed class SqlLensPipeline(
    IChatClient chatClient,
    ISchemaProvider schemaProvider,
    ISqlValidator validator,
    PipelineOptions? options = null,
    IExampleSource? examples = null,
    IGlossary? glossary = null)
{
    private readonly PipelineOptions _options = options ?? new PipelineOptions();

    public async Task<AskResult> AskAsync(string question, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);

        var schema = await schemaProvider.GetSchemaContextAsync(question, cancellationToken);
        var chatOptions = new ChatOptions { Temperature = 0, Seed = 42, MaxOutputTokens = _options.MaxOutputTokens };
        var attempts = new List<Attempt>();
        var shots = examples?.Select(question) ?? [];
        var terms = glossary?.Select(question) ?? [];

        for (int i = 0; i <= _options.MaxRetries; i++)
        {
            var messages = PromptBuilder.Build(schema, question, attempts, shots, terms);
            var response = await chatClient.GetResponseAsync(messages, chatOptions, cancellationToken);
            var sql = SqlExtractor.Extract(response.Text);
            var validation = validator.Validate(sql);

            bool repeated = attempts.Count > 0 && attempts[^1].Sql == sql;
            attempts.Add(new Attempt(sql, validation.Errors));
            if (validation.IsValid) return new AskResult(true, sql, attempts);
            if (repeated) break; // the model sent the same rejected SQL again; another retry won't help
        }

        return new AskResult(false, null, attempts);
    }
}
