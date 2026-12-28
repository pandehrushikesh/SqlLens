using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace SqlLens.Core.Validation;

/// <summary>
/// First guardrail: the text must parse as T-SQL and be exactly one SELECT with no INTO.
/// P3 adds the rest (known identifiers only, exposure allowlist, no EXEC/xp_, etc.).
/// </summary>
public sealed class ScriptDomSqlValidator : ISqlValidator
{
    public ValidationResult Validate(string sql)
    {
        if (string.IsNullOrWhiteSpace(sql)) return ValidationResult.Invalid("The reply contained no SQL.");

        var parser = new TSql160Parser(initialQuotedIdentifiers: true);
        var fragment = parser.Parse(new StringReader(sql), out var parseErrors);
        if (parseErrors.Count > 0)
            return new ValidationResult(false, parseErrors.Select(e => $"Syntax error at line {e.Line}: {e.Message}").ToList());

        if (fragment is not TSqlScript script) return ValidationResult.Invalid("Could not read the SQL.");

        var statements = script.Batches.SelectMany(b => b.Statements).ToList();
        if (statements.Count != 1)
            return ValidationResult.Invalid($"Expected exactly one statement but found {statements.Count}.");

        if (statements[0] is not SelectStatement select)
            return ValidationResult.Invalid($"Only SELECT is allowed, but got {statements[0].GetType().Name.Replace("Statement", "")}.");

        if (select.Into is not null)
            return ValidationResult.Invalid("SELECT ... INTO is not allowed.");

        return ValidationResult.Valid;
    }
}
