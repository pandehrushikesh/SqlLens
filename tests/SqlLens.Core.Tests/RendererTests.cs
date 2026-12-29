using SqlLens.Core.Catalog;
using Xunit;

namespace SqlLens.Core.Tests;

public class RendererTests
{
    private static readonly SchemaCatalog Catalog = TestCatalog.Build();

    [Fact]
    public void Renders_schema_qualified_compact_columns_with_values_and_keys()
    {
        var text = SchemaRenderer.Render(Catalog, [Catalog.Find("STDY_HDR")!]);
        Assert.StartsWith("lens.STDY_HDR", text);
        Assert.Contains("STDY_ID int PK", text);
        Assert.Contains("MOD_CD varchar(4) -> MOD_LKP values: XR, CT, US", text);
        Assert.Contains("-- Scheduled or performed date/time", text);
    }

    [Fact]
    public void Lookup_tables_render_rows_instead_of_values()
    {
        var text = SchemaRenderer.Render(Catalog, [Catalog.Find("MOD_LKP")!]);
        Assert.Contains("rows: CT | Computed Tomography | Y; MR | Magnetic Resonance | Y", text);
    }

    [Fact]
    public void L0_exposure_removes_all_data_values()
    {
        var l0 = Catalog.WithExposure(ExposureLevel.L0);
        var text = SchemaRenderer.Render(l0, l0.Tables);
        Assert.DoesNotContain("values:", text);
        Assert.DoesNotContain("rows:", text);
        Assert.DoesNotContain("Computed Tomography", text);
        Assert.Contains("lens.MOD_LKP", text);
    }

    [Fact]
    public void Catalog_round_trips_through_json()
    {
        var back = SchemaCatalog.FromJson(Catalog.ToJson());
        Assert.Equal(SchemaRenderer.Render(Catalog, Catalog.Tables), SchemaRenderer.Render(back, back.Tables));
    }
}
