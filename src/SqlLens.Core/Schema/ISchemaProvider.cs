namespace SqlLens.Core.Schema;

/// <summary>
/// Supplies the schema text the model sees for a question.
/// This is the retrieval seam: P2 replaces the whole-file provider with one that
/// picks only the relevant tables (and, at exposure level L1, allowed lookup values).
/// </summary>
public interface ISchemaProvider
{
    Task<string> GetSchemaContextAsync(string question, CancellationToken cancellationToken = default);
}
