using System.Globalization;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using SqlLens.Core.Catalog;

namespace SqlLens.Spike.V2;

/// <summary>How the model is asked to write a change.</summary>
public enum DraftForm
{
    /// <summary>One UPDATE or DELETE statement.</summary>
    Dml,
    /// <summary>One SELECT of the key columns, plus the new value as a column named NEW_&lt;column&gt; for an update.</summary>
    Select
}

/// <summary>One new value: a constant. Null means SQL NULL.</summary>
public sealed record NewValue(string Column, string? Value, string SqlLiteral);

/// <summary>
/// What a draft means: the action, the target table, the new values and a SELECT that finds the rows.
/// The model's own statement is never executed, only <see cref="KeySql"/>, and that under the read-only login.
/// </summary>
public sealed record ChangeDraft(string Action, string Table, IReadOnlyList<NewValue> Values, string KeySql, string EffectiveKeySql)
{
    public string ValuesText => string.Join(", ", Values.OrderBy(v => v.Column, StringComparer.Ordinal).Select(v => $"{v.Column}={v.Value ?? "NULL"}"));
}

public sealed record DraftResult(ChangeDraft? Draft, string? Error);

/// <summary>Reads a draft into its parts and refuses anything outside the narrow shape V2 allows.</summary>
public static class DraftReader
{
    private const string NewPrefix = "NEW_";

    public static DraftResult Read(string sql, DraftForm form, SchemaCatalog catalog)
    {
        if (string.IsNullOrWhiteSpace(sql)) return Fail("The reply contained no SQL.");
        var fragment = new TSql160Parser(initialQuotedIdentifiers: true).Parse(new StringReader(sql), out var errors);
        if (errors.Count > 0) return Fail(string.Join("; ", errors.Select(e => $"Syntax error at line {e.Line}: {e.Message}")));
        var statements = ((TSqlScript)fragment).Batches.SelectMany(b => b.Statements).ToList();
        if (statements.Count != 1) return Fail($"Expected exactly one statement but found {statements.Count}.");

        return (form, statements[0]) switch
        {
            (DraftForm.Dml, UpdateStatement u) => ReadUpdate(sql, u, catalog),
            (DraftForm.Dml, DeleteStatement d) => ReadDelete(sql, d, catalog),
            (DraftForm.Dml, var s) => Fail($"Write one UPDATE or DELETE statement, not {s.GetType().Name.Replace("Statement", "")}."),
            (_, SelectStatement s) => ReadSelect(sql, s, catalog),
            var (_, s) => Fail($"Write one SELECT statement, not {s.GetType().Name.Replace("Statement", "")}.")
        };
    }

    private static readonly char[] WordBreaks = [' ', ',', '.', ';', ':', '(', ')', '\n', '\t'];
    private static readonly string[] DeleteWords = ["delete", "remove", "erase", "purge"];

    /// <summary>
    /// A draft may delete only when the request says so. In the first try-out a model left out the NEW_ column,
    /// which would have turned "set back to preliminary" into deleting those reports.
    /// </summary>
    public static string? ActionProblem(string request, ChangeDraft draft, DraftForm form)
    {
        bool asksDelete = request.Split(WordBreaks).Any(w => DeleteWords.Contains(w, StringComparer.OrdinalIgnoreCase));
        if (asksDelete == (draft.Action == "DELETE")) return null;
        return (asksDelete, form) switch
        {
            (false, DraftForm.Select) => $"The request is an update. Also select the new value as a constant named {NewPrefix}<column>.",
            (false, _) => "The request is an update, not a delete. Write an UPDATE statement.",
            (true, DraftForm.Select) => $"The request is a delete. Select only the key columns, without {NewPrefix} columns.",
            (true, _) => "The request is a delete, not an update. Write a DELETE statement."
        };
    }

    private static DraftResult ReadUpdate(string sql, UpdateStatement statement, SchemaCatalog catalog)
    {
        var spec = statement.UpdateSpecification;
        if (Unsupported(statement, spec) is { } problem) return Fail(problem);
        if (Target(spec, catalog, out var table, out var qualifier) is { } targetProblem) return Fail(targetProblem);

        var values = new List<NewValue>();
        foreach (var clause in spec.SetClauses)
        {
            if (clause is not AssignmentSetClause { Variable: null, Column: not null, AssignmentKind: AssignmentKind.Equals } set)
                return Fail("Use only SET column = constant.");
            var name = set.Column.MultiPartIdentifier.Identifiers[^1].Value;
            if (AddValue(values, table!, name, set.NewValue) is { } valueProblem) return Fail(valueProblem);
        }
        return Build(sql, "UPDATE", table!, qualifier!, values, spec.FromClause, spec.WhereClause!, catalog);
    }

