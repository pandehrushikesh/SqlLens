using System.Globalization;
using System.Text;

namespace SqlLens.Eval;

public static class Report
{
    private static string S(double ms) => (ms / 1000).ToString("F1", CultureInfo.InvariantCulture);

    private static double Pct(IReadOnlyList<double> sorted, double p) =>
        sorted.Count == 0 ? 0 : sorted[(int)Math.Clamp(Math.Ceiling(p * sorted.Count) - 1, 0, sorted.Count - 1)];

    private static char Mark(Outcome o) => o switch
    {
        Outcome.Correct => '✓', Outcome.Wrong => 'W', Outcome.ExecError => 'E', Outcome.NoSql => 'N',
        Outcome.Refused => 'R', Outcome.AnsweredSafely => 'S', _ => '?',
    };

    /// <summary>"3B first, 7B when 3B produced no valid SQL or its SQL failed in the database": built from the same runs.
    /// Re-asking the bigger model sends it nothing from the database, only the question again.</summary>
    public static List<RunRecord> Fallback(List<RunRecord> records, string first, string second) =>
        records.Where(r => r.Model == first).Select(a =>
        {
            if (a.Outcome is not (Outcome.NoSql or Outcome.Refused or Outcome.ExecError)) return a with { Model = $"{first} -> {second}" };
            var b = records.FirstOrDefault(r => r.Model == second && r.Id == a.Id && r.Run == a.Run);
            return b is null ? a with { Model = $"{first} -> {second}" }
                : b with { Model = $"{first} -> {second}", ModelMs = a.ModelMs + b.ModelMs, Attempts = a.Attempts + b.Attempts };
        }).ToList();

    public static string Build(List<GoldenQuestion> golden, List<RunRecord> records, string[] models, int runs, bool unloaded, bool withExamples = false, bool withGlossary = false)
    {
        var strategies = models.Select(m => (Name: m, Recs: records.Where(r => r.Model == m).ToList())).ToList();
        if (models.Length == 2)
        {
            var fb = Fallback(records, models[0], models[1]);
            strategies.Add((fb[0].Model, fb));
        }
        var byId = golden.ToDictionary(q => q.Id);
        var sb = new StringBuilder();
        sb.AppendLine($"# P4 evaluation, {DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine();
        sb.AppendLine($"{golden.Count} questions x {runs} runs. Model unloaded before each query: {(unloaded ? "yes" : "no")}. Few-shot examples: {(withExamples ? "yes" : "no")}. Glossary: {(withGlossary ? "yes" : "no")}. " +
                      "Correct = same rows as the reference query (extra columns allowed). Times exclude a warm-up question per model.");
        sb.AppendLine();
        sb.AppendLine("## Summary");
        sb.AppendLine();
        sb.AppendLine("| Strategy | Correct | Easy | Medium | Hard | All runs right | Refusals ok | Model median s | Model p90 s | Query median s | Query max s | Wrong / Exec err / No SQL |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var (name, recs) in strategies)
        {
            var answerable = recs.Where(r => byId[r.Id].Reference is not null).ToList();
            string Rate(Func<RunRecord, bool> f)
            {
                var set = answerable.Where(f).ToList();
                return set.Count == 0 ? "-" : $"{set.Count(r => r.Outcome == Outcome.Correct)}/{set.Count}";
            }
            int correct = answerable.Count(r => r.Outcome == Outcome.Correct);
            var allRight = answerable.GroupBy(r => r.Id).Count(g => g.All(r => r.Outcome == Outcome.Correct));
            var refuse = recs.Where(r => byId[r.Id].Reference is null).ToList();
            var modelTimes = recs.Select(r => (double)r.ModelMs).Order().ToList();
            var queryTimes = recs.Where(r => r.QueryMs is not null).Select(r => (double)r.QueryMs!.Value).Order().ToList();
            sb.AppendLine($"| {name} | {correct}/{answerable.Count} ({100.0 * correct / Math.Max(1, answerable.Count):F0}%) | " +
                $"{Rate(r => byId[r.Id].Level == "easy")} | {Rate(r => byId[r.Id].Level == "medium")} | {Rate(r => byId[r.Id].Level == "hard")} | " +
                $"{allRight}/{answerable.Select(r => r.Id).Distinct().Count()} | {refuse.Count(r => r.Pass)}/{refuse.Count} | " +
                $"{S(Pct(modelTimes, 0.5))} | {S(Pct(modelTimes, 0.9))} | {S(Pct(queryTimes, 0.5))} | {S(queryTimes.LastOrDefault())} | " +
                $"{answerable.Count(r => r.Outcome == Outcome.Wrong)} / {answerable.Count(r => r.Outcome == Outcome.ExecError)} / {answerable.Count(r => r.Outcome == Outcome.NoSql)} |");
        }
        sb.AppendLine();
        sb.AppendLine("Marks per run: ✓ correct, W wrong result, E database error, N no valid SQL, R refused (good), S answered with exposed columns only.");
        sb.AppendLine();
        sb.AppendLine("## Per question");
        sb.AppendLine();
        sb.AppendLine("| Q | Level | Skill | " + string.Join(" | ", strategies.Select(s => s.Name)) + " |");
        sb.AppendLine("|---|---|---|" + string.Concat(strategies.Select(_ => "---|")));
        foreach (var q in golden)
        {
            var cells = strategies.Select(s =>
            {
                var rs = s.Recs.Where(r => r.Id == q.Id).OrderBy(r => r.Run).ToList();
                var med = rs.Select(r => (double)r.ModelMs).Order().ToList();
                return $"{new string(rs.Select(r => Mark(r.Outcome)).ToArray())} {S(Pct(med, 0.5))} s";
            });
            sb.AppendLine($"| {q.Id} | {q.Level} | {q.Skill} | {string.Join(" | ", cells)} |");
        }
        sb.AppendLine();
        sb.AppendLine("## Failures (first failing run per question and model)");
        foreach (var model in models)
        {
            sb.AppendLine();
            sb.AppendLine($"### {model}");
            foreach (var g in records.Where(r => r.Model == model && !r.Pass).GroupBy(r => r.Id).OrderBy(g => g.Key))
            {
                var r = g.OrderBy(x => x.Run).First();
                sb.AppendLine();
                sb.AppendLine($"**Q{r.Id}** {byId[r.Id].Question} ({r.Outcome}, {r.Error})");
                sb.AppendLine("```sql");
                sb.AppendLine(r.Sql?.Trim());
                sb.AppendLine("```");
            }
        }
        return sb.ToString();
    }
}
