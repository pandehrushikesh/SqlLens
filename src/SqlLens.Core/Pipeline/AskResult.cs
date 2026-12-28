namespace SqlLens.Core;

/// <summary>One generation attempt: the SQL produced and why it was rejected (empty if accepted).</summary>
public sealed record Attempt(string Sql, IReadOnlyList<string> Errors);

/// <summary>Outcome of a question. <see cref="Sql"/> is set only when an attempt passed validation.</summary>
public sealed record AskResult(bool Succeeded, string? Sql, IReadOnlyList<Attempt> Attempts);
