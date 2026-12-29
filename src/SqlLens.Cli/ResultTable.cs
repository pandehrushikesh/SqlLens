using System.Globalization;
using SqlLens.Core.Execution;

/// <summary>Prints query results as a plain text table on the console.</summary>
internal static class ResultTable
{
    private const int MaxWidth = 40;

    public static void Print(QueryResult result)
    {
        var cells = result.Rows.Select(r => r.Select(Format).ToArray()).ToList();
        var widths = result.Columns.Select((c, i) =>
            Math.Min(MaxWidth, Math.Max(c.Length, cells.Count == 0 ? 0 : cells.Max(r => r[i].Length)))).ToArray();

        string Line(IReadOnlyList<string> values) =>
            string.Join(" | ", values.Select((v, i) => Fit(v, widths[i]).PadRight(widths[i])));

        Console.WriteLine(Line(result.Columns));
        Console.WriteLine(string.Join("-+-", widths.Select(w => new string('-', w))));
        foreach (var row in cells) Console.WriteLine(Line(row));
    }

    private static string Fit(string s, int width) => s.Length <= width ? s : s[..(width - 1)] + "~";

    private static string Format(object? v) => v switch
    {
        null => "NULL",
        DateTime d => d.TimeOfDay == TimeSpan.Zero ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : d.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString() ?? "",
    };
}
