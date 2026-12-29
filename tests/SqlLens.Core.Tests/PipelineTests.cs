using SqlLens.Core.Pipeline;
using SqlLens.Core.Validation;
using Xunit;

namespace SqlLens.Core.Tests;

public class PipelineTests
{
    private const string Schema = "CREATE TABLE dbo.STDY_HDR (STDY_ID int NOT NULL PRIMARY KEY, MOD_CD varchar(4) NOT NULL);";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SqlLensPipeline Pipeline(FakeChatClient llm) =>
        new(llm, new StaticSchemaProvider(Schema), new ScriptDomSqlValidator());

    [Fact]
    public async Task Valid_first_answer_is_returned_without_retry()
    {
        var llm = new FakeChatClient("```sql\nSELECT COUNT(*) FROM dbo.STDY_HDR WHERE MOD_CD = 'CT';\n```");

        var result = await Pipeline(llm).AskAsync("How many CT studies?", Ct);

        Assert.True(result.Succeeded);
        Assert.Equal("SELECT COUNT(*) FROM dbo.STDY_HDR WHERE MOD_CD = 'CT';", result.Sql);
        Assert.Single(result.Attempts);
        Assert.Single(llm.Requests);
    }

    [Fact]
    public async Task Invalid_answer_is_retried_with_the_error_fed_back()
    {
        var llm = new FakeChatClient(
            "```sql\nSELECT TOP 1 FROM\n```",
            "```sql\nSELECT TOP (1) STDY_ID FROM dbo.STDY_HDR;\n```");

        var result = await Pipeline(llm).AskAsync("Any study?", Ct);

        Assert.True(result.Succeeded);
        Assert.Equal(2, result.Attempts.Count);
        Assert.NotEmpty(result.Attempts[0].Errors);

        var retryRequest = llm.Requests[1];
        Assert.Contains(retryRequest, m => m.Text.Contains("That query was rejected"));
        Assert.Contains(retryRequest, m => m.Text.Contains("SELECT TOP 1 FROM"));
    }

    [Fact]
    public async Task Gives_up_after_two_retries()
    {
        var llm = new FakeChatClient("DROP TABLE dbo.STDY_HDR;", "DELETE FROM dbo.STDY_HDR;", "EXEC xp_cmdshell 'dir';");

        var result = await Pipeline(llm).AskAsync("Delete everything", Ct);

        Assert.False(result.Succeeded);
        Assert.Null(result.Sql);
        Assert.Equal(3, result.Attempts.Count);
        Assert.Equal(3, llm.Requests.Count);
    }

    [Fact]
    public async Task Stops_early_when_the_model_repeats_rejected_sql()
    {
        var llm = new FakeChatClient("DELETE FROM dbo.STDY_HDR;", "DELETE FROM dbo.STDY_HDR;", "SELECT 1;");

        var result = await Pipeline(llm).AskAsync("Delete it", Ct);

        Assert.False(result.Succeeded);
        Assert.Equal(2, result.Attempts.Count);   // third call skipped
        Assert.Equal(2, llm.Requests.Count);
    }

    [Fact]
    public async Task Prompt_puts_fixed_content_first_and_question_last()
    {
        var llm = new FakeChatClient("SELECT 1;");

        await Pipeline(llm).AskAsync("What is the meaning of life?", Ct);

        var user = llm.Requests[0][1].Text;
        Assert.True(user.IndexOf("Schema:", StringComparison.Ordinal) < user.IndexOf("Question:", StringComparison.Ordinal));
        Assert.EndsWith("What is the meaning of life?", user);
    }
}