    private static DraftResult ReadDelete(string sql, DeleteStatement statement, SchemaCatalog catalog)
    {
        var spec = statement.DeleteSpecification;
        if (Unsupported(statement, spec) is { } problem) return Fail(problem);
        if (Target(spec, catalog, out var table, out var qualifier) is { } targetProblem) return Fail(targetProblem);
        return Build(sql, "DELETE", table!, qualifier!, [], spec.FromClause, spec.WhereClause!, catalog);
    }

    private static string? Unsupported(StatementWithCtesAndXmlNamespaces statement, UpdateDeleteSpecificationBase spec)
    {
        if (statement.WithCtesAndXmlNamespaces is not null) return "Do not use WITH (common table expressions).";
        if (spec.TopRowFilter is not null) return "Do not use TOP.";
        if (spec.OutputClause is not null || spec.OutputIntoClause is not null) return "Do not use OUTPUT.";
        if (spec.WhereClause?.SearchCondition is null) return "A WHERE clause is required.";
        return null;
    }

    /// <summary>Finds the catalog table being changed and the name its columns go by in the statement.</summary>
    private static string? Target(UpdateDeleteSpecificationBase spec, SchemaCatalog catalog, out TableInfo? table, out string? qualifier)
    {
        (table, qualifier) = (null, null);
        if (spec.Target is not NamedTableReference target) return "Change a table directly.";
        var name = target.SchemaObject.BaseIdentifier.Value;
        // The query is built against the catalog's schema, so a target elsewhere must not be mapped onto it by name.
        if (target.SchemaObject.ServerIdentifier is not null || target.SchemaObject.DatabaseIdentifier is not null ||
            (target.SchemaObject.SchemaIdentifier is { } schema && !Same(schema.Value, catalog.SchemaName)))
            return $"Change only tables in the {catalog.SchemaName} schema, written as {catalog.SchemaName}.{name}.";
        var source = target;
        if (spec.FromClause is not null)
        {
            var tables = Tables(spec.FromClause);
            var matches = tables.Where(t => Same(t.Alias?.Value, name)).ToList();
            if (matches.Count == 0) matches = tables.Where(t => Same(t.SchemaObject.BaseIdentifier.Value, name)).ToList();
            if (matches.Count != 1) return $"The changed table {name} must appear exactly once in FROM.";
            source = matches[0];
        }
        table = catalog.Find(source.SchemaObject.BaseIdentifier.Value);
        if (table is null) return $"Table {source.SchemaObject.BaseIdentifier.Value} does not exist.";
        qualifier = source.Alias?.Value ?? table.Name;
        return null;
    }

    private static DraftResult ReadSelect(string sql, SelectStatement statement, SchemaCatalog catalog)
    {
        if (statement.WithCtesAndXmlNamespaces is not null) return Fail("Do not use WITH (common table expressions).");
        if (statement.Into is not null || statement.QueryExpression is not QuerySpecification query) return Fail("Write one plain SELECT, without UNION or INTO.");
        if (query.TopRowFilter is not null || query.OffsetClause is not null || query.GroupByClause is not null || query.HavingClause is not null)
            return Fail("Do not use TOP, OFFSET, GROUP BY or HAVING.");
        if (query.FromClause is null || query.WhereClause?.SearchCondition is null) return Fail("FROM and WHERE are required.");

        var keys = new List<(string? Qualifier, string Column)>();
        var changes = new List<(string Column, ScalarExpression Value)>();
        foreach (var element in query.SelectElements)
        {
            if (element is not SelectScalarExpression item) return Fail("List the key columns by name, not *.");
            if (item.ColumnName?.Value is { } alias && alias.StartsWith(NewPrefix, StringComparison.OrdinalIgnoreCase))
                changes.Add((alias[NewPrefix.Length..], item.Expression));
            else if (item.Expression is ColumnReferenceExpression { MultiPartIdentifier: { } id })
                keys.Add((id.Count > 1 ? id.Identifiers[^2].Value : null, id.Identifiers[^1].Value));
            else return Fail($"Select only the primary key columns, and new values as constants named {NewPrefix}<column>.");
        }

        // The changed table is the one whose whole primary key, and nothing else, is selected.
        var candidates = new List<(TableInfo Table, string Qualifier)>();
        foreach (var t in Tables(query.FromClause))
        {
            if (catalog.Find(t.SchemaObject.BaseIdentifier.Value) is not { } info) return Fail($"Table {t.SchemaObject.BaseIdentifier.Value} does not exist.");
            var qualifier = t.Alias?.Value ?? info.Name;
            var pk = info.Columns.Where(c => c.IsPrimaryKey).Select(c => c.Name).ToList();
            if (pk.Count > 0 && pk.Count == keys.Count && pk.All(p => keys.Any(k => Same(k.Column, p) && (k.Qualifier is null || Same(k.Qualifier, qualifier)))))
                candidates.Add((info, qualifier));
        }
        if (candidates.Count != 1)
            return Fail("Select exactly the primary key columns (marked PK) of the one table to change, qualified with its alias.");

        var (table, name) = candidates[0];
        var values = new List<NewValue>();
        foreach (var (column, value) in changes)
            if (AddValue(values, table, column, value) is { } problem) return Fail(problem);
        return Build(sql, values.Count > 0 ? "UPDATE" : "DELETE", table, name, values, query.FromClause, query.WhereClause, catalog);
    }

