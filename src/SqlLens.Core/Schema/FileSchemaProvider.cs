namespace SqlLens.Core.Schema;

/// <summary>Returns the whole DDL file for every question. Fine for the 5-table dev schema only.</summary>
public sealed class FileSchemaProvider(string path) : ISchemaProvider
{
    private string? _cached;

    public async Task<string> GetSchemaContextAsync(string question, CancellationToken cancellationToken = default) =>
        _cached ??= await File.ReadAllTextAsync(path, cancellationToken);
}
