using Microsoft.Data.Sqlite;

namespace Campuchia;

public sealed class Database
{
    private readonly string connectionString;


    public Database(string directory)
    {
        Directory.CreateDirectory(directory);

        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "campuchia.db"),
            ForeignKeys = true,
            DefaultTimeout = 5
        }.ToString();

        using var connection = Open();

        using var schema = typeof(Database).Assembly.GetManifestResourceStream("Campuchia.Schema.sql")!;

        using var reader = new StreamReader(schema);

        using var tx = connection.BeginTransaction(deferred: false);

        tx.Execute(reader.ReadToEnd());

        var eventColumns = tx.Query("PRAGMA table_info(Events)", row => row.GetString(1));

        if (!eventColumns.Contains("ShareStatus"))
            tx.Execute("""
                ALTER TABLE Events ADD COLUMN ShareStatus TEXT NOT NULL DEFAULT 'draft'
                CHECK (ShareStatus IN ('draft', 'on', 'off'))
                """);

        tx.Commit();
    }

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(connectionString);

        connection.Open();

        return connection;
    }

    public static string Timestamp(DateTime utc) => utc.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);
}

internal static class SqlQueries
{
    public static void Execute(this SqliteTransaction transaction, string sql, params object[] values)
    {
        using var command = Command(transaction, sql, values);

        command.ExecuteNonQuery();
    }

    public static long? Number(this SqliteTransaction transaction, string sql, params object[] values)
    {
        using var command = Command(transaction, sql, values);

        return (long?)command.ExecuteScalar();
    }

    public static List<T> Query<T>(this SqliteTransaction transaction, string sql, Func<SqliteDataReader, T> read, params object[] values)
    {
        using var command = Command(transaction, sql, values);

        using var reader = command.ExecuteReader();

        var rows = new List<T>();

        while (reader.Read())
            rows.Add(read(reader));

        return rows;
    }


    private static SqliteCommand Command(SqliteTransaction transaction, string sql, object[] values)
    {
        var command = transaction.Connection!.CreateCommand();

        command.Transaction = transaction;

        command.CommandText = sql;

        for (int i = 0; i < values.Length; i++)
            command.Parameters.AddWithValue($"@p{i}", values[i]);

        return command;
    }
}
