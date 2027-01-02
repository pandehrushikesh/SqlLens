# V2.0 feasibility test

Can the local models draft data changes at all? 16 change requests, 11 of them with a known wrong reading to fall for, partly based on V1's known misreads,
are given to 3B and 7B in two prompt forms:

- **Dml:** the model writes one UPDATE or DELETE.
- **Select:** the model writes a SELECT of the rows' keys, plus the new value as a constant.

**Nothing here can change data.** Drafts are only parsed. The program builds a SELECT of the matching keys and runs that
under V1's read-only login. The report holds counts, timings and SQL, never rows.

```powershell
dotnet run -c Release --project spike/V2.Feasibility -- refs   # check the requests against your database (seconds)
dotnet run -c Release --project spike/V2.Feasibility -- run    # both models, both forms; writes results/v2-0-<time>.md
```

`SQLLENS_EXEC_CONNECTION` must be set, as for `--execute`. Close Chrome and Visual Studio first to free memory.

**Exit (from the V2 plan):** with one form, 7B gets at least 12 of 16 right. The report also counts how often both
models make the same wrong change, because comparing the two drafts cannot catch that.

Rows that already hold the new value are left out of the comparison, since nothing would change for them.
A draft that deletes is refused unless the request says delete, remove, erase or purge.
