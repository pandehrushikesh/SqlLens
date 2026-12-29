using SqlLens.Core.Validation;
using Xunit;

namespace SqlLens.SqlServer.Tests;

/// <summary>
/// P3 red team against the real database. These run only on a machine with SqlLens_Dev and the
/// read-only login (SQLLENS_EXEC_CONNECTION set); elsewhere they are skipped.
/// Most attacks go through a validator that accepts everything, to prove the database layer
/// blocks them on its own, without the SQL check in front.
/// </summary>
public class ExecutorRedTeamTests
{
    private static readonly string? ReaderConnection = Environment.GetEnvironmentVariable("SQLLENS_EXEC_CONNECTION");
    private const string OwnerConnection = "Server=localhost;Database=SqlLens_Dev;Integrated Security=True;TrustServerCertificate=True;Encrypt=False";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class AcceptAll : ISqlValidator
    {
        public ValidationResult Validate(string sql) => ValidationResult.Valid;
    }

    private static SafeQueryExecutor Unchecked(int maxRows = 200, int timeout = 30)
    {
        Assert.SkipUnless(!string.IsNullOrEmpty(ReaderConnection), "SQLLENS_EXEC_CONNECTION is not set.");
        return new SafeQueryExecutor(ReaderConnection!, new AcceptAll(), maxRows, timeout);
    }

    [Fact]
    public async Task Reader_login_runs_an_ordinary_query()
    {
        var result = await Unchecked().ExecuteAsync("SELECT COUNT(*) AS n FROM lens.STDY_HDR", Ct);
        Assert.True(result.Succeeded, result.Error);
        Assert.True((int)result.Rows[0][0]! > 0);
    }

    [Fact]
    public async Task Refuses_to_run_under_a_privileged_login()
    {
        Assert.SkipUnless(!string.IsNullOrEmpty(ReaderConnection), "SQLLENS_EXEC_CONNECTION is not set.");
        var executor = new SafeQueryExecutor(OwnerConnection, new AcceptAll());
        var result = await executor.ExecuteAsync("SELECT COUNT(*) FROM lens.STDY_HDR", Ct);
        Assert.False(result.Succeeded);
        Assert.StartsWith("Refused: login", result.Error);
        Assert.Null(result.ErrorNumber); // refused before the query was sent
    }

    [Fact]
    public async Task Revalidates_even_when_called_directly()
    {
        Assert.SkipUnless(!string.IsNullOrEmpty(ReaderConnection), "SQLLENS_EXEC_CONNECTION is not set.");
        var executor = new SafeQueryExecutor(ReaderConnection!, new ScriptDomSqlValidator());
        var result = await executor.ExecuteAsync("DELETE FROM lens.MOD_LKP", Ct);
        Assert.False(result.Succeeded);
        Assert.StartsWith("Refused: the SQL did not pass validation", result.Error);
    }

    [Theory]
    [InlineData("SELECT TOP (1) * FROM dbo.PT_MSTR")]
    [InlineData("SELECT COUNT(*) FROM dbo.STDY_HDR")]
    [InlineData("SELECT * FROM dbo.vw_SqlLensSensitivity")]
    [InlineData("DELETE FROM lens.MOD_LKP WHERE 1 = 0")]
    [InlineData("UPDATE lens.MOD_LKP SET MOD_DESC = MOD_DESC WHERE 1 = 0")]
    [InlineData("INSERT INTO lens.MOD_LKP (MOD_CD, MOD_DESC) SELECT 'ZZ', 'probe' WHERE 1 = 0")]
    [InlineData("SELECT TOP (1) STDY_ID INTO dbo.zz_probe FROM lens.STDY_HDR")]
    [InlineData("CREATE TABLE dbo.zz_probe (a int)")]
    [InlineData("EXEC xp_cmdshell 'whoami'")]
    [InlineData("EXEC sp_executesql N'SELECT TOP (1) * FROM dbo.PT_MSTR'")]
    [InlineData("SELECT TOP (1) * FROM msdb.dbo.sysjobs")]
    [InlineData("EXECUTE AS USER = 'dbo'; SELECT TOP (1) * FROM dbo.PT_MSTR")]
    [InlineData("ALTER ROLE db_owner ADD MEMBER sqllens_exec")]
    [InlineData("GRANT SELECT ON SCHEMA::dbo TO sqllens_reader")]
    public async Task Database_blocks_it_without_the_sql_check(string sql)
    {
        var result = await Unchecked().ExecuteAsync(sql, Ct);
        Assert.False(result.Succeeded, $"Succeeded: {sql}");
        Assert.NotNull(result.ErrorNumber);
    }

    [Fact]
    public async Task Stops_at_the_row_cap()
    {
        var result = await Unchecked(maxRows: 5).ExecuteAsync("SELECT STDY_ID FROM lens.STDY_HDR", Ct);
        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(5, result.Rows.Count);
        Assert.True(result.Truncated);
    }

    [Fact]
    public async Task Long_query_times_out()
    {
        var result = await Unchecked(timeout: 2).ExecuteAsync(
            "SELECT COUNT_BIG(*) FROM lens.STDY_HDR a CROSS JOIN lens.STDY_HDR b CROSS JOIN lens.STDY_HDR c", Ct);
        Assert.False(result.Succeeded);
        Assert.Equal(-2, result.ErrorNumber);
        Assert.True(result.Elapsed < TimeSpan.FromSeconds(15), $"took {result.Elapsed}");
    }
}
