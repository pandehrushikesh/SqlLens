using System.Text.RegularExpressions;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace SqlLens.Core.Validation;

/// <summary>
/// First guardrail: the text must parse as T-SQL and be exactly one SELECT with no INTO,
/// and must pass the red-team rules in <see cref="SafetyRules"/>. Identifiers are checked
/// against the catalog by <see cref="CatalogIdentifierValidator"/>.
/// </summary>
public sealed class ScriptDomSqlValidator : ISqlValidator
{
    public ValidationResult Validate(string sql)
    {
        if (string.IsNullOrWhiteSpace(sql)) return ValidationResult.Invalid("The reply contained no SQL.");

        var parser = new TSql160Parser(initialQuotedIdentifiers: true);
        var fragment = parser.Parse(new StringReader(sql), out var parseErrors);
        if (parseErrors.Count > 0)
        {
            var errors = parseErrors.Select(e => $"Syntax error at line {e.Line}: {e.Message}").ToList();
            errors.AddRange(DialectHints(sql));
            return new ValidationResult(false, errors);
        }

        if (fragment is not TSqlScript script) return ValidationResult.Invalid("Could not read the SQL.");

        var statements = script.Batches.SelectMany(b => b.Statements).ToList();
        if (statements.Count != 1)
            return ValidationResult.Invalid($"Expected exactly one statement but found {statements.Count}.");

        if (statements[0] is not SelectStatement select)
            return ValidationResult.Invalid($"Only SELECT is allowed, but got {statements[0].GetType().Name.Replace("Statement", "")}.");

        if (select.Into is not null)
            return ValidationResult.Invalid("SELECT ... INTO is not allowed.");

        // Parses, but SQL Server refuses it at run time (Msg 10741).
        var topWithOffset = new TopWithOffsetFinder();
        select.Accept(topWithOffset);
        if (topWithOffset.Found)
            return ValidationResult.Invalid("TOP cannot be combined with OFFSET ... FETCH in the same query. " +
                "Remove TOP and keep ORDER BY ... OFFSET k ROWS FETCH NEXT n ROWS ONLY.");

        var badType = new UnknownTypeFinder();
        select.Accept(badType);
        if (badType.Name is { } typeName)
            return ValidationResult.Invalid($"'{typeName}' is not a SQL Server data type. " +
                "For parts of a date use YEAR(x), MONTH(x) or DATEPART(...), not CAST(x AS year).");

        var unsafeParts = SafetyRules.Check(select);
        if (unsafeParts.Count > 0) return new ValidationResult(false, unsafeParts);

        return ValidationResult.Valid;
    }

    // Small models often write MySQL/PostgreSQL syntax. A concrete hint changes the retry; the bare
    // parser message ("Expected OFFSET but encountered LIMIT") did not (P2 run: same SQL three times).
    private static IEnumerable<string> DialectHints(string sql)
    {
        if (Regex.IsMatch(sql, @"\bLIMIT\s+\d+", RegexOptions.IgnoreCase))
            yield return "SQL Server has no LIMIT. Use SELECT TOP (n) ... ORDER BY ..., or to skip rows " +
                         "(e.g. second-highest) ORDER BY ... OFFSET k ROWS FETCH NEXT n ROWS ONLY without TOP.";
        if (sql.Contains('`'))
            yield return "SQL Server does not use backticks. Use [brackets] or no quotes around names.";
        if (Regex.IsMatch(sql, @"\bILIKE\b", RegexOptions.IgnoreCase))
            yield return "SQL Server has no ILIKE. Use LIKE (comparisons are case-insensitive by default).";
    }

    // Parses, but fails at run time with Msg 243 (P4 Q15: CAST(... AS year)).
    private sealed class UnknownTypeFinder : TSqlFragmentVisitor
    {
        public string? Name { get; private set; }

        public override void Visit(UserDataTypeReference node)
        {
            if (node.Name.SchemaIdentifier is null && node.Name.BaseIdentifier.Value is var n &&
                !n.Equals("sysname", StringComparison.OrdinalIgnoreCase))
                Name ??= n;
        }
    }

    private sealed class TopWithOffsetFinder : TSqlFragmentVisitor
    {
        public bool Found { get; private set; }

        public override void Visit(QuerySpecification node)
        {
            if (node.TopRowFilter is not null && node.OffsetClause is not null) Found = true;
        }
    }
}
