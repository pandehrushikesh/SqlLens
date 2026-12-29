using Microsoft.SqlServer.TransactSql.ScriptDom;
using SqlLens.Core.Catalog;

namespace SqlLens.Core.Validation;

/// <summary>
/// Known identifiers only: every table must be an exposed table in the catalog's schema, and every
/// qualified column must exist in the table its alias points to. Error messages say where a column
/// really is, so the retry has something useful to work with.
/// Columns of CTEs and derived tables are not checked (their shape comes from the query itself).
/// </summary>
public sealed class CatalogIdentifierValidator(SchemaCatalog catalog) : ISqlValidator
{
    public ValidationResult Validate(string sql)
    {
        var fragment = new TSql160Parser(initialQuotedIdentifiers: true).Parse(new StringReader(sql), out var parseErrors);
        if (parseErrors.Count > 0) return ValidationResult.Valid; // syntax is the other validator's job

        var v = new Collector();
        fragment.Accept(v);

        var errors = new List<string>();
        var aliasToTable = new Dictionary<string, TableInfo>(StringComparer.OrdinalIgnoreCase);

        foreach (var (schema, name, alias) in v.Tables)
        {
            if (schema is null && v.Opaque.Contains(name)) continue; // reference to a CTE (a qualified name is never one)
            var table = catalog.Find(name);
            if (table is null)
            {
                errors.Add($"Table {name} does not exist. Use only tables from the schema, e.g. {catalog.SchemaName}.{catalog.Tables[0].Name}.");
                continue;
            }
            if (!string.Equals(schema, catalog.SchemaName, StringComparison.OrdinalIgnoreCase))
                errors.Add($"Qualify {name} as {catalog.SchemaName}.{name}.");
            aliasToTable[alias ?? name] = table;
            aliasToTable.TryAdd(name, table);
        }

        foreach (var (qualifier, column) in v.Columns)
        {
            if (qualifier is null)
            {
                bool known = aliasToTable.Values.Any(t => Has(t, column)) || v.SelectAliases.Contains(column) || v.Opaque.Count > 0;
                if (!known) errors.Add($"Column {column} does not exist in the tables used.{WhereIs(column, aliasToTable.Values)}");
                continue;
            }
            if (v.Opaque.Contains(qualifier)) continue;
            if (!aliasToTable.TryGetValue(qualifier, out var table))
            {
                errors.Add($"Unknown table or alias '{qualifier}' in {qualifier}.{column}.");
                continue;
            }
            if (!Has(table, column))
                errors.Add($"Column {qualifier}.{column} does not exist in {catalog.SchemaName}.{table.Name}.{WhereIs(column, aliasToTable.Values)}" +
                           JoinHint(table, qualifier, column, aliasToTable));
        }

        return errors.Count == 0 ? ValidationResult.Valid : new ValidationResult(false, errors.Distinct().ToList());
    }

