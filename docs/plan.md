# SqlLens plan

## Near term

### 1. P0 feasibility spike
Goal: find out whether a 3B to 8B quantized model on a Ryzen 7 5700U (16 GB, CPU only) is fast enough **and** accurate enough.

- Candidates: `qwen2.5-coder:3b`, `qwen3:4b` (thinking off), `qwen2.5-coder:7b`.
- Measure cold load, RAM, prompt and generation speed, and end-to-end latency.
- Accuracy: 10 hand-written questions against a tiny invented 5-table schema, scored by hand, with ScriptDom parse checks.
- **Exit:** a results table and a decision (model picked, or "not feasible on this hardware"). Working bar: typical answer under 20 s and at least 7 of 10 correct.

### 2. Solution skeleton
Core library, CLI host and xUnit tests. LLM behind an interface from day one.
- **Exit:** builds, one test passes, a fake LLM client is wired in.

### 3. P1 test database and seeder
Invented imaging schema (~30 tables, legacy names, fake sensitive columns), Bogus seeder, read-only login with DENY on sensitive objects.
- **Exit:** one script rebuilds and reseeds the DB, and the restricted login cannot read the sensitive objects.

## Later (V1)
P2 core pipeline, P3 guardrails and red-team tests, P4 golden set and model evaluation, P5 CLI host and few-shot learning loop. V2 (DML with approval) and V3 (data provider) as described in the project brief.

## Golden-set candidates (collected along the way)
- "How many completed CT studies were done in 2026?" must use the literal year, not `YEAR(GETDATE())` (3B did this on 2026-12-28).
- Code vs description: "CT", "MR" must filter `MOD_CD`, not `MOD_DESC`.
- "Per month" must group by month, not by day. "Running total" must use a window SUM.

## Status (2026-12-29)
- P0 done: go. Steps 2 (skeleton) and 3 (P1 test DB) done; exit criteria met.
- P1 design note: the model and reader see only the `lens` schema (views without sensitive columns). Column DENYs alone broke bare `COUNT(*)`.
- Next: P2. The catalog should read `lens` (and `dbo.vw_SqlLensSensitivity` as the owner) and add L1 values for lookups such as `MOD_LKP`, which targets the most common P0 error.

## P2 notes (2026-12-29)
- Round 2 on the laptop: right tables for all 4 questions, schema slice 139 to 402 tokens. 3B correct 3/4, 7B correct 3/4 (its miss used TOP with OFFSET, now rejected).
- Results vary between runs even at temperature 0 with a fixed seed (3B question c: passed twice, failed once). **P4 must run each golden question several times** and report pass rates, not single outcomes.
- The 3B sometimes repeats the same SQL on retry despite specific errors; that is a model-capacity limit to measure in P4, not something more prompt text will fix.
- Rounds 3 and 4 (2026-12-29, main d5c631b, 61/61 tests): on "second-highest referring physician" (4 tables), 7B was right in 4 of 4 runs, each needing one retry. 3B failed 6 of 6 even with spelled-out joins; it never holds all four tables in one query. Tuning stopped here to avoid overfitting to one question.
- P4: include this as a known-hard 4-table case, and score "3B first, fall back to 7B" on total time (about 30 s of failed 3B attempts plus 55 to 91 s on 7B here).

**P2 done 2026-12-29.** Exit criteria met: catalog loads from lens (26 tables), retrieval picks the right tables (12 snapshot tests), CLI runs end to end with prompts of 139 to 402 tokens. Next: P3 guardrails and red-team.

**P3 done 2026-12-29** (main 32cf16d). Real login `sqllens_login` -> user `sqllens_exec` in `sqllens_reader`; verify 50/50; Core tests 116/116, SqlServer red team 19/19 with the SQL check switched off.

## P4 notes from P3
- With the 7B loaded (4.8 GB) only 0.7 GB of 15.3 GB RAM was free, and the 4-table query waited 25 s on a SQL Server memory grant (RESOURCE_SEMAPHORE), against a 30 s timeout. The P4 harness should time model and query separately, and either unload the model before running a query or reserve SQL Server memory; decide after measuring.
- Audit masks string literals but not numbers (e.g. years). Fine for the dev DB; revisit if numeric identifiers ever become sensitive.

## V2 data changes (plan agreed 2027-01-02)
Phases: V2.0 feasibility test, V2.1 read-only change plan, V2.2 measure the misread risk (gate), V2.3 UPDATE with undo,
V2.4 DELETE and close. No code can write to the database before V2.3.
- **V2.0 exit:** with one prompt form, 7B gets at least 12 of 16 change requests right, and the report states how often
  both models make the same wrong change. Test program: [spike/V2.Feasibility](../spike/V2.Feasibility/README.md).
