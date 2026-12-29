using System.Data;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace SqlLens.DevDb;

public sealed partial class DevDatabase
{
    private static readonly string[] LocalServers = ["localhost", ".", "(local)", "127.0.0.1"];

    public string Server { get; }
    public string Database { get; }

    public DevDatabase(string server, string database)
    {
        if (!SafeDbName().IsMatch(database))
            throw new ArgumentException($"Refusing to use database '{database}': the name must start with 'SqlLens_'.");
        var host = server.Split('\\', ',')[0].Trim();
        if (!LocalServers.Contains(host, StringComparer.OrdinalIgnoreCase) && !server.StartsWith("(localdb)", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Refusing to use server '{server}': this tool only works against a local server.");
        Server = server;
        Database = database;
    }

    [GeneratedRegex(@"^SqlLens_[A-Za-z0-9_]+$")]
    private static partial Regex SafeDbName();

    public string ConnectionString(bool master = false, bool pooling = true) => new SqlConnectionStringBuilder
    {
        DataSource = Server,
        InitialCatalog = master ? "master" : Database,
        IntegratedSecurity = true,
        TrustServerCertificate = true,
        Encrypt = false,
        Pooling = pooling,
        ApplicationName = "SqlLens.DevDb"
    }.ConnectionString;

    public async Task<SqlConnection> OpenAsync(bool master = false, bool pooling = true)
    {
        var cn = new SqlConnection(ConnectionString(master, pooling));
        await cn.OpenAsync();
        return cn;
    }

    public async Task RecreateAsync()
    {
        await using var cn = await OpenAsync(master: true);
        var name = Database.Replace("]", "]]");
        Console.WriteLine($"Recreating [{Database}] on {Server}...");
        await ExecAsync(cn, $"""
            IF DB_ID(N'{name}') IS NOT NULL
            BEGIN
                ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                DROP DATABASE [{name}];
            END
            CREATE DATABASE [{name}];
            ALTER DATABASE [{name}] SET RECOVERY SIMPLE;
            """);
        SqlConnection.ClearAllPools();
    }

    public async Task RunScriptAsync(string fileName)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Sql", fileName);
        var batches = GoSeparator().Split(await File.ReadAllTextAsync(path)).Where(b => b.Trim().Length > 0).ToList();
        await using var cn = await OpenAsync();
        foreach (var batch in batches) await ExecAsync(cn, batch);
        Console.WriteLine($"Ran {fileName} ({batches.Count} batches).");
    }

    [GeneratedRegex(@"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex GoSeparator();

    public static async Task ExecAsync(SqlConnection cn, string sql)
    {
        await using var cmd = new SqlCommand(sql, cn) { CommandTimeout = 300 };
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>Bulk-inserts rows given in the table's column order. Use DBNull-free nulls; they are converted.</summary>
    public async Task BulkInsertAsync(string table, IEnumerable<object?[]> rows)
    {
        await using var cn = await OpenAsync();
        var dt = new DataTable(table);
        using (var adapter = new SqlDataAdapter($"SELECT TOP (0) * FROM dbo.[{table}]", cn))
            adapter.FillSchema(dt, SchemaType.Source);

        foreach (var row in rows)
            dt.Rows.Add(row.Select(v => v ?? DBNull.Value).ToArray());

        using var bulk = new SqlBulkCopy(cn, SqlBulkCopyOptions.CheckConstraints, null)
        {
            DestinationTableName = $"dbo.[{table}]",
            BatchSize = 5000,
            BulkCopyTimeout = 300
        };
        foreach (DataColumn c in dt.Columns) bulk.ColumnMappings.Add(c.ColumnName, c.ColumnName);
        await bulk.WriteToServerAsync(dt);
        Console.WriteLine($"  {table,-14} {dt.Rows.Count,8:N0} rows");
    }
}
