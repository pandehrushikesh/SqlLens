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

## Run 2 (to do)

- Pull `qwen3:4b`.
- Prompt v2 (default now), question first: does accuracy improve?
- Prompt v2, `--schema-first`: how low does latency go when the prompt prefix is cached?
