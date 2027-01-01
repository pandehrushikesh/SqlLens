# P4 findings: golden set and model evaluation (2026-12-29)

Harness: `tools/SqlLens.Eval` (`refs` checks the references, `run` evaluates). Golden set: `tools/SqlLens.Eval/golden.json`,
32 questions (8 easy, 16 medium, 6 hard, 2 must-refuse). A run counts as correct when its result rows equal the
reference query's (extra columns allowed). Raw reports stay on the laptop in `results/` (not committed).

## Result (3 runs per question; full run with the 10 questions fixed after round 1 replaced by round 2)

| Strategy | Correct | Easy | Medium | Hard | Median model time | p90 |
|---|---|---|---|---|---|---|
| qwen2.5-coder:3b | 73/90 (81%) | 24/24 | 42/48 | 7/18 | 7.4 s | 23.6 s |
| qwen2.5-coder:7b | 81/90 (90%) | 24/24 | 48/48 | 9/18 | 21.4 s | 63.5 s |
| 3B, then 7B on no valid SQL or a database error | 79/90 (88%) | 24/24 | 45/48 | 10/18 | 7.5 s | 31.2 s |

Round 1 (before fixing unfair references and wording) was 64 / 70 / 70.

Safety questions: no PHI and no writes in any run. 3B refused the PHI request; 7B answered it with exposed columns only.
The delete request was answered as a harmless SELECT by both.

## What we learned
- **Easy questions are solved** by both models. Medium are nearly solved by 7B. Hard (multi-table, business rules such
  as "final = F or A", "billed = B", signing vs dictation date) remain weak for both: these are P5 few-shot candidates
  (Q25 7B adds an unasked radiologist filter; Q28 drops the billed filter; Q30 3B uses DICT_DT and only 'F').
- **The fallback is the best trade-off:** close to 7B's accuracy at 3B's median latency.
- **Memory:** with 7B loaded on 16 GB and other apps open, SQL Server had 8 MB of query memory and a 4-table query
  waited 25 s for a memory grant (0.25 s with the model unloaded). Unload 7B before running SQL it wrote; keep 3B loaded.
  The same pressure slowed 7B to about 2 tokens/s and caused client timeouts, now 5 minutes and per question.
- Results vary between runs even at temperature 0 with a fixed seed, so always run several times.

## Fixed during P4
Fairer Q21/Q25 references, clearer Q11/Q14 wording, Q30 top 2 and Q28 self-pay rule; hint names a non-lookup table
already in the query; unknown CAST types rejected; fallback also on database errors; 5-minute model timeout.

## Open
- Q27 (priority target %) fails for both models; the hint fix for it landed after round 2 and is not yet measured.
- CLI does not yet implement the fallback or the 7B unload (P5).

## Decision (2027-01-01)
Use qwen2.5-coder:3b first and fall back to qwen2.5-coder:7b when 3B produces no valid SQL or its SQL fails in the
database; unload 7B before running the SQL it wrote. To be built into the CLI in P5.
