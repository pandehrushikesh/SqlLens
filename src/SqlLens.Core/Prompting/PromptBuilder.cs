using Microsoft.Extensions.AI;
using SqlLens.Core.Examples;
using SqlLens.Core.Glossary;

namespace SqlLens.Core.Prompting;

/// <summary>
/// Builds the chat messages for one generation attempt.
/// Layout follows the P0 finding: fixed content first (system prompt, then schema),
/// the question last, so Ollama can reuse its cached prompt prefix across questions.
/// </summary>
public static class PromptBuilder
{
    // Prompt v2 from the P0 spike.
    public const string SystemPrompt =
        "You are a T-SQL assistant for Microsoft SQL Server. " +
        "Write exactly one read-only SELECT statement that answers the question. " +
        "Use only the tables and columns in the schema, and qualify every table with its schema exactly as shown (for example lens.STDY_HDR). " +
        "Columns marked -> reference another table's primary key. Use the listed values and lookup rows to map words to codes. " +
        "Select only the columns needed to answer; prefer names over ids when a name column exists. " +
        "Do not add filters (dates, statuses) that the question does not ask for. " +
        "Use SELECT TOP (n), never LIMIT; to skip rows use ORDER BY ... OFFSET k ROWS FETCH NEXT n ROWS ONLY, never together with TOP. " +
        "When the question names a specific year or date, use it as a literal; use GETDATE() only for relative periods. " +
        "'Last N days' means >= DATEADD(day, -N, GETDATE()). 'Last month' means the previous calendar month: " +
        ">= DATEADD(month, DATEDIFF(month, 0, GETDATE()) - 1, 0) AND < DATEADD(month, DATEDIFF(month, 0, GETDATE()), 0). " +
        "Date columns are datetime: use half-open ranges (>= start AND < next start) and CAST(col AS date) when grouping by day. " +
        "Return only the SQL inside a ```sql code block, with no explanation.";

    public static List<ChatMessage> Build(string schemaContext, string question, IReadOnlyList<Attempt> previousAttempts,
        IReadOnlyList<Example>? examples = null, IReadOnlyList<GlossaryEntry>? terms = null)
    {
        // Examples go after the schema, just before the question: they depend on the question, so putting
        // them earlier would break the cached prefix (system prompt) that every question shares.
        var shots = examples is { Count: > 0 }
            ? "\n\nVerified queries for similar questions (follow their patterns and business rules when they fit):\n" +
              string.Join("\n", examples.Select(e => $"Question: {e.Question}\n```sql\n{e.Sql}\n```"))
            : "";
        // Glossary rules go right before the question: 3B ignored the same rule as a column comment in the schema.
        var rules = terms is { Count: > 0 }
            ? "\n\nBusiness terms in this question:\n" + string.Join("\n", terms.Select(t =>
                $"- {t.Term}: {(t.Filter is not null ? "" : "use ")}{t.Filter ?? t.Column} ({string.Join(", ", t.Tables)}{(t.Note is { } n ? $"; {n}" : "")})"))
            : "";
        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, SystemPrompt),
            new(ChatRole.User, $"Schema:\n```\n{schemaContext}\n```{shots}{rules}\n\nQuestion: {question}")
        };

        // Retries: show the model its previous answer and what was wrong with it.
        foreach (var attempt in previousAttempts)
        {
            messages.Add(new ChatMessage(ChatRole.Assistant, $"```sql\n{attempt.Sql}\n```"));
            messages.Add(new ChatMessage(ChatRole.User,
                "That query was rejected:\n- " + string.Join("\n- ", attempt.Errors) +
                "\nWrite a corrected query. Return only the SQL in a ```sql code block."));
        }

        return messages;
    }
}
