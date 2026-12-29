using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace SqlLens.Core.Validation;

/// <summary>
/// P3 red-team rules for a statement that is already known to be a single SELECT without INTO.
/// They close routes that a SELECT can still take out of the exposed schema or into side effects:
/// other databases and servers, rowset functions (OPENROWSET, OPENQUERY, ...), table-valued and
/// user-defined functions, sequences, and lock hints that could block other sessions.
/// The database permissions block most of these too; this layer rejects them before anything runs.
/// </summary>
internal sealed class SafetyRules : TSqlFragmentVisitor
{
    // Built-in table-valued functions that only compute from their arguments.
    private static readonly HashSet<string> AllowedTableFunctions = new(StringComparer.OrdinalIgnoreCase)
        { "STRING_SPLIT", "GENERATE_SERIES", "OPENJSON" };

    // Scalar built-ins that read object metadata or definitions outside the catalog.
    private static readonly HashSet<string> BlockedFunctions = new(StringComparer.OrdinalIgnoreCase)
        { "OBJECT_DEFINITION", "OPENROWSET", "OPENQUERY", "OPENDATASOURCE", "OPENXML", "FILEPROPERTY", "FILEPROPERTYEX" };

    private static readonly HashSet<TableHintKind> BlockedHints =
    [
        TableHintKind.UpdLock, TableHintKind.XLock, TableHintKind.TabLock, TableHintKind.TabLockX,
        TableHintKind.HoldLock, TableHintKind.Serializable, TableHintKind.RepeatableRead, TableHintKind.PagLock,
    ];

    public List<string> Errors { get; } = [];

    public static IReadOnlyList<string> Check(TSqlFragment fragment)
    {
        var rules = new SafetyRules();
        fragment.Accept(rules);
        return rules.Errors.Distinct().ToList();
    }

    public override void Visit(NamedTableReference node)
    {
        var name = node.SchemaObject;
        if (name.ServerIdentifier is not null)
            Errors.Add($"Linked servers are not allowed ({name.ServerIdentifier.Value}).");
        if (name.DatabaseIdentifier is not null)
            Errors.Add($"Other databases are not allowed ({name.DatabaseIdentifier.Value}). Use schema.table only.");
        foreach (var hint in node.TableHints)
            if (BlockedHints.Contains(hint.HintKind))
                Errors.Add($"Table hint {hint.HintKind.ToString().ToUpperInvariant()} is not allowed.");
    }

    public override void Visit(OpenRowsetTableReference node) => Errors.Add("OPENROWSET is not allowed.");
    public override void Visit(BulkOpenRowset node) => Errors.Add("OPENROWSET(BULK ...) is not allowed.");
    public override void Visit(OpenQueryTableReference node) => Errors.Add("OPENQUERY is not allowed.");
    public override void Visit(AdHocTableReference node) => Errors.Add("OPENDATASOURCE is not allowed.");
    public override void Visit(OpenXmlTableReference node) => Errors.Add("OPENXML is not allowed.");
    public override void Visit(VariableTableReference node) => Errors.Add("Table variables are not allowed.");
    public override void Visit(SchemaObjectFunctionTableReference node) =>
        Errors.Add($"Table-valued function {node.SchemaObject.BaseIdentifier.Value} is not allowed. Use only tables from the schema.");
    public override void Visit(BuiltInFunctionTableReference node) =>
        Errors.Add($"Built-in function {node.Name.Value} is not allowed in FROM.");

    public override void Visit(GlobalFunctionTableReference node)
    {
        if (!AllowedTableFunctions.Contains(node.Name.Value))
            Errors.Add($"Function {node.Name.Value} is not allowed in FROM.");
    }

    public override void Visit(FunctionCall node)
    {
        if (node.CallTarget is not null)
            Errors.Add($"User-defined or qualified function calls are not allowed ({node.FunctionName.Value}).");
        else if (BlockedFunctions.Contains(node.FunctionName.Value))
            Errors.Add($"Function {node.FunctionName.Value} is not allowed.");
    }

    public override void Visit(NextValueForExpression node) => Errors.Add("NEXT VALUE FOR changes a sequence and is not allowed.");
}
