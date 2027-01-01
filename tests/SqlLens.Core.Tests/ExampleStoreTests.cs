using SqlLens.Core.Examples;
using SqlLens.Core.Pipeline;
using SqlLens.Core.Validation;
using Xunit;

namespace SqlLens.Core.Tests;

public class ExampleStoreTests
{
    private static readonly ISqlValidator Validator = new CompositeSqlValidator(
        new ScriptDomSqlValidator(), new CatalogIdentifierValidator(TestCatalog.Build()));

    private static ExampleStore Store(string? userPath = null) => new(
    [
        new Example("How many final reports were signed in March 2026?",
            "SELECT COUNT(*) FROM lens.RPT_DTL WHERE RPT_STAT IN ('F', 'A')", "seed"),
        new Example("Which modality code had the third-most completed studies?",
            "SELECT MOD_CD FROM lens.STDY_HDR GROUP BY MOD_CD ORDER BY COUNT(*) DESC OFFSET 2 ROWS FETCH NEXT 1 ROWS ONLY", "seed"),
        new Example("Stale example", "SELECT OLD_COL FROM lens.STDY_HDR", "seed"),
    ], Validator, userPath);

    [Fact]
    public void Invalid_examples_are_dropped()
    {
        var store = Store();
        Assert.Equal(2, store.All.Count);
        Assert.Single(store.Rejected);
    }

    [Fact]
    public void Picks_examples_that_share_content_words()
    {
        var picked = Store().Select("Which radiologists signed the most final reports in 2026?");
        Assert.Equal("How many final reports were signed in March 2026?", Assert.Single(picked).Question);
    }

    [Fact]
    public void Picks_nothing_for_an_unrelated_question() =>
        Assert.Empty(Store().Select("How many female patients are there?"));

    [Fact]
    public async Task Saves_a_verified_example_once_and_uses_it()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sqllens-examples-{Guid.NewGuid():N}.json");
        try
        {
            var store = Store(path);
            var ct = TestContext.Current.CancellationToken;
            Assert.True(await store.AddAsync("How many cancelled studies per modality code?", "SELECT MOD_CD, COUNT(*) FROM lens.STDY_HDR WHERE STDY_STAT = 'X' GROUP BY MOD_CD", ct));
            Assert.False(await store.AddAsync("how many CANCELLED studies per modality code", "SELECT 1", ct));

            var reloaded = await ExampleStore.LoadAsync(null, path, Validator, ct);
            var picked = reloaded.Select("Count cancelled studies for each modality code");
            Assert.Equal("user", Assert.Single(picked).Source);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Examples_go_after_the_schema_and_before_the_question()
    {
        var llm = new FakeChatClient("```sql\nSELECT COUNT(*) FROM lens.RPT_DTL\n```");
        var pipeline = new SqlLensPipeline(llm, new StaticSchemaProvider("lens.RPT_DTL"), new ScriptDomSqlValidator(), examples: Store());

        await pipeline.AskAsync("How many final reports were signed last week?", TestContext.Current.CancellationToken);

        var user = llm.Requests[0][1].Text;
        int schema = user.IndexOf("Schema:", StringComparison.Ordinal);
        int shot = user.IndexOf("Verified queries", StringComparison.Ordinal);
        int question = user.IndexOf("Question: How many final reports were signed last week?", StringComparison.Ordinal);
        Assert.True(schema >= 0 && schema < shot && shot < question, user);
        Assert.Contains("RPT_STAT IN ('F', 'A')", user);
        Assert.Equal(PromptBuilderSystemPrompt, llm.Requests[0][0].Text); // system prompt unchanged: cache-friendly
    }

    private static string PromptBuilderSystemPrompt => Prompting.PromptBuilder.SystemPrompt;
}
