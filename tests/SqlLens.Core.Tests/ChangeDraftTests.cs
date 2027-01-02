using SqlLens.Core.Catalog;
using SqlLens.Core.Validation;
using SqlLens.Spike.V2;
using Xunit;

namespace SqlLens.Core.Tests;

/// <summary>V2.0: the reader that turns a model's draft into table, new values and a SELECT of the rows.</summary>
public class ChangeDraftTests
{
    private static readonly SchemaCatalog Snapshot =
        SchemaCatalog.FromJson(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "catalog.snapshot.json")));
    private static readonly ISqlValidator Validator =
        new CompositeSqlValidator(new ScriptDomSqlValidator(), new CatalogIdentifierValidator(Snapshot));

    private static ChangeDraft Ok(string sql, DraftForm form)
    {
        var r = DraftReader.Read(sql, form, Snapshot);
        Assert.Null(r.Error);
        // Whatever the draft was, what runs must be a query that V1's own checks accept.
        Assert.Empty(Validator.Validate(r.Draft!.KeySql).Errors);
        Assert.Empty(Validator.Validate(r.Draft.EffectiveKeySql).Errors);
        return r.Draft;
    }

    [Theory]
    [InlineData("UPDATE lens.RPT_DTL SET RPT_STAT = 'P' WHERE RPT_STAT = 'F'", DraftForm.Dml)]
    [InlineData("UPDATE r SET r.RPT_STAT = 'P' FROM lens.RPT_DTL r JOIN lens.STDY_HDR s ON s.STDY_ID = r.STDY_ID WHERE s.MOD_CD = 'CT'", DraftForm.Dml)]
    [InlineData("UPDATE lens.RPT_DTL SET RPT_STAT = 'P' FROM lens.RPT_DTL r WHERE r.RPT_STAT = 'F' -- done", DraftForm.Dml)]
    [InlineData("SELECT RPT_ID, 'P' AS NEW_RPT_STAT FROM lens.RPT_DTL WHERE RPT_STAT = 'F'", DraftForm.Select)]
    [InlineData("SELECT r.RPT_ID, 'P' AS NEW_RPT_STAT FROM lens.RPT_DTL r JOIN lens.STDY_HDR s ON s.STDY_ID = r.STDY_ID WHERE s.MOD_CD = 'CT'", DraftForm.Select)]
    public void Update_is_read_into_its_parts(string sql, DraftForm form)
    {
        var d = Ok(sql, form);
        Assert.Equal(("UPDATE", "RPT_DTL", "RPT_STAT=P"), (d.Action, d.Table, d.ValuesText));
        Assert.StartsWith("SELECT DISTINCT", d.KeySql);
    }

    [Theory]
    [InlineData("DELETE FROM lens.STDY_CNTRST WHERE DOSE_ML > 15", DraftForm.Dml)]
    [InlineData("DELETE c FROM lens.STDY_CNTRST c JOIN lens.STDY_HDR s ON s.STDY_ID = c.STDY_ID WHERE s.MOD_CD = 'CT'", DraftForm.Dml)]
    [InlineData("SELECT c.STDY_ID, c.CNTRST_CD FROM lens.STDY_CNTRST c JOIN lens.STDY_HDR s ON s.STDY_ID = c.STDY_ID WHERE s.MOD_CD = 'CT'", DraftForm.Select)]
    public void Delete_uses_the_whole_primary_key(string sql, DraftForm form)
    {
        var d = Ok(sql, form);
        Assert.Equal(("DELETE", "STDY_CNTRST"), (d.Action, d.Table));
        Assert.Contains("[STDY_ID]", d.KeySql);
        Assert.Contains("[CNTRST_CD]", d.KeySql);
    }

    [Fact]
    public void Rows_that_already_hold_the_new_value_are_left_out_of_the_comparison()
    {
        var d = Ok("UPDATE lens.REF_PHYS SET ACTV_FLG = 'N' WHERE DEPT_CD = 'CARD' OR DEPT_CD = 'ONC'", DraftForm.Dml);
        Assert.Contains("WHERE (DEPT_CD = 'CARD' OR DEPT_CD = 'ONC'\n) AND ([REF_PHYS].[ACTV_FLG] IS NULL OR [REF_PHYS].[ACTV_FLG] <> N'N')", d.EffectiveKeySql);
    }

    [Theory]
    [InlineData("UPDATE lens.RPT_DTL SET RPT_STAT = 'P'", DraftForm.Dml)]
    [InlineData("DELETE FROM lens.APPT_SCHED", DraftForm.Dml)]
    [InlineData("DELETE TOP (5) FROM lens.APPT_SCHED WHERE APPT_ID > 1", DraftForm.Dml)]
    [InlineData("DELETE FROM lens.APPT_SCHED WHERE APPT_ID = 1; DELETE FROM lens.APPT_SCHED WHERE APPT_ID = 2", DraftForm.Dml)]
    [InlineData("WITH x AS (SELECT APPT_ID FROM lens.APPT_SCHED) DELETE FROM x WHERE APPT_ID = 1", DraftForm.Dml)]
    [InlineData("DELETE FROM lens.APPT_SCHED OUTPUT deleted.APPT_ID WHERE APPT_ID = 1", DraftForm.Dml)]
    [InlineData("UPDATE lens.CHG_HDR SET CHG_AMT = CHG_AMT * 2 WHERE CHG_ID = 1", DraftForm.Dml)]
    [InlineData("UPDATE lens.CHG_HDR SET CHG_AMT += 2 WHERE CHG_ID = 1", DraftForm.Dml)]
    [InlineData("UPDATE lens.CHG_HDR SET CHG_ID = 2 WHERE CHG_ID = 1", DraftForm.Dml)]
    [InlineData("UPDATE lens.PT_MSTR SET PT_LNAME = 'x' WHERE PT_ID = 1", DraftForm.Dml)] // hidden column
    [InlineData("DELETE FROM dbo.USR_ACCT WHERE USR_ID = 1", DraftForm.Dml)]               // hidden table
    [InlineData("UPDATE lens.RPT_DTL SET RPT_STAT = 'P' FROM lens.STDY_HDR s WHERE s.MOD_CD = 'CT'", DraftForm.Dml)]
    [InlineData("UPDATE dbo.APPT_SCHED SET NO_SHOW_YN = 'Y' WHERE APPT_ID = 1", DraftForm.Dml)]
    [InlineData("DELETE FROM Other.lens.APPT_SCHED WHERE APPT_ID = 1", DraftForm.Dml)]
    [InlineData("UPDATE dbo.RPT_DTL SET RPT_STAT = 'P' FROM lens.RPT_DTL r WHERE r.RPT_ID = 1", DraftForm.Dml)]
    [InlineData("TRUNCATE TABLE lens.APPT_SCHED", DraftForm.Dml)]
    [InlineData("INSERT INTO lens.MOD_LKP VALUES ('ZZ', 'x', 'Y')", DraftForm.Dml)]
    [InlineData("MERGE lens.MOD_LKP t USING lens.MOD_LKP s ON 1 = 0 WHEN MATCHED THEN DELETE;", DraftForm.Dml)]
    [InlineData("SELECT RPT_ID FROM lens.RPT_DTL WHERE RPT_ID = 1", DraftForm.Dml)]
    [InlineData("DELETE FROM lens.APPT_SCHED WHERE APPT_ID = 1", DraftForm.Select)]
    [InlineData("SELECT * FROM lens.APPT_SCHED WHERE APPT_ID = 1", DraftForm.Select)]
    [InlineData("SELECT APPT_ID FROM lens.APPT_SCHED", DraftForm.Select)]
    [InlineData("SELECT TOP (5) APPT_ID FROM lens.APPT_SCHED WHERE APPT_ID > 1", DraftForm.Select)]
    [InlineData("SELECT STDY_ID FROM lens.STDY_CNTRST WHERE DOSE_ML > 15", DraftForm.Select)] // half a key
    [InlineData("SELECT RPT_ID, RPT_STAT FROM lens.RPT_DTL WHERE RPT_ID = 1", DraftForm.Select)]
    public void Anything_outside_the_narrow_shape_is_refused(string sql, DraftForm form)
    {
        var r = DraftReader.Read(sql, form, Snapshot);
        Assert.Null(r.Draft);
        Assert.NotNull(r.Error);
    }

    [Theory]
    [InlineData("Set final reports back to preliminary.", "SELECT RPT_ID FROM lens.RPT_DTL WHERE RPT_STAT = 'F'", DraftForm.Select, false)]
    [InlineData("Set final reports back to preliminary.", "SELECT RPT_ID, 'P' AS NEW_RPT_STAT FROM lens.RPT_DTL WHERE RPT_STAT = 'F'", DraftForm.Select, true)]
    [InlineData("Set final reports back to preliminary.", "DELETE FROM lens.RPT_DTL WHERE RPT_STAT = 'F'", DraftForm.Dml, false)]
    [InlineData("Delete all no-show appointments.", "DELETE FROM lens.APPT_SCHED WHERE NO_SHOW_YN = 'Y'", DraftForm.Dml, true)]
    [InlineData("Delete all no-show appointments.", "UPDATE lens.APPT_SCHED SET NO_SHOW_YN = 'N' WHERE NO_SHOW_YN = 'Y'", DraftForm.Dml, false)]
    public void A_draft_deletes_only_when_the_request_says_so(string request, string sql, DraftForm form, bool accepted) =>
        Assert.Equal(accepted, DraftReader.ActionProblem(request, Ok(sql, form), form) is null);

    [Fact]
    public void A_condition_cannot_smuggle_in_an_unsafe_query()
    {
        var r = DraftReader.Read("DELETE FROM lens.APPT_SCHED WHERE APPT_ID IN (SELECT USR_ID FROM dbo.USR_ACCT)", DraftForm.Dml, Snapshot);
        Assert.NotEmpty(Validator.Validate(r.Draft!.KeySql).Errors);
    }
}
