using Microsoft.Data.SqlClient;
using SqlLens.Core.Catalog;

namespace SqlLens.SqlServer;

/// <summary>
/// Builds the SqlLens catalog from the database's exposure schema (default 'lens').
/// Only objects in that schema are included, so sensitive tables and columns never enter the catalog.
/// Keys, foreign keys, descriptions and aliases come from the dbo tables behind the views.
/// At L1 it also samples distinct values of short code columns and full rows of small lookup tables.
/// </summary>
public sealed class CatalogLoader(string connectionString, string exposureSchema = "lens")
{
    public int MaxDistinctValues { get; init; } = 15;
    public int MaxLookupRows { get; init; } = 30;

    private sealed record RawColumn(string Table, string Column, string Type, short MaxLength, byte Precision, byte Scale, bool Nullable);

    public async Task<SchemaCatalog> LoadAsync(ExposureLevel exposure, CancellationToken ct = default)
    {
        await using var cn = new SqlConnection(connectionString);
        await cn.OpenAsync(ct);

        var columns = await ReadAsync(cn, """
            SELECT v.name, c.name, TYPE_NAME(c.user_type_id), c.max_length, c.precision, c.scale, c.is_nullable
            FROM sys.views v JOIN sys.columns c ON c.object_id = v.object_id
            WHERE v.schema_id = SCHEMA_ID(@schema)
            ORDER BY v.name, c.column_id
            """, r => new RawColumn(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt16(3), r.GetByte(4), r.GetByte(5), r.GetBoolean(6)), ct);

        var pks = (await ReadAsync(cn, """
            SELECT t.name, c.name
            FROM sys.indexes i
            JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
            JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            JOIN sys.tables t ON t.object_id = i.object_id
            WHERE i.is_primary_key = 1 AND t.schema_id = SCHEMA_ID('dbo')
            """, r => (r.GetString(0), r.GetString(1)), ct)).ToHashSet();

        var fks = (await ReadAsync(cn, """
            SELECT pt.name, pc.name, rt.name
            FROM sys.foreign_key_columns fkc
            JOIN sys.tables pt ON pt.object_id = fkc.parent_object_id
            JOIN sys.columns pc ON pc.object_id = fkc.parent_object_id AND pc.column_id = fkc.parent_column_id
            JOIN sys.tables rt ON rt.object_id = fkc.referenced_object_id
            WHERE pt.schema_id = SCHEMA_ID('dbo')
            """, r => (Table: r.GetString(0), Column: r.GetString(1), Ref: r.GetString(2)), ct))
            .GroupBy(x => (x.Table, x.Column)).ToDictionary(g => g.Key, g => g.First().Ref);

        var props = await ReadAsync(cn, """
            SELECT t.name, c.name, ep.name, CAST(ep.value AS nvarchar(400))
            FROM sys.extended_properties ep
            JOIN sys.tables t ON t.object_id = ep.major_id
            LEFT JOIN sys.columns c ON c.object_id = ep.major_id AND c.column_id = ep.minor_id AND ep.minor_id > 0
            WHERE ep.class = 1 AND ep.name IN (N'MS_Description', N'SqlLens_Aliases') AND t.schema_id = SCHEMA_ID('dbo')
            """, r => (Table: r.GetString(0), Column: r.IsDBNull(1) ? null : r.GetString(1), Name: r.GetString(2), Value: r.GetString(3)), ct);

        string? Prop(string table, string? column, string name) =>
            props.FirstOrDefault(p => p.Table == table && p.Column == column && p.Name == name).Value;

        var exposedTables = columns.Select(c => c.Table).Distinct().ToHashSet();
        var tables = new List<TableInfo>();
        foreach (var group in columns.GroupBy(c => c.Table))
        {
            var table = group.Key;
            var cols = new List<ColumnInfo>();
            foreach (var c in group)
            {
                // Only keep a foreign key if its target is exposed too.
                var refTable = fks.TryGetValue((table, c.Column), out var rt) && exposedTables.Contains(rt) ? rt : null;
                IReadOnlyList<string>? values = null;
                if (exposure == ExposureLevel.L1 && IsCodeColumn(c))
                    values = await DistinctValuesAsync(cn, table, c.Column, ct);
                cols.Add(new ColumnInfo(c.Column, FormatType(c), c.Nullable, pks.Contains((table, c.Column)), refTable,
                    Prop(table, c.Column, "MS_Description"), values));
            }

            IReadOnlyList<IReadOnlyList<string>>? lookupRows = null;
            if (exposure == ExposureLevel.L1 && table.EndsWith("_LKP", StringComparison.OrdinalIgnoreCase))
                lookupRows = await LookupRowsAsync(cn, table, ct);

            var aliases = (Prop(table, null, "SqlLens_Aliases") ?? "")
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            tables.Add(new TableInfo(table, Prop(table, null, "MS_Description"), aliases, cols, lookupRows));
        }

        return new SchemaCatalog(exposureSchema, exposure, tables);

        // Query text uses the schema parameter.
        async Task<List<T>> ReadAsync<T>(SqlConnection conn, string sql, Func<SqlDataReader, T> map, CancellationToken token)
        {
            await using var cmd = new SqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("@schema", exposureSchema);
            await using var r = await cmd.ExecuteReaderAsync(token);
            var list = new List<T>();
            while (await r.ReadAsync(token)) list.Add(map(r));
            return list;
        }
    }

