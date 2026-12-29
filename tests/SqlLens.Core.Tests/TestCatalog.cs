using SqlLens.Core.Catalog;

namespace SqlLens.Core.Tests;

/// <summary>A hand-built subset of the lens catalog, mirroring the P1 dev database.</summary>
internal static class TestCatalog
{
    private static ColumnInfo C(string name, string type, bool pk = false, string? refs = null, string? desc = null, params string[] values) =>
        new(name, type, false, pk, refs, desc, values.Length > 0 ? values : null);

    public static SchemaCatalog Build() => new("lens", ExposureLevel.L1,
    [
        new TableInfo("STDY_HDR", "Imaging study (exam), one per ordered procedure",
            ["study", "studies", "exam", "exams", "scan", "scans", "imaging", "performed", "done"],
            [
                C("STDY_ID", "int", pk: true), C("ORD_DTL_ID", "int", refs: "ORD_DTL"), C("PT_ID", "int", refs: "PT_MSTR"),
                C("MOD_CD", "varchar(4)", refs: "MOD_LKP", values: ["XR", "CT", "US", "MR", "MG", "FL", "NM"]),
                C("STDY_DT", "datetime", desc: "Scheduled or performed date/time"),
                C("STDY_STAT", "char(1)", refs: "STAT_LKP", values: ["C", "S", "X", "A", "I"])
            ], null),
        new TableInfo("ORD_DTL", "Order line: one ordered procedure; links orders to studies", ["order", "line", "lines"],
            [C("ORD_DTL_ID", "int", pk: true), C("ORD_ID", "int", refs: "ORD_HDR")], null),
        new TableInfo("ORD_HDR", "Imaging order placed by a referring physician",
            ["order", "orders", "ordered", "requested", "referral", "referred", "cancelled", "diagnosis"],
            [C("ORD_ID", "int", pk: true), C("REF_PHYS_ID", "int", refs: "REF_PHYS", desc: "Referring (ordering) physician"),
             C("ORD_STAT", "char(1)", desc: "O=open, F=fulfilled, X=cancelled", values: ["F", "O", "X"])], null),
        new TableInfo("REF_PHYS", "Physicians: referring doctors and radiologists (RAD_YN = Y)",
            ["physician", "physicians", "doctor", "doctors", "referring", "referrer", "radiologist", "radiologists"],
            [C("PHYS_ID", "int", pk: true), C("PHYS_NM", "nvarchar(100)"), C("RAD_YN", "char(1)", desc: "Y = radiologist", values: ["N", "Y"])], null),
        new TableInfo("RPT_DTL", "Radiology report for a study",
            ["report", "reports", "reported", "read", "reads", "signed", "turnaround", "tat", "dictated", "preliminary", "final"],
            [C("RPT_ID", "int", pk: true), C("STDY_ID", "int", refs: "STDY_HDR"), C("RAD_ID", "int", refs: "REF_PHYS"),
             C("RPT_STAT", "char(1)", desc: "P=preliminary, F=final, A=addended", values: ["F", "P", "A"]), C("TAT_MIN", "int")], null),
        new TableInfo("MOD_LKP", null, ["modality", "modalities"],
            [C("MOD_CD", "varchar(4)", pk: true), C("MOD_DESC", "nvarchar(50)")],
            [["CT", "Computed Tomography", "Y"], ["MR", "Magnetic Resonance", "Y"], ["US", "Ultrasound", "Y"], ["XR", "Radiography", "Y"]]),
        new TableInfo("STAT_LKP", null, ["status"],
            [C("STAT_CD", "char(1)", pk: true), C("STAT_DESC", "nvarchar(30)")],
            [["S", "Scheduled", "OPEN"], ["C", "Completed", "DONE"], ["X", "Cancelled", "CANCELLED"]]),
        new TableInfo("SER_HDR", "Image series within a study", ["series", "images", "image"],
            [C("SER_ID", "int", pk: true), C("STDY_ID", "int", refs: "STDY_HDR"), C("IMG_CNT", "int")], null),
        new TableInfo("CHG_HDR", "Charge for a study", ["charge", "charges", "billing", "billed", "revenue", "amount"],
            [C("CHG_ID", "int", pk: true), C("STDY_ID", "int", refs: "STDY_HDR"), C("CHG_AMT", "decimal(10,2)")], null),
        new TableInfo("PT_MSTR", "Patient master (identifying columns are not exposed)", ["patient", "patients", "sex", "gender"],
            [C("PT_ID", "int", pk: true), C("PT_SEX", "char(1)", values: ["F", "M", "U"])], null)
    ]);
}
