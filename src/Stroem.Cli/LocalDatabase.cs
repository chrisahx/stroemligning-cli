using Microsoft.Data.Sqlite;

namespace Stroem.Cli;

internal sealed class LocalDatabase
{
    private readonly string _connectionString;
    public string LockDirectory { get; }

    public LocalDatabase(string? path)
    {
        try
        {
            string fullPath = Path.GetFullPath(path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "stroem", "state.db"));
            RejectSymbolicLinks(fullPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            LockDirectory = fullPath + ".locks";
            _connectionString = new SqliteConnectionStringBuilder { DataSource = fullPath, Pooling = false, DefaultTimeout = 10 }.ToString();
            Initialize();
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("Unable to initialize the local SQLite database.", error);
        }
    }

    private static void RejectSymbolicLinks(string path)
    {
        if (new FileInfo(path).LinkTarget is not null) { throw new InvalidOperationException("Symbolic-link database paths are not supported; use the canonical path."); }
        DirectoryInfo? directory = new(Path.GetDirectoryName(path)!);
        while (directory is not null)
        {
            if (directory.LinkTarget is not null) { throw new InvalidOperationException("Symbolic-link database paths are not supported; use the canonical path."); }
            directory = directory.Parent;
        }
    }

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }

    private void Initialize()
    {
        using SqliteConnection connection = Open();
        using SqliteTransaction transaction = connection.BeginTransaction();
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA user_version";
        long version = (long)command.ExecuteScalar()!;
        if (version > 1) { throw new InvalidOperationException($"Unsupported local database schema version {version}."); }
        if (version == 0)
        {
            command.CommandText = "PRAGMA application_id";
            if ((long)command.ExecuteScalar()! != 0) { throw new InvalidOperationException("The database is already owned by an application."); }
            command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE name NOT GLOB 'sqlite_*'";
            if ((long)command.ExecuteScalar()! != 0) { throw new InvalidOperationException("The database is not an initialized Stroem database."); }
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS profile (id INTEGER PRIMARY KEY CHECK(id = 1), value TEXT NOT NULL, updated INTEGER NOT NULL);
                CREATE TABLE IF NOT EXISTS cache (key TEXT PRIMARY KEY, value TEXT NOT NULL, fetched INTEGER NOT NULL, expires INTEGER NOT NULL, source TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS quota (route TEXT PRIMARY KEY, blocked INTEGER NOT NULL, window_end INTEGER NOT NULL DEFAULT 0, count INTEGER NOT NULL DEFAULT 0, sequence INTEGER NOT NULL DEFAULT 0, server_remaining INTEGER, server_reset INTEGER NOT NULL DEFAULT 0);
                PRAGMA application_id = 1398035021;
                PRAGMA user_version = 1;
                """;
            command.ExecuteNonQuery();
        }
        command.CommandText = "PRAGMA application_id";
        if ((long)command.ExecuteScalar()! != 1398035021) { throw new InvalidOperationException("The database is not owned by Stroem."); }
        ValidateSchema(command);
        transaction.Commit();
    }
    private static void ValidateSchema(SqliteCommand command)
    {
        string[] definitions =
        [
            "CREATE TABLE profile (id INTEGER PRIMARY KEY CHECK(id = 1), value TEXT NOT NULL, updated INTEGER NOT NULL)",
            "CREATE TABLE cache (key TEXT PRIMARY KEY, value TEXT NOT NULL, fetched INTEGER NOT NULL, expires INTEGER NOT NULL, source TEXT NOT NULL)",
            "CREATE TABLE quota (route TEXT PRIMARY KEY, blocked INTEGER NOT NULL, window_end INTEGER NOT NULL DEFAULT 0, count INTEGER NOT NULL DEFAULT 0, sequence INTEGER NOT NULL DEFAULT 0, server_remaining INTEGER, server_reset INTEGER NOT NULL DEFAULT 0)"
        ];
        foreach (string definition in definitions)
        {
            command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND sql=$sql";
            command.Parameters.Clear();
            command.Parameters.AddWithValue("$sql", definition);
            if ((long)command.ExecuteScalar()! != 1) { throw new InvalidOperationException("The Stroem database schema is incomplete or invalid."); }
        }
    }
}
