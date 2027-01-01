using SqlLens.Core.Glossary;
using SqlLens.Core.Schema;

namespace SqlLens.Core.Catalog;

/// <summary>
/// Retrieval-backed schema provider: renders only the tables relevant to the question,
/// including the tables that matched glossary rules refer to.
/// </summary>
public sealed class CatalogSchemaProvider(SchemaCatalog catalog, int maxTables = TableRetriever.DefaultMaxTables, IGlossary? glossary = null) : ISchemaProvider
{
    public Task<string> GetSchemaContextAsync(string question, CancellationToken cancellationToken = default)
    {
        var required = glossary?.Select(question).SelectMany(e => e.Tables);
        return Task.FromResult(SchemaRenderer.Render(catalog, TableRetriever.Select(catalog, question, maxTables, required), question));
    }
}