    private static bool IsCodeColumn(RawColumn c) =>
        c.Type is "char" or "varchar" or "nchar" or "nvarchar" && c.MaxLength is > 0 and <= 12 || c.Type == "bit";

    private async Task<IReadOnlyList<string>?> DistinctValuesAsync(SqlConnection cn, string table, string column, CancellationToken ct)
    {
        var sql = $"""
            SELECT TOP ({MaxDistinctValues + 1}) CAST({Q(column)} AS nvarchar(100))
            FROM {Q(exposureSchema)}.{Q(table)}
            WHERE {Q(column)} IS NOT NULL
            GROUP BY {Q(column)}
            ORDER BY COUNT(*) DESC, CAST({Q(column)} AS nvarchar(100))
            """;
        await using var cmd = new SqlCommand(sql, cn) { CommandTimeout = 60 };
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var values = new List<string>();
        while (await r.ReadAsync(ct)) values.Add(r.GetString(0).TrimEnd());
        return values.Count is > 0 && values.Count <= MaxDistinctValues ? values : null;   // too many = not low-cardinality
    }

    private async Task<IReadOnlyList<IReadOnlyList<string>>?> LookupRowsAsync(SqlConnection cn, string table, CancellationToken ct)
    {
        await using var cmd = new SqlCommand($"SELECT TOP ({MaxLookupRows + 1}) * FROM {Q(exposureSchema)}.{Q(table)}", cn);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var rows = new List<IReadOnlyList<string>>();
        while (await r.ReadAsync(ct))
        {
            var row = new string[r.FieldCount];
            for (int i = 0; i < r.FieldCount; i++) row[i] = r.IsDBNull(i) ? "NULL" : Convert.ToString(r.GetValue(i), System.Globalization.CultureInfo.InvariantCulture)!.TrimEnd();
            rows.Add(row);
        }
        return rows.Count is > 0 && rows.Count <= MaxLookupRows ? rows : null;
    }

    private static string FormatType(RawColumn c) => c.Type switch
    {
        "char" or "varchar" or "binary" or "varbinary" => $"{c.Type}({(c.MaxLength == -1 ? "max" : c.MaxLength.ToString())})",
        "nchar" or "nvarchar" => $"{c.Type}({(c.MaxLength == -1 ? "max" : (c.MaxLength / 2).ToString())})",
        "decimal" or "numeric" => $"{c.Type}({c.Precision},{c.Scale})",
        _ => c.Type
    };

    private static string Q(string name) => "[" + name.Replace("]", "]]") + "]";
}
