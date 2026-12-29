using SqlLens.Core.Schema;

namespace SqlLens.Core.Catalog;

/// <summary>Retrieval-backed schema provider: renders only the tables relevant to the question.</summary>
public sealed class CatalogSchemaProvider(SchemaCatalog catalog, int maxTables = TableRetriever.DefaultMaxTables) : ISchemaProvider
{
    public Task<string> GetSchemaContextAsync(string question, CancellationToken cancellationToken = default) =>
        Task.FromResult(SchemaRenderer.Render(catalog, TableRetriever.Select(catalog, question, maxTables), question));
}
