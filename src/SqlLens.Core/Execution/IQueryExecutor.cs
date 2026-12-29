namespace SqlLens.Core.Execution;

/// <summary>
/// Runs an already validated SELECT for the person asking. The result goes to the person only:
/// nothing here is ever passed back to the model (no rows, no error text).
/// </summary>
public interface IQueryExecutor
{
    Task<QueryResult> ExecuteAsync(string sql, CancellationToken ct = default);
}

public sealed record QueryResult(
    IReadOnlyList<string> Columns,
    IReadOnlyList<object?[]> Rows,
    bool Truncated,
    TimeSpan Elapsed,
    string? Error = null,
    int? ErrorNumber = null)
{
    public bool Succeeded => Error is null;
}
