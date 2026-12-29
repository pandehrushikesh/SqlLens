using SqlLens.Core.Validation;
using Xunit;

namespace SqlLens.Core.Tests;

public class IdentifierValidatorTests
{
    private readonly CatalogIdentifierValidator _v = new(TestCatalog.Build());

    [Theory]
    [InlineData("SELECT COUNT(*) FROM lens.STDY_HDR WHERE MOD_CD = 'CT'")]
    [InlineData("SELECT r.PHYS_NM, COUNT(rd.RPT_ID) AS n FROM lens.REF_PHYS r JOIN lens.RPT_DTL rd ON r.PHYS_ID = rd.RAD_ID GROUP BY r.PHYS_NM ORDER BY n DESC")]
    [InlineData("WITH c AS (SELECT MOD_CD, COUNT(*) AS n FROM lens.STDY_HDR GROUP BY MOD_CD) SELECT c.MOD_CD, c.n FROM c")]
    [InlineData("SELECT d, n FROM (SELECT CAST(STDY_DT AS date) AS d, COUNT(*) AS n FROM lens.STDY_HDR GROUP BY CAST(STDY_DT AS date)) t")]
    public void Accepts_known_identifiers(string sql) => Assert.True(_v.Validate(sql).IsValid, string.Join("; ", _v.Validate(sql).Errors));

    [Fact]
    public void Rejects_column_on_the_wrong_table_and_says_where_it_is()
    {
        // From the P2 laptop run (7B): RPT_ID lives in RPT_DTL, not REF_PHYS.
        var result = _v.Validate("SELECT r.PHYS_NM, COUNT(r.RPT_ID) FROM lens.REF_PHYS r JOIN lens.RPT_DTL rd ON r.PHYS_ID = rd.RAD_ID GROUP BY r.PHYS_NM");
        Assert.False(result.IsValid);
        var error = Assert.Single(result.Errors);
        Assert.Contains("r.RPT_ID does not exist in lens.REF_PHYS", error);
        Assert.Contains("RPT_ID is in: RPT_DTL", error);
    }

    [Fact]
    public void Rejects_invented_column()
    {
        var result = _v.Validate("SELECT T2.PHYS_NM FROM lens.ORD_HDR AS T2");
        Assert.False(result.IsValid);
        Assert.Contains("PHYS_NM is in: REF_PHYS", result.Errors[0]);
    }

    [Fact]
    public void Rejects_unknown_table() =>
        Assert.False(_v.Validate("SELECT COUNT(*) FROM lens.PT_ADDR").IsValid);

    [Fact]
    public void Requires_the_lens_schema()
    {
        var result = _v.Validate("SELECT COUNT(*) FROM dbo.STDY_HDR");
        Assert.False(result.IsValid);
        Assert.Contains("lens.STDY_HDR", result.Errors[0]);
    }

    [Fact]
    public void Limit_gets_a_concrete_hint()
    {
        var result = new ScriptDomSqlValidator().Validate("SELECT PHYS_NM FROM lens.REF_PHYS ORDER BY PHYS_NM LIMIT 5;");
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("Use SELECT TOP (n)"));
    }

    [Fact]
    public void Composite_stops_at_the_first_rejection()
    {
        var composite = new CompositeSqlValidator(new ScriptDomSqlValidator(), _v);
        Assert.False(composite.Validate("DELETE FROM lens.STDY_HDR").IsValid);
        Assert.True(composite.Validate("SELECT TOP (1) STDY_ID FROM lens.STDY_HDR").IsValid);
    }
}