    private static bool IsSolePrimaryKey(TableInfo t, string column) =>
        t.Columns.Count(c => c.IsPrimaryKey) == 1 &&
        t.Columns.Any(c => c.IsPrimaryKey && string.Equals(c.Name, column, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// If the column's home table is one foreign-key hop from any table already in the query and is
    /// not joined yet, spell out the join. The table the model named is tried first.
    /// (P2 round 3: the 3B repeated its query when only told where a column was;
    /// round 4: the link was one hop from a different table in the query.)
    /// </summary>
    private string JoinHint(TableInfo used, string alias, string column, IReadOnlyDictionary<string, TableInfo> aliasToTable)
    {
        // The column is already available from another table in the query: say which alias to use
        // instead of suggesting a new join (P4 Q27: 7B was told to join ORD_HDR although STDY_HDR was there).
        // Lookups are skipped: their code column is the join key, not where facts live (P4 Q27 round 2:
        // PRIO_LKP was found first and the hint fell back to a new join instead of naming STDY_HDR).
        bool Offers(KeyValuePair<string, TableInfo> kv) =>
            !string.Equals(kv.Value.Name, used.Name, StringComparison.OrdinalIgnoreCase) && !kv.Value.IsLookup && Has(kv.Value, column);
        var present = aliasToTable.FirstOrDefault(kv => Offers(kv) && !string.Equals(kv.Key, kv.Value.Name, StringComparison.OrdinalIgnoreCase));
        if (present.Value is null) present = aliasToTable.FirstOrDefault(Offers);
        if (present.Value is not null)
            return $" Use {present.Key}.{column} (from {present.Value.Name}) instead.";

        var joined = aliasToTable.Values.Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // One (alias, table) per table: prefer the alias the query used over the bare table name.
        var sources = aliasToTable
            .GroupBy(kv => kv.Value.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderBy(kv => string.Equals(kv.Key, g.Key, StringComparison.OrdinalIgnoreCase)).First())
            .OrderByDescending(kv => string.Equals(kv.Value.Name, used.Name, StringComparison.OrdinalIgnoreCase))
            .Select(kv => (Alias: string.Equals(kv.Value.Name, used.Name, StringComparison.OrdinalIgnoreCase) ? alias : kv.Key, Table: kv.Value))
            .ToList();

        foreach (var home in catalog.Tables.Where(t => Has(t, column) && !joined.Contains(t.Name))
                                           .OrderByDescending(t => IsSolePrimaryKey(t, column)))
        {
            var homePk = home.Columns.FirstOrDefault(c => c.IsPrimaryKey)?.Name;
            foreach (var (srcAlias, src) in sources)
            {
                var srcPk = src.Columns.FirstOrDefault(c => c.IsPrimaryKey)?.Name;
                var fk = src.Columns.FirstOrDefault(c => string.Equals(c.References, home.Name, StringComparison.OrdinalIgnoreCase));
                if (fk is not null && homePk is not null)
                    return $" Add JOIN {catalog.SchemaName}.{home.Name} ON {srcAlias}.{fk.Name} = {home.Name}.{homePk} and take {column} from {home.Name}.";
                var back = home.Columns.FirstOrDefault(c => string.Equals(c.References, src.Name, StringComparison.OrdinalIgnoreCase));
                if (back is not null && srcPk is not null)
                    return $" Add JOIN {catalog.SchemaName}.{home.Name} ON {home.Name}.{back.Name} = {srcAlias}.{srcPk} and take {column} from {home.Name}.";
            }
        }
        return "";
    }

    private static bool Has(TableInfo t, string column) =>
        t.Columns.Any(c => string.Equals(c.Name, column, StringComparison.OrdinalIgnoreCase));

    // Tables the query already uses come first: that is usually the one the model meant
    // (P2 round 2: for STDY_ID the hint listed four other tables and not STDY_HDR).
    private string WhereIs(string column, IEnumerable<TableInfo> inQuery)
    {
        var used = inQuery.Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var owners = catalog.Tables.Where(t => Has(t, column))
            .OrderByDescending(t => used.Contains(t.Name))
            .ThenByDescending(t => IsSolePrimaryKey(t, column))
            .ThenBy(t => t.Name, StringComparer.Ordinal)
            .Select(t => used.Contains(t.Name) ? $"{t.Name} (already in your query)" : t.Name)
            .Take(6).ToList();
        return owners.Count == 0 ? "" : $" {column} is in: {string.Join(", ", owners)}.";
    }

    private sealed class Collector : TSqlFragmentVisitor
    {
        public List<(string? Schema, string Name, string? Alias)> Tables { get; } = [];
        public List<(string? Qualifier, string Column)> Columns { get; } = [];
        public HashSet<string> Opaque { get; } = new(StringComparer.OrdinalIgnoreCase);       // CTE and derived-table names
        public HashSet<string> SelectAliases { get; } = new(StringComparer.OrdinalIgnoreCase);

        public override void Visit(NamedTableReference node) =>
            Tables.Add((node.SchemaObject.SchemaIdentifier?.Value, node.SchemaObject.BaseIdentifier.Value, node.Alias?.Value));

        public override void Visit(CommonTableExpression node) => Opaque.Add(node.ExpressionName.Value);

        public override void Visit(QueryDerivedTable node)
        {
            if (node.Alias?.Value is { } a) Opaque.Add(a);
        }

        public override void Visit(SelectScalarExpression node)
        {
            if (node.ColumnName?.Value is { } a) SelectAliases.Add(a);
        }

        public override void Visit(ColumnReferenceExpression node)
        {
            if (node.ColumnType != ColumnType.Regular || node.MultiPartIdentifier is null) return;
            var ids = node.MultiPartIdentifier.Identifiers;
            var column = ids[ids.Count - 1].Value;
            var qualifier = ids.Count >= 2 ? ids[ids.Count - 2].Value : null;
            Columns.Add((qualifier, column));
        }
    }
}
