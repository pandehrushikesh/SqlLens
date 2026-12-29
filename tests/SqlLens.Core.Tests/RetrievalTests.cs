using SqlLens.Core.Catalog;
using Xunit;

namespace SqlLens.Core.Tests;

public class RetrievalTests
{
    private static readonly SchemaCatalog Catalog = TestCatalog.Build();

    private static string[] Pick(string question) => TableRetriever.Select(Catalog, question).Select(t => t.Name).ToArray();

    [Fact]
    public void Value_hit_and_alias_pick_study_table()
    {
        var picked = Pick("How many completed CT studies were done in 2026?");
        Assert.Contains("STDY_HDR", picked);
        Assert.Contains("STAT_LKP", picked);     // "completed" matches a lookup row
        Assert.DoesNotContain("CHG_HDR", picked); // description words alone don't count
        Assert.DoesNotContain("SER_HDR", picked);
    }

    [Fact]
    public void Bridge_table_is_added_to_join_physician_to_studies()
    {
        var picked = Pick("Which referring physician ordered the second-highest number of studies?");
        Assert.Contains("REF_PHYS", picked);
        Assert.Contains("ORD_HDR", picked);
        Assert.Contains("STDY_HDR", picked);
        Assert.Contains("ORD_DTL", picked);       // bridge between ORD_HDR and STDY_HDR
        Assert.DoesNotContain("RPT_DTL", picked); // one bridge is enough to connect everything
    }

    [Fact]
    public void Radiologist_question_picks_reports_and_physicians()
    {
        var picked = Pick("Who are the top 5 radiologists by number of final reports signed in the last 30 days?");
        Assert.Contains("RPT_DTL", picked);
        Assert.Contains("REF_PHYS", picked);
    }

    [Fact]
    public void Modality_description_word_matches_lookup()
    {
        var picked = Pick("How many ultrasound exams last month?");
        Assert.Contains("MOD_LKP", picked);
        Assert.Contains("STDY_HDR", picked);
    }

    [Fact]
    public void Turnaround_per_modality_bridges_through_studies()
    {
        var picked = Pick("Average report turnaround per modality");
        Assert.Contains("RPT_DTL", picked);
        Assert.Contains("MOD_LKP", picked);
        Assert.Contains("STDY_HDR", picked);
    }

    [Fact]
    public void Unmatched_question_falls_back_to_studies()
    {
        Assert.Equal(new[] { "STDY_HDR" }, Pick("hello there"));
    }

    [Fact]
    public void Output_order_is_stable_for_prompt_caching()
    {
        var picked = Pick("referring physician ordered studies");
        Assert.Equal(picked.OrderBy(x => x, StringComparer.Ordinal), picked);
    }
}
