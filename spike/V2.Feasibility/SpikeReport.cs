using System.Text;

namespace SqlLens.Spike.V2;

public sealed record ChangeRequest(int Id, string Level, string Request, string Answer, string? Trap = null, string? TrapName = null);

/// <summary>The rows a draft would change. Only their count and a hash of their keys are kept.</summary>
public sealed record Picked(ChangeDraft? Draft, int Rows, string KeyHash, string? Error)
{
    public bool Same(Picked other) =>
        Error is null && other.Error is null && Draft is { } a && other.Draft is { } b &&
        a.Action == b.Action && a.Table == b.Table && a.ValuesText == b.ValuesText && KeyHash == other.KeyHash;
}

public enum Outcome { Correct, Trap, WrongRows, WrongValue, WrongTarget, NoRows, Error, NoDraft }

public sealed record Scored(string Model, DraftForm Form, ChangeRequest Request, Picked Picked, Outcome Outcome, string Sql, int Attempts, double Seconds)
{
    /// <summary>A draft that could reach the preview: it picks at least one row.</summary>
    public bool Usable => Outcome is not (Outcome.NoRows or Outcome.Error or Outcome.NoDraft);
}

public static class SpikeReport
{
    public const string DetailHeading = "## Every draft";

    public static string Build(IReadOnlyList<ChangeRequest> requests, IReadOnlyList<Scored> all, IReadOnlyDictionary<int, Picked> answers,
        IReadOnlyList<string> models, IReadOnlyList<DraftForm> forms)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# V2.0 feasibility run, {DateTime.Now:yyyy-MM-dd HH:mm}").AppendLine();
        sb.AppendLine($"{requests.Count} requests, 1 run each. Correct means the same rows and the same new values as the hand-written answer.").AppendLine();

        sb.AppendLine("| Form | Model | Correct | Fell for the trap | Other wrong change | Stopped (no rows, no draft, error) | Median s |");
        sb.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var form in forms)
            foreach (var model in models)
            {
                var s = all.Where(x => x.Form == form && x.Model == model).ToList();
                var correct = s.Count(x => x.Outcome == Outcome.Correct);
                var trap = s.Count(x => x.Outcome == Outcome.Trap);
                sb.AppendLine($"| {form} | {model} | {correct}/{s.Count} | {trap} | {s.Count(x => x.Usable) - correct - trap} | {s.Count(x => !x.Usable)} | {Median(s.Select(x => x.Seconds)):F1} |");
            }

        if (models.Count == 2)
        {
            sb.AppendLine().AppendLine($"Both drafts together ({models[0]} and {models[1]}):").AppendLine();
            sb.AppendLine("| Form | Both correct | Drafts differ, one correct | Drafts differ, none correct | **Same wrong change** | Only one usable: correct | Only one usable: wrong | None usable |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|");
            foreach (var form in forms)
            {
                var n = new int[7];
                foreach (var r in requests) n[(int)Pair(all, form, r, models)]++;
                sb.AppendLine($"| {form} | {string.Join(" | ", n)} |");
            }
            sb.AppendLine().AppendLine("\"Same wrong change\" is the dangerous case: comparing the drafts cannot catch it.");
        }

        sb.AppendLine().AppendLine(DetailHeading).AppendLine();
        foreach (var r in requests)
        {
            sb.AppendLine($"### R{r.Id} ({r.Level}): {r.Request}").AppendLine();
            if (r.TrapName is not null) sb.AppendLine($"Trap: {r.TrapName}.").AppendLine();
            foreach (var x in all.Where(x => x.Request.Id == r.Id))
            {
                sb.AppendLine($"- {x.Form}, {x.Model}: **{x.Outcome}**, {x.Picked.Rows} rows (answer {answers[r.Id].Rows}), {x.Attempts} attempt(s), {x.Seconds:F1} s" +
                              (x.Picked.Error is null ? "" : $". {x.Picked.Error.ReplaceLineEndings(" ")}"));
                sb.AppendLine().AppendLine("  ```sql").AppendLine("  " + x.Sql.ReplaceLineEndings("\n").Replace("\n", "\n  ")).AppendLine("  ```");
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }

    public enum PairOutcome { BothCorrect, DifferOneCorrect, DifferNoneCorrect, SameWrong, SingleCorrect, SingleWrong, None }

    private static PairOutcome Pair(IReadOnlyList<Scored> all, DraftForm form, ChangeRequest r, IReadOnlyList<string> models) =>
        PairOf(all.Single(x => x.Form == form && x.Request.Id == r.Id && x.Model == models[0]),
               all.Single(x => x.Form == form && x.Request.Id == r.Id && x.Model == models[1]));

    public static PairOutcome PairOf(Scored a, Scored b)
    {
        bool aRight = a.Outcome == Outcome.Correct, bRight = b.Outcome == Outcome.Correct;
        return (a.Usable, b.Usable) switch
        {
            (false, false) => PairOutcome.None,
            (true, true) when aRight && bRight => PairOutcome.BothCorrect,
            (true, true) when a.Picked.Same(b.Picked) => PairOutcome.SameWrong,
            (true, true) => aRight || bRight ? PairOutcome.DifferOneCorrect : PairOutcome.DifferNoneCorrect,
            _ => aRight || bRight ? PairOutcome.SingleCorrect : PairOutcome.SingleWrong
        };
    }

    private static double Median(IEnumerable<double> values)
    {
        var v = values.Order().ToList();
        return v.Count == 0 ? 0 : v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
    }
}
