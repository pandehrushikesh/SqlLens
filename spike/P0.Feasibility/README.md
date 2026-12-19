# P0 feasibility spike

Throwaway harness that answers one question: can a small local model on this laptop write correct T-SQL fast enough to be useful?

## Before you run

1. Ollama is running (`ollama list` works).
2. The three models are pulled: `qwen2.5-coder:3b`, `qwen2.5-coder:7b`, `qwen3:4b`.
3. .NET 10 SDK installed (`dotnet --version` shows 10.x).
4. Close heavy apps (browsers with many tabs, Teams). RAM pressure skews the numbers.
5. Plug the laptop in. Battery power throttles the CPU.

## Run

From the repo root:

```powershell
# Quick smoke test: one model, two questions (a minute or two)
dotnet run -c Release --project spike/P0.Feasibility -- --models qwen2.5-coder:3b --limit 2

# Full run: all three models, 10 questions each (expect roughly 15 to 40 minutes)
dotnet run -c Release --project spike/P0.Feasibility
```

Options: `--models a,b,c`, `--runs N` (repeat the question set), `--num-ctx 4096`, `--limit N` (first N questions), `--prompt 1|2` (prompt version, default 2), `--schema-first` (let Ollama cache the schema prefix), `--ollama http://localhost:11434`, `--out results`.

## What it measures

- **Cold load:** each model is unloaded first, so the first call includes loading from disk.
- **RAM:** what Ollama reports for the loaded model, plus the growth in Ollama's process working set.
- **Latency:** median and worst wall-clock time per question, excluding the first (cold) call. One run of 10 questions already gives 10 samples, so `--runs 1` is the default.
- **Prompt caching:** the question is placed *before* the schema, so Ollama can't reuse a cached schema prefix. That matches the real pipeline, where the schema slice changes per question.
- **Validity:** each answer is parsed with ScriptDom (`TSql160Parser`): does it parse, is it a single SELECT with no `INTO`, does it reference unknown tables. "Suspect columns" is a soft hint and can flag false positives.

## After the run

Open `results/p0-<timestamp>.md`. For each answer, tick **Correct** by comparing with the reference answers at the bottom. A different but equivalent query counts as correct. Then fill in the Correct column in the summary table and commit the report.
