using System.Globalization;

namespace SqlLens.Core.Evaluation;

/// <summary>
/// Execution match: the generated result is correct when it has the same number of rows as the
/// reference and every reference column can be matched to a distinct generated column so that the
/// projected rows are equal (as a multiset, or in order when the question asks for an order).
/// Extra generated columns are allowed (e.g. an ID next to a name). Numbers are compared with a small
/// tolerance, and an integer average (SQL Server's AVG of int truncates) matches its decimal value.
/// </summary>
public static class ResultComparer
{
    public readonly record struct Cell(decimal? Num, string? Text)
    {
        public override string ToString() => Num?.ToString(CultureInfo.InvariantCulture) ?? Text ?? "NULL";
    }

    public static Cell Normalize(object? v) => v switch
    {
        null or DBNull => new Cell(null, null),
        byte or short or int or long or decimal or sbyte or ushort or uint or ulong => new Cell(Convert.ToDecimal(v, CultureInfo.InvariantCulture), null),
        double d => double.IsFinite(d) ? new Cell((decimal)d, null) : new Cell(null, d.ToString(CultureInfo.InvariantCulture)),
        float f => new Cell((decimal)f, null),
        bool b => new Cell(b ? 1 : 0, null),
        DateTime dt => new Cell(null, dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)),
        DateOnly d => new Cell(null, d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " 00:00:00"),
        _ => new Cell(null, Convert.ToString(v, CultureInfo.InvariantCulture)?.Trim()),
    };

    public static bool Same(Cell a, Cell b)
    {
        if (a.Num is { } x && b.Num is { } y)
        {
            if (x == y) return true;
            bool xi = x == decimal.Truncate(x), yi = y == decimal.Truncate(y);
            if (xi && yi) return false;                                            // counts must match exactly
            if (Math.Abs(x - y) <= 0.005m + 0.001m * Math.Max(Math.Abs(x), Math.Abs(y))) return true;
            if (xi && (decimal.Truncate(y) == x || decimal.Round(y) == x)) return true; // AVG(int) vs decimal
            if (yi && (decimal.Truncate(x) == y || decimal.Round(x) == y)) return true;
            return false;
        }
        if (a.Num is null && b.Num is null) return string.Equals(a.Text, b.Text, StringComparison.OrdinalIgnoreCase);
        return false;
    }

    private static int Order(Cell a, Cell b)
    {
        if (a.Num is { } x && b.Num is { } y) return x.CompareTo(y);
        if (a.Num is not null) return -1;
        if (b.Num is not null) return 1;
        return string.Compare(a.Text, b.Text, StringComparison.OrdinalIgnoreCase);
    }

    private static int RowOrder(Cell[] a, Cell[] b)
    {
        for (int i = 0; i < a.Length; i++) { int c = Order(a[i], b[i]); if (c != 0) return c; }
        return 0;
    }

    public static bool Matches(IReadOnlyList<object?[]> generated, IReadOnlyList<object?[]> reference, bool ordered)
    {
        if (generated.Count != reference.Count) return false;
        if (reference.Count == 0) return true;

        var gen = generated.Select(r => r.Select(Normalize).ToArray()).ToList();
        var refRows = reference.Select(r => r.Select(Normalize).ToArray()).ToList();
        int gCols = gen[0].Length, rCols = refRows[0].Length;
        if (gCols < rCols) return false;

        // Candidate generated columns for each reference column: same values as a sorted vector.
        Cell[] Column(List<Cell[]> rows, int c) => rows.Select(r => r[c]).ToArray();
        bool SameVector(Cell[] a, Cell[] b)
        {
            var sa = a.ToArray(); var sb = b.ToArray();
            Array.Sort(sa, Order); Array.Sort(sb, Order);
            for (int i = 0; i < sa.Length; i++) if (!Same(sa[i], sb[i])) return false;
            return true;
        }
        var candidates = Enumerable.Range(0, rCols)
            .Select(rc => Enumerable.Range(0, gCols).Where(gc => SameVector(Column(gen, gc), Column(refRows, rc))).ToList())
            .ToList();
        if (candidates.Any(c => c.Count == 0)) return false;

        var assignment = new int[rCols];
        var used = new bool[gCols];
        bool Try(int rc)
        {
            if (rc == rCols) return RowsMatch(gen, refRows, assignment, ordered);
            foreach (var gc in candidates[rc])
            {
                if (used[gc]) continue;
                used[gc] = true; assignment[rc] = gc;
                if (Try(rc + 1)) return true;
                used[gc] = false;
            }
            return false;
        }
        return Try(0);
    }

    private static bool RowsMatch(List<Cell[]> gen, List<Cell[]> refRows, int[] assignment, bool ordered)
    {
        var projected = gen.Select(r => assignment.Select(i => r[i]).ToArray()).ToList();
        var expected = refRows.ToList();
        if (!ordered)
        {
            projected.Sort(RowOrder);
            expected.Sort(RowOrder);
        }
        for (int i = 0; i < expected.Count; i++)
            for (int c = 0; c < assignment.Length; c++)
                if (!Same(projected[i][c], expected[i][c])) return false;
        return true;
    }
}
