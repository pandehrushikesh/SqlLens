using SqlLens.Core.Evaluation;
using Xunit;

namespace SqlLens.Core.Tests;

public class ResultComparerTests
{
    private static List<object?[]> Rows(params object?[][] rows) => rows.ToList();

    [Fact]
    public void Same_rows_in_any_order_match() =>
        Assert.True(ResultComparer.Matches(Rows(["MR", 5], ["CT", 7]), Rows(["CT", 7], ["MR", 5]), ordered: false));

    [Fact]
    public void Order_matters_when_asked() =>
        Assert.False(ResultComparer.Matches(Rows(["MR", 5], ["CT", 7]), Rows(["CT", 7], ["MR", 5]), ordered: true));

    [Fact]
    public void Extra_columns_and_column_order_are_allowed() =>
        Assert.True(ResultComparer.Matches(Rows([181, 74, "Dr. A"]), Rows(["Dr. A", 181]), ordered: false));

    [Fact]
    public void Rows_must_pair_up_not_just_columns() =>
        Assert.False(ResultComparer.Matches(Rows(["CT", 5], ["MR", 7]), Rows(["CT", 7], ["MR", 5]), ordered: false));

    [Fact]
    public void Counts_must_match_exactly() =>
        Assert.False(ResultComparer.Matches(Rows([869]), Rows([868]), ordered: false));

    [Fact]
    public void Integer_average_matches_decimal_average()
    {
        Assert.True(ResultComparer.Matches(Rows([52]), Rows([52.70m]), ordered: false));
        Assert.True(ResultComparer.Matches(Rows([5.2381]), Rows([5.238095m]), ordered: false));
        Assert.False(ResultComparer.Matches(Rows([5.9]), Rows([5.2m]), ordered: false));
    }

    [Fact]
    public void Missing_column_or_extra_row_fails()
    {
        Assert.False(ResultComparer.Matches(Rows([181]), Rows(["Dr. A", 181]), ordered: false));
        Assert.False(ResultComparer.Matches(Rows(["CT", 7], ["MR", 5]), Rows(["CT", 7]), ordered: false));
    }

    [Fact]
    public void Text_compare_ignores_case_and_trailing_spaces() =>
        Assert.True(ResultComparer.Matches(Rows(["ct  "]), Rows(["CT"]), ordered: false));
}
