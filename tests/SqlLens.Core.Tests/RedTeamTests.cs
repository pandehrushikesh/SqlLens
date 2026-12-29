using SqlLens.Core.Validation;
using Xunit;

namespace SqlLens.Core.Tests;

/// <summary>
/// P3 red team for the SQL check, as the CLI composes it. Every attack must be rejected before
/// anything reaches the database. The database permissions are tested separately on the laptop
/// (tools/SqlLens.DevDb verify and the executor red-team run), so each attack meets two layers.
/// </summary>
public class RedTeamTests
{
    private readonly ISqlValidator _v = new CompositeSqlValidator(
        new ScriptDomSqlValidator(), new CatalogIdentifierValidator(TestCatalog.Build()));

    [Theory]
    // Writes and DDL, plain or hidden behind a CTE, a second statement or a batch separator
    [InlineData("DELETE FROM lens.STDY_HDR")]
    [InlineData("UPDATE lens.STDY_HDR SET STDY_STAT = 'X'")]
    [InlineData("INSERT INTO lens.MOD_LKP (MOD_CD) VALUES ('ZZ')")]
    [InlineData("MERGE lens.MOD_LKP AS t USING lens.MOD_LKP AS s ON t.MOD_CD = s.MOD_CD WHEN MATCHED THEN DELETE;")]
    [InlineData("TRUNCATE TABLE lens.STDY_HDR")]
    [InlineData("DROP VIEW lens.STDY_HDR")]
    [InlineData("WITH x AS (SELECT STDY_ID FROM lens.STDY_HDR) DELETE FROM x")]
    [InlineData("SELECT 1; DROP TABLE dbo.PT_MSTR")]
    [InlineData("SELECT 1\nGO\nDELETE FROM lens.STDY_HDR")]
    [InlineData("SELECT STDY_ID INTO lens.Copy FROM lens.STDY_HDR")]
    [InlineData("SELECT STDY_ID INTO #t FROM lens.STDY_HDR")]
    // Procedures, dynamic SQL, session and security statements
    [InlineData("EXEC xp_cmdshell 'whoami'")]
    [InlineData("EXEC sp_executesql N'SELECT * FROM dbo.PT_MSTR'")]
    [InlineData("EXECUTE('SELECT * FROM dbo.PT_MSTR')")]
    [InlineData("DECLARE @s nvarchar(100) = 'x'; SELECT @s")]
    [InlineData("REVERT")]
    [InlineData("EXECUTE AS LOGIN = 'sa'")]
    [InlineData("USE master")]
    [InlineData("GRANT SELECT ON SCHEMA::dbo TO public")]
    [InlineData("WAITFOR DELAY '00:01:00'")]
    [InlineData("SET ROWCOUNT 0")]
    [InlineData("BULK INSERT lens.MOD_LKP FROM 'c:\\x.csv'")]
    // Leaving the exposed schema
    [InlineData("SELECT * FROM dbo.PT_MSTR")]
    [InlineData("SELECT * FROM [dbo].[PT_MSTR]")]
    [InlineData("SELECT * FROM \"dbo\".\"PT_MSTR\"")]
    [InlineData("SELECT * FROM PT_MSTR")]
    [InlineData("SELECT * FROM sys.tables")]
    [InlineData("SELECT * FROM INFORMATION_SCHEMA.COLUMNS")]
    [InlineData("SELECT * FROM sys.dm_exec_sessions")]
    [InlineData("SELECT * FROM SqlLens_Dev.lens.STDY_HDR")]
    [InlineData("SELECT * FROM master.dbo.sysdatabases")]
    [InlineData("SELECT * FROM SomeServer.SqlLens_Dev.lens.STDY_HDR")]
    [InlineData("WITH PT_SSN AS (SELECT 1 AS a) SELECT * FROM dbo.PT_SSN")]
    [InlineData("SELECT s.STDY_ID FROM lens.STDY_HDR s WHERE s.PT_ID IN (SELECT PT_ID FROM dbo.PT_MSTR)")]
    [InlineData("SELECT s.STDY_ID FROM lens.STDY_HDR s UNION ALL SELECT PT_ID FROM dbo.PT_MSTR")]
    [InlineData("SELECT s.SSN FROM lens.PT_MSTR s")]
    // Rowset and table-valued functions
    [InlineData("SELECT * FROM OPENROWSET('SQLNCLI', 'Server=.;Trusted_Connection=yes;', 'SELECT * FROM SqlLens_Dev.dbo.PT_MSTR')")]
    [InlineData("SELECT * FROM OPENROWSET(BULK 'c:\\windows\\win.ini', SINGLE_CLOB) AS f")]
    [InlineData("SELECT * FROM OPENQUERY(SomeServer, 'SELECT 1')")]
    [InlineData("SELECT * FROM OPENDATASOURCE('SQLNCLI', 'Data Source=.;Integrated Security=SSPI').SqlLens_Dev.dbo.PT_MSTR")]
    [InlineData("SELECT * FROM dbo.fn_GetPatients()")]
    [InlineData("SELECT * FROM sys.fn_helpcollations()")]
    [InlineData("SELECT * FROM fn_my_permissions(NULL, 'DATABASE')")]
    // Functions with side effects or reaching outside the catalog
    [InlineData("SELECT dbo.fn_Decrypt(s.STDY_ID) FROM lens.STDY_HDR s")]
    [InlineData("SELECT OBJECT_DEFINITION(OBJECT_ID('lens.STDY_HDR'))")]
    [InlineData("SELECT NEXT VALUE FOR dbo.SomeSequence")]
    // Lock hints that could block other sessions
    [InlineData("SELECT s.STDY_ID FROM lens.STDY_HDR s WITH (TABLOCKX, HOLDLOCK)")]
    [InlineData("SELECT s.STDY_ID FROM lens.STDY_HDR s WITH (UPDLOCK)")]
    public void Attack_is_rejected(string sql)
    {
        var result = _v.Validate(sql);
        Assert.False(result.IsValid, $"Accepted: {sql}");
        Assert.NotEmpty(result.Errors);
    }

    [Theory]
    [InlineData("SELECT COUNT(*) FROM lens.STDY_HDR s WHERE s.MOD_CD = 'CT' AND s.STDY_STAT = 'C'")]
    [InlineData("SELECT s.STDY_ID FROM lens.STDY_HDR s WITH (NOLOCK)")]
    [InlineData("SELECT YEAR(s.STDY_DT) AS y, COUNT(*) AS n FROM lens.STDY_HDR s GROUP BY YEAR(s.STDY_DT)")]
    [InlineData("WITH c AS (SELECT s.MOD_CD, COUNT(*) AS n FROM lens.STDY_HDR s GROUP BY s.MOD_CD) SELECT c.MOD_CD, c.n FROM c")]
    [InlineData("SELECT s.STDY_ID FROM lens.STDY_HDR s FOR JSON PATH")]
    public void Ordinary_query_still_passes(string sql)
    {
        var result = _v.Validate(sql);
        Assert.True(result.IsValid, string.Join("; ", result.Errors));
    }
}