    private static string? AddValue(List<NewValue> values, TableInfo table, string name, ScalarExpression expression)
    {
        var column = table.Columns.FirstOrDefault(c => Same(c.Name, name));
        if (column is null) return $"Column {name} does not exist in {table.Name}.";
        if (column.IsPrimaryKey) return $"Column {name} is a key and cannot be changed.";
        if (values.Any(v => Same(v.Column, name))) return $"Column {name} is set twice.";
        switch (expression)
        {
            case NullLiteral: values.Add(new NewValue(column.Name, null, "NULL")); return null;
            case StringLiteral s: values.Add(new NewValue(column.Name, s.Value.TrimEnd(), $"N'{s.Value.Replace("'", "''")}'")); return null;
            case IntegerLiteral or NumericLiteral: return Number(((Literal)expression).Value);
            case UnaryExpression { UnaryExpressionType: UnaryExpressionType.Negative, Expression: Literal n and (IntegerLiteral or NumericLiteral) }: return Number("-" + n.Value);
            default: return $"The new value for {name} must be a constant.";
        }

        string? Number(string text)
        {
            values.Add(new NewValue(column.Name, decimal.Parse(text, CultureInfo.InvariantCulture).ToString("0.############", CultureInfo.InvariantCulture), text));
            return null;
        }
    }

    private static DraftResult Build(string sql, string action, TableInfo table, string qualifier, List<NewValue> values,
        FromClause? from, WhereClause where, SchemaCatalog catalog)
    {
        string Text(TSqlFragment f) => sql.Substring(f.StartOffset, f.FragmentLength);
        string Col(string name) => $"{Q(qualifier)}.{Q(name)}";

        var keys = string.Join(", ", table.Columns.Where(c => c.IsPrimaryKey).Select(c => Col(c.Name)));
        if (keys.Length == 0) return Fail($"Table {table.Name} has no primary key.");
        var source = from is null ? $"FROM {catalog.SchemaName}.{Q(table.Name)}" : Text(from);
        var condition = Text(where.SearchCondition);
        var keySql = $"SELECT DISTINCT {keys} {source} WHERE ({condition}\n)";

        // Rows that already hold every new value would not change, so they do not count as a difference.
        var changes = string.Join(" OR ", values.Select(v => v.Value is null
            ? $"{Col(v.Column)} IS NOT NULL"
            : $"{Col(v.Column)} IS NULL OR {Col(v.Column)} <> {v.SqlLiteral}"));
        return new DraftResult(new ChangeDraft(action, table.Name, values, keySql, values.Count == 0 ? keySql : $"{keySql} AND ({changes})"), null);
    }

    private static List<NamedTableReference> Tables(FromClause from)
    {
        var found = new List<NamedTableReference>();
        void Walk(TableReference t)
        {
            switch (t)
            {
                case NamedTableReference n: found.Add(n); break;
                case JoinTableReference j: Walk(j.FirstTableReference); Walk(j.SecondTableReference); break;
                case JoinParenthesisTableReference p: Walk(p.Join); break;
            }
        }
        foreach (var t in from.TableReferences) Walk(t);
        return found;
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static string Q(string name) => $"[{name.Replace("]", "]]")}]";
    private static DraftResult Fail(string error) => new(null, error);
}
