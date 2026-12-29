using Microsoft.Data.SqlClient;

namespace SqlLens.DevDb;

/// <summary>
/// P3: a real SQL login for running queries, mapped to the sqllens_reader role.
/// The password never lives in the repo: it comes from the SQLLENS_APP_PASSWORD environment variable.
/// The login is server-level, so it survives a rebuild; the database user is re-created each time.
/// </summary>
public static class ReaderLogin
{
    public const string LoginName = "sqllens_login";
    public const string UserName = "sqllens_exec";
    public const string PasswordVariable = "SQLLENS_APP_PASSWORD";

    public static string? Password => Environment.GetEnvironmentVariable(PasswordVariable);

    public static async Task EnsureAsync(DevDatabase db)
    {
        var password = Password;
        if (string.IsNullOrEmpty(password))
            throw new InvalidOperationException($"Set {PasswordVariable} to the password for {LoginName} first.");

        await using (var cn = await db.OpenAsync(master: true))
        {
            await using var cmd = new SqlCommand($"""
                DECLARE @sql nvarchar(max);
                IF SUSER_ID(N'{LoginName}') IS NULL
                    SET @sql = N'CREATE LOGIN {LoginName} WITH PASSWORD = ' + QUOTENAME(@pw, '''') +
                               N', CHECK_POLICY = ON, CHECK_EXPIRATION = OFF, DEFAULT_DATABASE = ' + QUOTENAME(@db) + N';';
                ELSE
                    SET @sql = N'ALTER LOGIN {LoginName} WITH PASSWORD = ' + QUOTENAME(@pw, '''') +
                               N', DEFAULT_DATABASE = ' + QUOTENAME(@db) + N'; ALTER LOGIN {LoginName} ENABLE;';
                EXEC sys.sp_executesql @sql;
                -- No server roles beyond public, and no server-level permissions.
                DENY VIEW ANY DATABASE TO {LoginName};
                """, cn);
            cmd.Parameters.AddWithValue("@pw", password);
            cmd.Parameters.AddWithValue("@db", db.Database);
            await cmd.ExecuteNonQueryAsync();
        }

        await using (var cn = await db.OpenAsync())
        {
            await DevDatabase.ExecAsync(cn, $"""
                IF USER_ID(N'{UserName}') IS NULL CREATE USER {UserName} FOR LOGIN {LoginName};
                ALTER USER {UserName} WITH DEFAULT_SCHEMA = lens;
                ALTER ROLE sqllens_reader ADD MEMBER {UserName};
                """);
        }
        Console.WriteLine($"Login {LoginName} mapped to user {UserName} in role sqllens_reader.");
    }

    public static string ConnectionString(DevDatabase db) => new SqlConnectionStringBuilder
    {
        DataSource = db.Server,
        InitialCatalog = db.Database,
        UserID = LoginName,
        Password = Password,
        TrustServerCertificate = true,
        Encrypt = false,
        Pooling = false,
        ApplicationName = "SqlLens"
    }.ConnectionString;
}
