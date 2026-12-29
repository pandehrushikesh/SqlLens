// SqlLens dev database tool (P1).
//
//   dotnet run --project tools/SqlLens.DevDb -- rebuild      drop + create SqlLens_Dev, schema, seed, security, verify
//   dotnet run --project tools/SqlLens.DevDb -- verify       re-run the security and row-count checks only
//
// Options: --server localhost  --database SqlLens_Dev  --as-of yyyy-MM-dd (default today)  --seed 20261229
// Safety: only drops databases named SqlLens_* on a local server.

using System.Globalization;
using SqlLens.DevDb;

if (args.Length == 0 || args[0] is not ("rebuild" or "verify"))
{
    Console.Error.WriteLine("Usage: sqllens-devdb rebuild|verify [--server localhost] [--database SqlLens_Dev] [--as-of yyyy-MM-dd] [--seed 20261229]");
    return 2;
}

string server = "localhost", database = "SqlLens_Dev";
DateTime asOf = DateTime.Today;
int seed = 20261229;
for (int i = 1; i < args.Length; i++)
{
    string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"Missing value for {args[i]}");
    switch (args[i])
    {
        case "--server": server = Next(); break;
        case "--database": database = Next(); break;
        case "--as-of": asOf = DateTime.ParseExact(Next(), "yyyy-MM-dd", CultureInfo.InvariantCulture); break;
        case "--seed": seed = int.Parse(Next(), CultureInfo.InvariantCulture); break;
        default: Console.Error.WriteLine($"Unknown argument {args[i]}"); return 2;
    }
}

try
{
    var db = new DevDatabase(server, database);
    if (args[0] == "rebuild")
    {
        await db.RecreateAsync();
        await db.RunScriptAsync("01-tables.sql");
        Console.WriteLine($"Seeding (seed {seed}, as-of {asOf:yyyy-MM-dd})...");
        await new Seeder(db, seed, asOf).RunAsync();
        await db.RunScriptAsync("02-security.sql");
    }
    return await new Verifier(db).RunAsync() ? 0 : 1;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"ERROR: {ex.Message}");
    return 1;
}
