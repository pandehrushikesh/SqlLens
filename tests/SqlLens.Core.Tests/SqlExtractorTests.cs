using SqlLens.Core.Generation;
using Xunit;

namespace SqlLens.Core.Tests;

public class SqlExtractorTests
{
    [Theory]
    [InlineData("```sql\nSELECT 1;\n```", "SELECT 1;")]
    [InlineData("Here you go:\n```tsql\nSELECT 1;\n```\nThanks", "SELECT 1;")]
    [InlineData("```\nSELECT 1;\n```", "SELECT 1;")]
    [InlineData("  SELECT 1;  ", "SELECT 1;")]
    [InlineData("<think>hmm, let me see</think>```sql\nSELECT 1;\n```", "SELECT 1;")]
    public void Extracts_sql(string reply, string expected) => Assert.Equal(expected, SqlExtractor.Extract(reply));
}
