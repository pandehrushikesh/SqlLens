using System.Text.Json;
using SqlLens.Core.Audit;
using Xunit;

namespace SqlLens.Core.Tests;

public class AuditTests
{
    [Fact]
    public void String_literals_are_redacted_but_structure_stays()
    {
        var sql = "SELECT TOP (10) p.PT_ID FROM lens.PT_MSTR p WHERE p.LAST_NM = N'Smith' AND p.CITY = 'Pune' AND p.AGE > 40";
        var redacted = SqlRedactor.RedactLiterals(sql);
        Assert.DoesNotContain("Smith", redacted);
        Assert.DoesNotContain("Pune", redacted);
        Assert.Contains("p.LAST_NM = '?' AND p.CITY = '?' AND p.AGE > 40", redacted);
        Assert.Contains("TOP (10)", redacted);
    }

    [Fact]
    public async Task Entry_holds_counts_and_a_hash_never_the_question()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sqllens-audit-{Guid.NewGuid():N}.jsonl");
        try
        {
            var question = "Show studies for patient Jane Doe";
            var entry = AuditEntry.ForQuestion("m", question, 2, true, "SELECT 1 WHERE 'Jane Doe' = 'x'")
                with { Executed = true, RowCount = 3 };
            await new AuditLog(path).WriteAsync(entry, TestContext.Current.CancellationToken);

            var line = (await File.ReadAllLinesAsync(path, TestContext.Current.CancellationToken)).Single();
            Assert.DoesNotContain("Jane", line);
            using var doc = JsonDocument.Parse(line);
            Assert.Equal(3, doc.RootElement.GetProperty("rowCount").GetInt32());
            Assert.Equal(64, doc.RootElement.GetProperty("questionSha256").GetString()!.Length);
            Assert.Equal(question.Length, doc.RootElement.GetProperty("questionLength").GetInt32());
        }
        finally { File.Delete(path); }
    }
}
