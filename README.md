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
spike/V2.Feasibility     V2.0 test: can the models draft data changes (reads only, throwaway)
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

## Running queries (P3)

Queries run only under a dedicated SQL login, `sqllens_login`, mapped to the `sqllens_reader` role. Its password is never in the repo:

```powershell
$env:SQLLENS_APP_PASSWORD = '<a strong password>'          # or set it as a user environment variable
dotnet run --project tools/SqlLens.DevDb -- login            # create or update the login (rebuild also does this)
dotnet run --project tools/SqlLens.DevDb -- verify           # now also checks the login itself
$env:SQLLENS_EXEC_CONNECTION = "Server=localhost;Database=SqlLens_Dev;User ID=sqllens_login;Password=$env:SQLLENS_APP_PASSWORD;TrustServerCertificate=True;Encrypt=False"
dotnet run --project src/SqlLens.Cli -- --execute "How many CT studies were completed in 2026?"
```

The guards, outside the model:
- **SQL check** (`ScriptDomSqlValidator`, `SafetyRules`, `CatalogIdentifierValidator`): one SELECT only; no INTO, EXEC, DDL or DML; no other databases, linked servers, OPENROWSET/OPENQUERY, table-valued or user-defined functions, sequences or blocking lock hints; known `lens` tables and columns only. 53 red-team cases in `RedTeamTests`.
- **Executor** (`SafeQueryExecutor`): validates again; refuses to run unless the connection is the restricted reader (not sysadmin, db_owner, writer or DDL admin, cannot read `dbo`); runs inside a transaction that is always rolled back; stops at `--max-rows` (200) and `--timeout` (30 s); 5 s lock timeout.
- **Database**: `lens` views only; `dbo` denied; the login cannot see other databases.
- **You see the SQL first** and confirm with `y` (`--yes` skips the prompt but still prints it).
- **Audit log** (`%LOCALAPPDATA%\SqlLens\audit.jsonl`): one line per question with counts only: no rows, no question text (a SHA-256 hash), SQL with string literals replaced by `'?'`, and the database error number without its message.
- **Results never go back to the model**, and neither do database errors. Retries only ever see validation errors.

### Models and examples (P5)
- **3B first, 7B as fallback:** 7B is asked when 3B gives no valid SQL or its SQL fails in the database; 7B is unloaded before its SQL runs. `--no-fallback` or `--fallback-model` change this.
- **Few-shot examples:** `examples/seed-examples.json` (curated, synthetic) plus your own verified examples in `%LOCALAPPDATA%\SqlLens\examples.json`. Up to 2 similar examples go into the fallback model's prompt (`--examples-for fallback|all|none`); 3B copied their filters in testing. Examples that no longer pass the SQL check are skipped.
- **Business glossary:** `glossary/business-rules.json` plus your own `%LOCALAPPDATA%\SqlLens\glossary.json` (same format; your rule wins on the same term). A rule reaches the prompt only when the question uses one of its phrases. Rules with unknown tables or columns are skipped. `--no-glossary` turns it off; `--show-context` shows which terms matched. See [docs/glossary-findings.md](docs/glossary-findings.md).
- **Learning loop:** after a successful `--execute` run, answer `y` to "Was this answer right?" to save the question and SQL as an example. Only you can confirm it, because only you have seen the rows. The file stays on your machine.

`tests/SqlLens.SqlServer.Tests` runs the red team against the real database when `SQLLENS_EXEC_CONNECTION` is set, with the SQL check switched off, to show the database blocks each attack on its own.

## Status

- **P0 feasibility:** done, go. See [docs/p0-findings.md](docs/p0-findings.md).
- **Step 2, solution skeleton:** done (builds, 22 tests pass, CLI answers end to end).
- **Step 3, P1 test database and seeder:** done. `rebuild` creates 32 tables and 206,896 rows in about 11 s; `verify` passes 42 of 42 checks.
- **P2 core pipeline:** done. Catalog from `lens` with L1 values, lexical retrieval, compact prompt (139 to 402 tokens), known-identifier check.
- **P3 guardrails and red team:** done. Verify 50/50 including the real login; tests 116 (Core) + 19 (SqlServer red team against the live DB); `--execute` works end to end with the audit log.
- **P4 golden set and model evaluation:** done. 3B 81%, 7B 90%, 3B-then-7B 88% at 3B speed. See [docs/p4-findings.md](docs/p4-findings.md).
- **P5 CLI host and few-shot loop:** done. Fallback and learning loop work; examples go to the fallback model only, because they mislead 3B. See [docs/p5-findings.md](docs/p5-findings.md).
