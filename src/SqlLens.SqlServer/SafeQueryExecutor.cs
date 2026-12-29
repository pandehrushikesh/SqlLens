using System.Data;
using System.Diagnostics;
using Microsoft.Data.SqlClient;
using SqlLens.Core.Execution;
using SqlLens.Core.Validation;

namespace SqlLens.SqlServer;

/// <summary>
/// Runs a SELECT under the dedicated read-only login, with every guard on:
/// <list type="bullet">
/// <item>the SQL is validated again here, so no caller can skip the check;</item>
/// <item>before the first query it checks who it is connected as, and refuses to run under
/// sysadmin, db_owner, a writer or DDL role, or any login that can read the dbo schema;</item>
/// <item>the query runs inside a transaction that is always rolled back;</item>
/// <item>at most <c>maxRows</c> rows are read, then the command is cancelled;</item>
/// <item>a command timeout and a lock timeout bound how long it can run or wait.</item>
/// </list>
/// </summary>
public sealed class SafeQueryExecutor(string connectionString, ISqlValidator validator, int maxRows = 200, int timeoutSeconds = 30)
    : IQueryExecutor
{
    private bool _identityChecked;

    public const string IdentityCheckSql = """
        SELECT SUSER_SNAME() AS LoginName,
               USER_NAME() AS UserName,
               IS_SRVROLEMEMBER('sysadmin') AS IsSysadmin,
               IS_MEMBER('db_owner') AS IsDbOwner,
               IS_MEMBER('db_datawriter') AS IsWriter,
               IS_MEMBER('db_ddladmin') AS IsDdlAdmin,
               IS_ROLEMEMBER('sqllens_reader') AS IsReader,
               HAS_PERMS_BY_NAME('dbo', 'SCHEMA', 'SELECT') AS CanReadDbo
        """;

    public async Task<QueryResult> ExecuteAsync(string sql, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var check = validator.Validate(sql);
        if (!check.IsValid)
            return Fail(sw, "Refused: the SQL did not pass validation. " + string.Join("; ", check.Errors));

        try
        {
            await using var cn = new SqlConnection(connectionString);
            await cn.OpenAsync(ct);

            if (!_identityChecked)
            {
                var problem = await CheckIdentityAsync(cn, ct);
                if (problem is not null) return Fail(sw, "Refused: " + problem);
                _identityChecked = true;
            }

            await using (var setup = new SqlCommand("SET LOCK_TIMEOUT 5000; SET DEADLOCK_PRIORITY LOW;", cn))
                await setup.ExecuteNonQueryAsync(ct);

            await using var tx = (SqlTransaction)await cn.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            try
            {
                await using var cmd = new SqlCommand(sql, cn, tx) { CommandTimeout = timeoutSeconds };
                var reader = await cmd.ExecuteReaderAsync(CommandBehavior.SingleResult, ct);
                try
                {
                    var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList();
                    var rows = new List<object?[]>();
                    bool truncated = false;
                    while (await reader.ReadAsync(ct))
                    {
                        // Stop at the cap and cancel, so the server stops producing the rest.
                        if (rows.Count == maxRows) { truncated = true; cmd.Cancel(); break; }
                        var values = new object[reader.FieldCount];
                        reader.GetValues(values);
                        rows.Add(values.Select(v => v is DBNull ? null : v).ToArray());
                    }
                    return new QueryResult(columns, rows, truncated, sw.Elapsed);
                }
                finally
                {
                    // After Cancel, closing the reader can report the cancellation; the rows are already read.
                    try { await reader.DisposeAsync(); } catch (SqlException) { }
                }
            }
            finally
            {
                try { await tx.RollbackAsync(CancellationToken.None); } catch (Exception e) when (e is InvalidOperationException or SqlException) { /* already rolled back or connection closed */ }
            }
        }
        catch (SqlException ex)
        {
            var message = ex.Number == -2 ? $"Timed out after {timeoutSeconds} s." : ex.Message;
            return Fail(sw, message, ex.Number);
        }
    }

    /// <summary>Returns null when the connection is the restricted reader, otherwise why it is not.</summary>
    public static async Task<string?> CheckIdentityAsync(SqlConnection cn, CancellationToken ct = default)
    {
        await using var cmd = new SqlCommand(IdentityCheckSql, cn);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return "could not read the connection's identity.";

        string login = r.GetString(0), user = r.GetString(1);
        int Flag(int i) => r.IsDBNull(i) ? 0 : r.GetInt32(i);
        var reasons = new List<string>();
        if (Flag(2) == 1) reasons.Add("sysadmin");
        if (Flag(3) == 1) reasons.Add("db_owner");
        if (Flag(4) == 1) reasons.Add("db_datawriter");
        if (Flag(5) == 1) reasons.Add("db_ddladmin");
        if (Flag(7) == 1) reasons.Add("can read the dbo schema");
        if (Flag(6) != 1) reasons.Add("not a member of sqllens_reader");

        return reasons.Count == 0 ? null
            : $"login {login} (user {user}) is not the restricted reader: {string.Join(", ", reasons)}. " +
              "Connect with the SqlLens read-only login (see README, P3).";
    }

    private static QueryResult Fail(Stopwatch sw, string error, int? number = null) =>
        new([], [], false, sw.Elapsed, error, number);
}
