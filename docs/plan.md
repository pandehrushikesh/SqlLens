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
