using Microsoft.Extensions.AI;
using SqlLens.Core.Glossary;

namespace SqlLens.Spike.V2;

/// <summary>The two prompt forms. Layout as in V1: fixed text first, then schema, rules, and the request last.</summary>
public static class ChangePrompt
{
    private const string Shared =
        "Use only the tables and columns in the schema, and qualify every table with its schema exactly as shown (for example lens.STDY_HDR). " +
        "Columns marked -> reference another table's primary key. Use the listed values and lookup rows to map words to codes. " +
        "Do not add conditions (dates, statuses) that the request does not ask for, and do not leave out any that it does. " +
        "New values must be constants. " +
        "When the request names a specific year or date, use it as a literal. " +
        "Date columns are datetime: use half-open ranges (>= start AND < next start). " +
        "Return only the SQL inside a ```sql code block, with no explanation.";

    private const string Dml =
        "You are a T-SQL assistant for Microsoft SQL Server. " +
        "Write exactly one UPDATE or DELETE statement that makes the requested change to one table. It must have a WHERE clause. " +
        "When the condition needs other tables, use UPDATE x SET ... FROM lens.T x JOIN ... WHERE ..., or DELETE x FROM lens.T x JOIN ... WHERE .... ";

    private const string Select =
        "You are a T-SQL assistant for Microsoft SQL Server. " +
        "The user wants to update or delete rows in one table. Do not write UPDATE or DELETE. " +
        "Write exactly one SELECT statement, with a WHERE clause, that finds the rows to change. " +
        "Select only the primary key columns of the table to change. " +
        "For an update, also select each new value as a constant named NEW_ plus the column name, " +
        "for example: SELECT x.ROOM_ID, 'CT' AS NEW_MOD_CD FROM lens.ROOM_MSTR x WHERE .... For a delete, select only the key columns. ";

    public static List<ChatMessage> Build(DraftForm form, string schema, string request, IReadOnlyList<GlossaryEntry> terms,
        IReadOnlyList<(string Sql, string Error)> rejected)
    {
        var rules = terms.Count == 0 ? "" : "\n\nBusiness terms in this request:\n" + string.Join("\n", terms.Select(t =>
            $"- {t.Term}: {(t.Filter is not null ? "" : "use ")}{t.Filter ?? t.Column} ({string.Join(", ", t.Tables)}{(t.Note is { } n ? $"; {n}" : "")})"));
        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, (form == DraftForm.Dml ? Dml : Select) + Shared),
            new(ChatRole.User, $"Schema:\n```\n{schema}\n```{rules}\n\nRequest: {request}")
        };
        foreach (var (sql, error) in rejected)
        {
            messages.Add(new ChatMessage(ChatRole.Assistant, $"```sql\n{sql}\n```"));
            messages.Add(new ChatMessage(ChatRole.User, $"That statement was rejected:\n- {error}\nWrite a corrected statement. Return only the SQL in a ```sql code block."));
        }
        return messages;
    }
}
