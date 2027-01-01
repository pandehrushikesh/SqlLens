# P5 findings: CLI host and few-shot examples (2027-01-01)

Built: 3B-then-7B fallback in the CLI (on no valid SQL or a database error; 7B unloaded before its SQL runs),
an example store (13 curated seed examples in `examples/seed-examples.json` plus locally saved verified examples),
and a learning loop (after a run, "Was this answer right?" saves the question and SQL locally).

## Do examples help? (golden set, 2 runs per question, main abf75a7)

| Strategy | Without examples | With examples (all models) |
|---|---|---|
| 3B | 48/60 (80%) | 48/60 (80%) |
| 7B | 55/60 (92%) | 57/60 (95%) |
| 3B, then 7B | 54/60 (90%) | 50/60 (83%) |
| 3B without, 7B with (computed from the same runs) | 56/60 (93%) | |

- Examples **mislead 3B**: it copies the example's filters (a year, CT, MR) into the answer (Q14, Q19, Q25).
  Worse, this turns visible failures (no valid SQL, a database error) into valid-but-wrong SQL, so the fallback never fires.
- Examples **help 7B** a little (Q27 turnaround target, Q28 billed filter), though it also copied a year once (Q24).
- So the CLI now gives examples **to the fallback model only** (`--examples-for fallback`, the default).
  The 93% is computed, not measured in one run, and the sample is small (one question moves the score about 3 points).
- Some seed examples cover the same business rules as hard golden questions (turnaround target, final reports),
  so gains on Q27/Q30 may not carry over fully to new questions.

## Open for later
- Measure the fallback-only setup in one run (`sqllens-eval run --examples-model qwen2.5-coder:7b`).
- Wording that stops copied filters ("use the patterns, not the filters") is untested.
- Examples saved through the learning loop go to 7B only under the default; `--examples-for all` would expose 3B to the same risk.
