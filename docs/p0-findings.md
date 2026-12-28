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

## Decision (proposed)

P0 is a **go**: CPU-only inference on this laptop is feasible. Default to `qwen2.5-coder:3b` for development, keep the 7B as an "accuracy mode" candidate, and keep the model swappable. Measure cached-prefix latency as part of P2, where the prompt layout is decided anyway. Final model choice happens in P4.
