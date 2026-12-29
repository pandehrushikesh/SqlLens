using System.Text.Json;
using System.Text.Json.Serialization;

namespace SqlLens.Core.Catalog;

/// <summary>What the model may see about the data (from the project's privacy model).</summary>
public enum ExposureLevel
{
    /// <summary>Schema only.</summary>
    L0 = 0,
    /// <summary>Schema plus distinct values of low-cardinality, non-sensitive columns and small lookup tables.</summary>
    L1 = 1
}

public sealed record ColumnInfo(
    string Name,
    string SqlType,
    bool IsNullable,
    bool IsPrimaryKey,
    string? References,                 // referenced table name, if a foreign key
    string? Description,
    IReadOnlyList<string>? Values);     // L1 only: distinct values, most common first

public sealed record TableInfo(
    string Name,
    string? Description,
    IReadOnlyList<string> Aliases,
    IReadOnlyList<ColumnInfo> Columns,
    IReadOnlyList<IReadOnlyList<string>>? LookupRows)  // L1 only: all rows of a small lookup table
{
    public bool IsLookup => LookupRows is { Count: > 0 };
}

/// <summary>
/// Everything SqlLens knows about the exposed schema. Built from the database's 'lens' schema,
/// so sensitive tables and columns are never in it. Serializable, so a snapshot can be used in tests.
/// </summary>
public sealed record SchemaCatalog(string SchemaName, ExposureLevel Exposure, IReadOnlyList<TableInfo> Tables)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    public TableInfo? Find(string table) =>
        Tables.FirstOrDefault(t => string.Equals(t.Name, table, StringComparison.OrdinalIgnoreCase));

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static SchemaCatalog FromJson(string json) =>
        JsonSerializer.Deserialize<SchemaCatalog>(json, Json) ?? throw new InvalidDataException("Empty catalog JSON.");

    /// <summary>Returns a copy with L1 data removed, for exposure level L0.</summary>
    public SchemaCatalog WithExposure(ExposureLevel level) => level == ExposureLevel.L1 ? this with { Exposure = level } :
        this with
        {
            Exposure = level,
            Tables = Tables.Select(t => t with { LookupRows = null, Columns = t.Columns.Select(c => c with { Values = null }).ToList() }).ToList()
        };
}
