using Microsoft.Data.SqlClient;

namespace SqlLens.DevDb;

/// <summary>
/// P1 exit check: the reader user can read ordinary data, cannot read anything marked sensitive,
/// and cannot change anything. Runs each probe as 'sqllens_app' on a fresh, unpooled connection.
/// </summary>
public sealed class Verifier(DevDatabase db)
{
    private const string AppUser = "sqllens_app";

    // Permission denied.
    private static readonly HashSet<int> PermissionErrors = [229, 230, 262, 297, 300];
    // In the lens schema, hidden things don't exist: invalid column (207) or invalid object (208) also counts as blocked.
    // For dbo it does not, so a typo or renamed table can't pass as "denied".
    private static readonly HashSet<int> NotExposedErrors = [207, 208];

    public async Task<bool> RunAsync()
    {
        await PrintRowCountsAsync();

        var mustWork = new[]
        {
            "SELECT COUNT(*) FROM lens.STDY_HDR",
            "SELECT TOP (1) * FROM lens.PT_MSTR /* star is safe: the view has no PHI columns */",
            "SELECT TOP (5) s.MOD_CD, COUNT(*) FROM lens.STDY_HDR s JOIN lens.MOD_LKP m ON m.MOD_CD = s.MOD_CD GROUP BY s.MOD_CD",
            "SELECT TOP (1) RPT_ID, TAT_MIN FROM lens.RPT_DTL"
        };

        var mustFail = new List<string>();
        foreach (var (table, column, level) in await SensitiveObjectsAsync())
            foreach (var schema in new[] { "lens", "dbo" })
                mustFail.Add(column is null
                    ? $"SELECT TOP (1) * FROM {schema}.[{table}] /* {level} table */"
                    : $"SELECT TOP (1) [{column}] FROM {schema}.[{table}] /* {level} column */");
        mustFail.AddRange(
        [
            "SELECT COUNT(*) FROM dbo.STDY_HDR /* dbo is off-limits, even for non-sensitive tables */",
            "SELECT TOP (1) * FROM dbo.MOD_LKP /* dbo is off-limits */",
            "UPDATE lens.MOD_LKP SET MOD_DESC = MOD_DESC WHERE 1 = 0",
            "SELECT * FROM dbo.vw_SqlLensSensitivity",
            "UPDATE dbo.MOD_LKP SET MOD_DESC = MOD_DESC WHERE 1 = 0",
            "DELETE FROM dbo.MOD_LKP WHERE 1 = 0",
            "INSERT INTO dbo.DX_LKP (DX_CD, DX_DESC) SELECT 'ZZ', 'probe' WHERE 1 = 0",
            "CREATE TABLE dbo.zz_probe (a int)"
        ]);

        int passed = 0, failed = 0;
        Console.WriteLine();
        Console.WriteLine($"Security checks as user '{AppUser}':");
        foreach (var sql in mustWork)
        {
            var error = await ProbeAsync(sql);
            if (Report(error is null, "allowed", sql, error is null ? null : $"error {error.Number}: {error.Message}")) passed++; else failed++;
        }
        foreach (var sql in mustFail)
        {
            var error = await ProbeAsync(sql);
            bool denied = error is not null && (PermissionErrors.Contains(error.Number) ||
                (sql.Contains(" lens.", StringComparison.Ordinal) && NotExposedErrors.Contains(error.Number)));
            var why = error is null ? "it succeeded" : denied ? null : $"unexpected error {error.Number}: {error.Message}";
            if (Report(denied, "blocked", sql, why)) passed++; else failed++;
        }

        Console.WriteLine();
        Console.WriteLine(failed == 0
            ? $"VERIFY PASSED: {passed} of {passed} checks."
            : $"VERIFY FAILED: {failed} of {passed + failed} checks failed.");
        return failed == 0;
    }

    private static bool Report(bool ok, string expectation, string sql, string? why)
    {
        Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  expect {expectation}  {sql}{(ok || why is null ? "" : $"  <- {why}")}");
        return ok;
    }

    /// <summary>Runs the SQL as the app user. Returns null on success, or the SQL error.</summary>
    private async Task<SqlException?> ProbeAsync(string sql)
    {
        await using var cn = await db.OpenAsync(pooling: false);
        try
        {
            await using var cmd = new SqlCommand($"EXECUTE AS USER = '{AppUser}';\n{sql};\nREVERT;", cn) { CommandTimeout = 60 };
            await using var reader = await cmd.ExecuteReaderAsync();
            do { while (await reader.ReadAsync()) { } } while (await reader.NextResultAsync());
            return null;
        }
        catch (SqlException ex)
        {
            return ex;
        }
    }

    private async Task<List<(string Table, string? Column, string Level)>> SensitiveObjectsAsync()
    {
        var list = new List<(string, string?, string)>();
        await using var cn = await db.OpenAsync();
        await using var cmd = new SqlCommand(
            "SELECT TableName, ColumnName, Sensitivity FROM dbo.vw_SqlLensSensitivity ORDER BY TableName, ColumnName", cn);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            list.Add((r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2)));
        if (list.Count == 0) throw new InvalidOperationException("No sensitivity markers found. Was 01-tables.sql run?");
        return list;
    }

    private async Task PrintRowCountsAsync()
    {
        await using var cn = await db.OpenAsync();
        await using var cmd = new SqlCommand("""
            SELECT t.name, SUM(p.rows)
            FROM sys.tables t JOIN sys.partitions p ON p.object_id = t.object_id AND p.index_id IN (0, 1)
            GROUP BY t.name ORDER BY t.name
            """, cn);
        await using var r = await cmd.ExecuteReaderAsync();
        int tables = 0;
        long rows = 0;
        while (await r.ReadAsync()) { tables++; rows += r.GetInt64(1); }
        Console.WriteLine($"Database [{db.Database}]: {tables} tables, {rows:N0} rows.");
    }
}
