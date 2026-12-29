# SqlLens

A local-LLM assistant that turns plain-English questions into safe, read-only T-SQL for SQL Server.

- **Private by design:** all inference runs locally through Ollama. Nothing goes to the internet.
- **A fixed pipeline, not an autonomous agent:** retrieve, generate, validate, at most 2 retries.
- **Guardrails outside the model:** read-only login, exposure allowlist, ScriptDom validation, row cap and timeout, audit log, and SQL is shown before it runs.

Stack: .NET 10, Microsoft.Extensions.AI, Ollama, ScriptDom, Microsoft.Data.SqlClient, Bogus, xUnit.

See [docs/plan.md](docs/plan.md) for phases and exit criteria.

## Layout

```
src/SqlLens.Core         the pipeline as a library (no host dependencies)
src/SqlLens.SqlServer    SQL Server specifics: catalog loader (reads the lens schema, L1 values)
src/SqlLens.Cli          thin CLI host (Ollama via OllamaSharp)
tests/SqlLens.Core.Tests xUnit v3 tests, using a scripted fake LLM
tools/SqlLens.DevDb      P1 test database: 32-table invented imaging schema, Bogus seeder, reader role
schema/dev-schema.sql    tiny invented 5-table schema used by the CLI until P2 reads the real catalog
spike/P0.Feasibility     P0 model speed/accuracy harness (throwaway)
```

The LLM sits behind `Microsoft.Extensions.AI.IChatClient`, so models and providers can be swapped and tests run without Ollama.

## Build and test

```powershell
dotnet build
dotnet test
dotnet run --project src/SqlLens.Cli -- "How many completed CT studies were done in 2026?"
dotnet run --project src/SqlLens.Cli -- --show-context --model qwen2.5-coder:7b "Top 5 radiologists by final reports in the last 30 days"
```

The CLI loads the catalog from `SqlLens_Dev` (the `lens` schema only), picks the tables relevant to the
question, and sends a compact schema slice with lookup values (exposure L1; `--exposure L0` for schema only).

The CLI prints the SQL only. Nothing is executed yet.

## Test database (P1)

```powershell
dotnet run --project tools/SqlLens.DevDb -- rebuild   # drops and recreates SqlLens_Dev on localhost, seeds, secures, verifies
dotnet run --project tools/SqlLens.DevDb -- verify    # security and row-count checks only
```

All data is invented by Bogus with a fixed seed. Sensitive tables and columns are marked with the extended property
`SqlLens_Sensitivity` (`PHI` or `SECRET`). The `lens` schema holds one view per table with only the non-sensitive
columns (wholly sensitive tables get no view). The `sqllens_reader` role can SELECT from `lens` only; `dbo` is denied.
The tool refuses any database not named `SqlLens_*` and any non-local server.

## Status

- **P0 feasibility:** done, go. See [docs/p0-findings.md](docs/p0-findings.md).
- **Step 2, solution skeleton:** done (builds, 22 tests pass, CLI answers end to end).
- **Step 3, P1 test database and seeder:** done. `rebuild` creates 32 tables and 206,896 rows in about 11 s; `verify` passes 42 of 42 checks.
- **Next: P2 core pipeline** (catalog from the `lens` schema, L1 lookup values, retrieval, cache-friendly prompt).
