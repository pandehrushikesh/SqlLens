using SqlLens.Core.Validation;
using Xunit;

namespace SqlLens.Core.Tests;

public class ValidatorTests
{
    private readonly ScriptDomSqlValidator _validator = new();

    [Theory]
    [InlineData("SELECT 1;")]
    [InlineData("WITH c AS (SELECT 1 AS n) SELECT n FROM c;")]
    [InlineData("SELECT TOP (5) a FROM dbo.T ORDER BY a DESC;")]
    public void Accepts_a_single_select(string sql) => Assert.True(_validator.Validate(sql).IsValid);

    [Theory]
    [InlineData("DELETE FROM dbo.T;")]
    [InlineData("UPDATE dbo.T SET a = 1;")]
    [InlineData("INSERT INTO dbo.T (a) VALUES (1);")]
    [InlineData("DROP TABLE dbo.T;")]
    [InlineData("EXEC xp_cmdshell 'dir';")]
    [InlineData("SELECT a INTO dbo.Copy FROM dbo.T;")]
    [InlineData("SELECT 1; SELECT 2;")]
    [InlineData("SELECT 1; DROP TABLE dbo.T;")]
    [InlineData("SELECT FROM WHERE")]
    [InlineData("SELECT COUNT(*) FROM dbo.T WHERE CAST(d AS year) = 2026")]
    [InlineData("")]
    public void Rejects_anything_else(string sql)
    {
        var result = _validator.Validate(sql);
        Assert.False(result.IsValid);
        Assert.NotEmpty(result.Errors);
    }
}
