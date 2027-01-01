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

## Measured: the final setup (2027-01-01, main e99054a, 2 runs per question)
`sqllens-eval run --runs 2 --examples-model qwen2.5-coder:7b`

| Strategy | Correct | Easy | Medium | Hard | Median model s | p90 s |
|---|---|---|---|---|---|---|
| 3B (no examples) | 48/60 (80%) | 16/16 | 26/32 | 6/12 | 7.4 | 14.2 |
| 7B (with examples) | 57/60 (95%) | 16/16 | 30/32 | 11/12 | 17.9 | 35.5 |
| **3B, then 7B (the CLI default)** | **56/60 (93%)** | 16/16 | 30/32 | 10/12 | 8.1 | 32.3 |

- Only Q13 and Q30 fail: 3B treats only status 'F' as final (not 'A'), and Q30 also uses the dictation date. The SQL
  runs without error, so 7B is never asked, although it gets both right.
- 93% vs 90% without examples is 2 answers, and the two runs are near repeats: a small gain.
- Fallback times in the table come from separate 3B and 7B runs, so they leave out loading 7B (its load plus one
  question took 33 s) and the unload before its SQL.
- Examples still make 7B copy filters on Q24 (a year) and once on Q25 (MR).

## Open for later
- Wording that stops copied filters ("use the patterns, not the filters") is untested.
- Examples saved through the learning loop go to 7B only under the default; `--examples-for all` would expose 3B to the same risk.
