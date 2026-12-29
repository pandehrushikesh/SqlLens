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
        Assert.Contains("RPT_ID is in: RPT_DTL (already in your query)", error);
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
    public void Hint_lists_the_table_already_in_the_query_first()
    {
        // P2 round 2 (3B): STDY_ID taken from ORD_DTL while STDY_HDR was in the query.
        var result = _v.Validate("SELECT COUNT(T1.STDY_ID) FROM lens.ORD_DTL AS T1 JOIN lens.STDY_HDR s ON s.ORD_DTL_ID = T1.ORD_DTL_ID");
        Assert.Contains("STDY_ID is in: STDY_HDR (already in your query)", Assert.Single(result.Errors));
    }

    [Fact]
    public void Missing_join_is_spelled_out()
    {
        // P2 round 3 (3B): took PHYS_NM from ORD_HDR and repeated the query when only told where the column was.
        var result = _v.Validate("SELECT T2.PHYS_NM FROM lens.ORD_HDR AS T2");
        Assert.Contains("Add JOIN lens.REF_PHYS ON T2.REF_PHYS_ID = REF_PHYS.PHYS_ID", result.Errors[0]);
    }

    [Fact]
    public void Join_hint_starts_from_any_table_in_the_query()
    {
        // P2 round 4 (3B): REF_PHYS_ID taken from STDY_HDR; ORD_HDR is one hop from ORD_DTL, not STDY_HDR.
        var result = _v.Validate(
            "SELECT T3.REF_PHYS_ID FROM lens.ORD_DTL AS T1 JOIN lens.STDY_HDR AS T3 ON T1.ORD_DTL_ID = T3.ORD_DTL_ID");
        Assert.Contains("Add JOIN lens.ORD_HDR ON T1.ORD_ID = ORD_HDR.ORD_ID", result.Errors[0]);
    }

    [Fact]
    public void Column_already_in_another_query_table_points_there()
    {
        // P4 Q27 (7B): PRIO_CD taken from RPT_DTL although STDY_HDR, also in the query, has it.
        var result = _v.Validate("SELECT COUNT(*) FROM lens.RPT_DTL rd JOIN lens.STDY_HDR sh ON sh.STDY_ID = rd.STDY_ID WHERE rd.MOD_CD = 'CT'");
        Assert.Contains("Use sh.MOD_CD (from STDY_HDR) instead.", result.Errors[0]);
        Assert.DoesNotContain("Add JOIN", result.Errors[0]);
    }

    [Fact]
    public void Lookup_in_the_query_does_not_hide_the_fact_table()
    {
        // P4 Q27 round 2: the lookup (PRIO_LKP there, MOD_LKP here) was joined first and hid STDY_HDR.
        var result = _v.Validate("SELECT COUNT(*) FROM lens.MOD_LKP m JOIN lens.RPT_DTL rd ON rd.MOD_CD = m.MOD_CD " +
                                 "JOIN lens.STDY_HDR sh ON sh.STDY_ID = rd.STDY_ID");
        Assert.Contains("Use sh.MOD_CD (from STDY_HDR) instead.", result.Errors[0]);
    }

    [Fact]
    public void Top_with_offset_is_rejected()
    {
        // P2 round 2 (7B): parses, but SQL Server raises Msg 10741.
        var result = new ScriptDomSqlValidator().Validate(
            "SELECT TOP 1 PHYS_NM FROM lens.REF_PHYS ORDER BY PHYS_NM OFFSET 1 ROWS FETCH NEXT 1 ROWS ONLY;");
        Assert.False(result.IsValid);
        Assert.Contains("Remove TOP", result.Errors[0]);
    }

    [Fact]
    public void Composite_stops_at_the_first_rejection()
    {
        var composite = new CompositeSqlValidator(new ScriptDomSqlValidator(), _v);
        Assert.False(composite.Validate("DELETE FROM lens.STDY_HDR").IsValid);
        Assert.True(composite.Validate("SELECT TOP (1) STDY_ID FROM lens.STDY_HDR").IsValid);
    }
}
