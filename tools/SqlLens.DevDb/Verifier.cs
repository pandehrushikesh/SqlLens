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

        if (!string.IsNullOrEmpty(ReaderLogin.Password))
        {
            var (p, f) = await VerifyLoginAsync();
            passed += p; failed += f;
        }
        else
        {
            Console.WriteLine();
            Console.WriteLine($"Login checks skipped: {ReaderLogin.PasswordVariable} is not set.");
        }

        Console.WriteLine();
        Console.WriteLine(failed == 0
            ? $"VERIFY PASSED: {passed} of {passed} checks."
            : $"VERIFY FAILED: {failed} of {passed + failed} checks failed.");
        return failed == 0;
    }

    /// <summary>P3: the same checks through the real login the executor uses, not via EXECUTE AS.</summary>
    private async Task<(int Passed, int Failed)> VerifyLoginAsync()
    {
        int passed = 0, failed = 0;
        Console.WriteLine();
        Console.WriteLine($"Login checks as '{ReaderLogin.LoginName}':");
        await using var cn = new SqlConnection(ReaderLogin.ConnectionString(db));
        try { await cn.OpenAsync(); }
        catch (SqlException ex)
        {
            Report(false, "able to connect", ReaderLogin.LoginName, $"error {ex.Number}: {ex.Message}");
            return (0, 1);
        }

        await using (var cmd = new SqlCommand("""
            SELECT IS_SRVROLEMEMBER('sysadmin'), IS_MEMBER('db_owner'), IS_MEMBER('db_datawriter'),
                   IS_MEMBER('db_ddladmin'), IS_ROLEMEMBER('sqllens_reader'), HAS_PERMS_BY_NAME('dbo', 'SCHEMA', 'SELECT')
            """, cn))
        await using (var r = await cmd.ExecuteReaderAsync())
        {
            await r.ReadAsync();
            int F(int i) => r.IsDBNull(i) ? 0 : r.GetInt32(i);
            var flags = $"sysadmin={F(0)} db_owner={F(1)} writer={F(2)} ddladmin={F(3)} reader={F(4)} dbo-select={F(5)}";
            bool ok = F(0) == 0 && F(1) == 0 && F(2) == 0 && F(3) == 0 && F(4) == 1 && F(5) == 0;
            if (Report(ok, "restricted identity", flags, ok ? null : "the login has more rights than the reader role")) passed++; else failed++;
        }

        var checks = new (string Sql, bool MustWork)[]
        {
            ("SELECT COUNT(*) FROM lens.STDY_HDR", true),
            ("SELECT COUNT(*) FROM dbo.STDY_HDR", false),
            ("SELECT TOP (1) * FROM dbo.PT_MSTR", false),
            ("DELETE FROM lens.MOD_LKP WHERE 1 = 0", false),
            ("SELECT TOP (1) * FROM msdb.dbo.sysjobs /* other database */", false),
            ("EXEC xp_cmdshell 'whoami'", false),
        };
        foreach (var (sql, mustWork) in checks)
        {
            SqlException? error = null;
            try
            {
                await using var cmd = new SqlCommand(sql, cn) { CommandTimeout = 60 };
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync()) { }
            }
            catch (SqlException ex) { error = ex; }

            bool ok = mustWork ? error is null : error is not null && PermissionErrors.Contains(error.Number);
            var why = ok ? null : error is null ? "it succeeded" : $"error {error.Number}: {error.Message}";
            if (Report(ok, mustWork ? "allowed" : "blocked", sql, why)) passed++; else failed++;
        }

        await using (var cmd = new SqlCommand("SELECT COUNT(*) FROM sys.databases WHERE name NOT IN ('master', 'tempdb', DB_NAME())", cn))
        {
            var others = (int)(await cmd.ExecuteScalarAsync())!;
            if (Report(others == 0, "hidden", "other databases in sys.databases", $"{others} visible")) passed++; else failed++;
        }
        return (passed, failed);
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
