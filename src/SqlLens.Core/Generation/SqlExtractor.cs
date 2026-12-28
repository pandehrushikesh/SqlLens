using System.Text.RegularExpressions;

namespace SqlLens.Core.Generation;

/// <summary>Pulls the SQL out of a model reply: strips any thinking block and code fences.</summary>
public static partial class SqlExtractor
{
    [GeneratedRegex(@"<think>.*?</think>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ThinkBlock();

    [GeneratedRegex(@"```(?:sql|tsql|t-sql)?\s*(.*?)```", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex CodeFence();

    public static string Extract(string modelText)
    {
        var text = ThinkBlock().Replace(modelText ?? "", "");
        var match = CodeFence().Match(text);
        return (match.Success ? match.Groups[1].Value : text).Trim();
    }
}
