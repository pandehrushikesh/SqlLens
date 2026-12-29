using SqlLens.Core.Catalog;
using Xunit;

namespace SqlLens.Core.Tests;

/// <summary>
/// Tests against a catalog exported from the real dev database:
///   dotnet run --project src/SqlLens.Cli -- --export-catalog tests/SqlLens.Core.Tests/catalog.snapshot.json
/// Skipped when the snapshot is missing.
/// </summary>
public class SnapshotTests
{
    private static readonly string SnapshotPath = Path.Combine(AppContext.BaseDirectory, "catalog.snapshot.json");

    private static SchemaCatalog Load()
    {
        Assert.SkipUnless(File.Exists(SnapshotPath), "catalog.snapshot.json not present");
        return SchemaCatalog.FromJson(File.ReadAllText(SnapshotPath));
    }

    public static TheoryData<string, string[]> Questions => new()
    {
        { "How many completed CT studies were done in 2026?", ["STDY_HDR"] },
        { "List the distinct body parts that have been scanned with MR.", ["STDY_HDR"] },
        { "Which referring physician ordered the second-highest number of studies?", ["REF_PHYS", "ORD_HDR", "ORD_DTL", "STDY_HDR"] },
        { "For each modality, what is the average turnaround time in minutes for final reports?", ["RPT_DTL", "STDY_HDR", "MOD_LKP"] },
        { "Which completed studies do not have any report yet?", ["STDY_HDR", "RPT_DTL"] },
        { "Show the number of studies per month in 2026, broken down by modality.", ["STDY_HDR", "MOD_LKP"] },
        { "Who are the top 5 radiologists by number of final reports signed in the last 30 days?", ["RPT_DTL", "REF_PHYS"] },
        { "How many appointments were no-shows last month?", ["APPT_SCHED"] },
        { "What is the total storage in GB per archive tier?", ["IMG_STOR"] },
        { "Total charges billed per insurance carrier this year", ["CHG_HDR", "INS_CARR_LKP"] },
        { "How many studies needed contrast, by contrast agent?", ["STDY_CNTRST", "CNTRST_LKP"] },
        { "Average number of images per series for MR studies", ["SER_HDR", "STDY_HDR"] }
    };

    [Theory]
    [MemberData(nameof(Questions))]
    public void Retrieval_picks_the_needed_tables_within_budget(string question, string[] expected)
    {
        var catalog = Load();
        var picked = TableRetriever.Select(catalog, question).Select(t => t.Name).ToList();
        foreach (var table in expected) Assert.Contains(table, picked);

        var context = SchemaRenderer.Render(catalog, TableRetriever.Select(catalog, question), question);
        Assert.True(context.Length < 4000, $"Schema context is {context.Length} chars (~{context.Length / 4} tokens) for: {question}");
    }

    [Fact]
    public void Snapshot_contains_no_sensitive_objects()
    {
        var catalog = Load();
        string[] tables = ["PT_ADDR", "PT_CNTCT", "PT_INS", "RPT_TXT", "USR_ACCT", "SYS_AUD_LOG"];
        string[] columns = ["MRN", "PT_FNAME", "PT_LNAME", "PT_DOB", "CLIN_HX", "ACC_NO", "STDY_UID", "SER_UID", "ADDM_TXT"];
        foreach (var t in tables) Assert.Null(catalog.Find(t));
        foreach (var c in columns) Assert.DoesNotContain(catalog.Tables, t => t.Columns.Any(col => col.Name == c));
    }
}
