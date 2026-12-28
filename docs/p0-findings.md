# P0 findings

## Run 1: 2026-12-19, prompt v1, question first (worst-case timing)

Ryzen 7 5700U, 16 GB, CPU only. 5-table schema, about 710 prompt tokens.

| Model | Cold load | RAM | Median total | Worst | Prompt read | Gen speed | Correct (strict) | Correct (lenient) |
|---|---|---|---|---|---|---|---|---|
| qwen2.5-coder:3b | 2.4 s | 2.0 GB | 14.3 s | 18.1 s | ~9 s | 15.8 tok/s | 5/10 | 5/10 |
| qwen2.5-coder:7b | 8.7 s | 4.7 GB | 33.9 s | 39.2 s | ~20 s | 7.6 tok/s | 6/10 | 9/10 |
| qwen3:4b | not run (model not pulled) | | | | | | | |

"Lenient" counts answers whose only flaw is a spurious `STDY_DT <= today` filter.

**Verdict on run 1:** neither model meets the bar (under 20 s and at least 7/10). 3B is fast enough but wrong too often. 7B is accurate enough but too slow.

### Scoring notes

3B: Q1 dropped the CT filter. Q2 dropped the MR filter and added a random date filter. Q3 invented a column `REF_PHYS_NM` and didn't parse. Q9 had no running total. Q10 filtered on study date instead of sign date and returned ids. Q4 to Q8 correct.

7B: Q1, Q2, Q6, Q7, Q8, Q10 correct. Q3, Q4 and Q5 added `STDY_DT <= '2026-12-19'` because the prompt mentioned today's date. Q3 also returned the id, not the name. Q9 grouped by datetime instead of date, and `BETWEEN ... '2026-12-31'` drops 31 December after midnight.

### What we learned

1. **Prompt reading dominates latency.** On 7B, about 20 of 34 seconds is reading a 710-token prompt. Cutting prompt tokens, or getting the fixed part cached, matters more than anything else.
2. **Output length is the second lever.** At 7.6 tok/s, every unneeded column costs about a second. Models added columns nobody asked for.
3. **The prompt caused errors.** Saying "today's date is ..." made 7B add date filters. Prompt v2 removes the line and adds explicit rules.
4. **Datetime handling needs a rule or example.** Grouping by day and month ends were the main window/date failures.
5. **PHI guardrails must live outside the model.** Both models added `PT_FNAME`/`PT_LNAME` to Q6 unasked. This confirms the plan: the exposure allowlist and DENY on the login enforce privacy, not the prompt.

## Run 2: 2026-12-19, prompt v2, question first (worst-case timing)

| Model | Median total | Worst | Correct (strict) | Correct (lenient) |
|---|---|---|---|---|
| qwen2.5-coder:3b | 13.2 s | 17.2 s | 7/10 | 8/10 |
| qwen2.5-coder:7b | 31.9 s | 36.9 s | 7/10 | 8/10 |
| qwen3:4b | timed out after 600 s on the first question | | | |

Prompt v2 removed every spurious date filter and fixed the 3B's invented column and parse failure.

3B misses: Q2 dropped the MR filter (again). Q9 has no running total (again). Q10 returns radiologist ids and not names (lenient pass).
7B misses: Q1 filtered `MOD_DESC = 'CT'` where the code column was needed. Q8 grouped by day, not month. Q3 returned the id, not the name (lenient pass).

**Verdict:** the 3B with prompt v2 meets the bar on this small set (13 s, 7/10). The 7B is no more accurate here and is too slow without caching. Ten questions is a small sample, so a 5/10 vs 7/10 gap is partly noise; the real model comparison is the P4 golden set.

qwen3:4b: almost certainly unbounded "thinking" (the `think` flag needs a recent Ollama). The harness now also sends Qwen3's `/no_think` switch, caps output at 512 tokens, and times out after 3 minutes.

Not yet measured: `--schema-first` (cached prefix) latency.

## Run 3: 2026-12-28, prompt v2, `--schema-first` (cache allowed)

Note: the laptop was still on commit 10eeade, so the qwen3 fix (`/no_think`, 512-token cap, 3-minute timeout) was **not** in this run.

| Model | Median total | Notes | Correct (strict) |
|---|---|---|---|
| qwen2.5-coder:3b | ~71 s | The model was **reloaded before almost every question** (load_duration 48 to 75 s on q2 to q9). Prompt + generation was ~15 s. | 6/10 |
| qwen2.5-coder:7b | 14.4 s (q2 to q10) | Cache hit from q2 on: prompt read fell from ~19 s to ~0.8 s. Time is now almost all generation. | 5/10 |
| qwen3:4b | timed out on q6 | Generated up to 2,901 thinking tokens (~5 tok/s). Ran without the fix. | n/a |

3B misses: Q2 filtered `MOD_DESC = 'MR'`. Q3 garbled (`TOP 1 r PHYS_NM`, wrong sort). Q7 used an inner join plus `IS NULL` (always empty). Q9 no running total.
7B misses: Q1 `MOD_DESC = 'CT'` (again). Q5 ambiguous `PT_ID` (runtime error). Q6 grouped by modality, so not the latest study. Q8 grouped by day. Q10 invented `RAD_PHYS_NM` and put `TOP 5` at the end (no parse).

The 3B reloads are not a model property: run 2 loaded it in 3.9 s and kept it loaded. The machine was also slower overall (7B first prompt read 33 s vs 19 s). Most likely something else was using RAM or Ollama during the run. Treat run 3's 3B timings as invalid.

### What run 3 adds

1. **Caching works and is big.** With a stable prefix the 7B drops from ~32 s to ~14 s. In the real pipeline only the retrieved schema slice and the question vary, so expect something in between; the prompt layout in P2 should put fixed content first.
2. **Accuracy moves ±2 out of 10 just from reordering the prompt.** Ten questions can't separate these models. That's P4's job.
3. **Code vs description confusion is the most repeated error** (`MOD_DESC = 'CT'`, `'MR'`). Your L1 exposure level (distinct values of low-cardinality, non-sensitive columns) fixes exactly this: show `MOD_LKP` rows in the prompt.
4. **Validator plus retry would have caught 3 of the 7B's 5 misses** (no-parse, unknown column, ambiguous column once the DB is checked). That supports the retrieve, generate, validate, retry pipeline.
5. **Drop qwen3:4b for now.** Even if `/no_think` works, it adds risk on CPU for no shown gain.
6. **PHI:** models again added patient names unasked (3B Q6, 7B Q6 and Q7).

## Decision (proposed, updated after run 3)

P0 is a **go**: CPU-only inference on this laptop is feasible, at about 13 to 15 s per answer with the right prompt layout. Keep both qwen2.5-coder models as candidates behind the LLM interface: 3B as the fast development default, 7B with a cache-friendly prompt as the likely accuracy choice. Drop qwen3:4b. Pick the final model on the P4 golden set, with L1 values and the validator/retry loop in place.
