# SqlLens

A local-LLM assistant that turns plain-English questions into safe, read-only T-SQL for SQL Server.

- **Private by design:** all inference runs locally through Ollama. Nothing goes to the internet.
- **A fixed pipeline, not an autonomous agent:** retrieve, generate, validate, at most 2 retries.
- **Guardrails outside the model:** read-only login, exposure allowlist, ScriptDom validation, row cap and timeout, audit log, and SQL is shown before it runs.

Stack: .NET 10, Microsoft.Extensions.AI, Ollama, ScriptDom, Microsoft.Data.SqlClient, Bogus, xUnit.

See [docs/plan.md](docs/plan.md) for phases and exit criteria.

## Status

- **P0 feasibility spike:** harness ready in [spike/P0.Feasibility](spike/P0.Feasibility). Waiting on the first run.
