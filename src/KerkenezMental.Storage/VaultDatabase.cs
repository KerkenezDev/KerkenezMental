using KerkenezMental.Core.Config;
using Microsoft.Data.Sqlite;

namespace KerkenezMental.Storage;

public sealed class VaultDatabase
{
    public const string SchemaSql = """
        CREATE TABLE IF NOT EXISTS vault_keys (
            id INTEGER PRIMARY KEY CHECK (id = 1),
            public_key BLOB NOT NULL,
            wrapped_private_key BLOB NOT NULL,
            kdf_kind TEXT NOT NULL,
            kdf_params_json TEXT NOT NULL,
            updated_utc TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS raw_entries (
            id TEXT PRIMARY KEY,
            created_utc TEXT NOT NULL,
            sealed_blob BLOB,
            word_count INTEGER NOT NULL,
            char_count INTEGER NOT NULL,
            capture_duration_ms INTEGER NOT NULL,
            eval_status TEXT NOT NULL CHECK (eval_status IN ('pending', 'done', 'shredded', 'failed')),
            eval_attempts INTEGER NOT NULL DEFAULT 0,
            eval_error TEXT,
            evaluated_utc TEXT,
            encrypted_meta BLOB
        );

        CREATE INDEX IF NOT EXISTS idx_raw_entries_status_created
            ON raw_entries (eval_status, created_utc);

        CREATE TABLE IF NOT EXISTS evaluations (
            id TEXT PRIMARY KEY,
            entry_id TEXT NOT NULL UNIQUE,
            created_utc TEXT NOT NULL,
            schema_version TEXT NOT NULL,
            model_id TEXT NOT NULL,
            encrypted_payload BLOB NOT NULL,
            FOREIGN KEY (entry_id) REFERENCES raw_entries(id) ON DELETE CASCADE
        );

        CREATE INDEX IF NOT EXISTS idx_evaluations_created
            ON evaluations (created_utc);

        CREATE TABLE IF NOT EXISTS reflections (
            id TEXT PRIMARY KEY,
            created_utc TEXT NOT NULL,
            period_start_utc TEXT NOT NULL,
            period_end_utc TEXT NOT NULL,
            source TEXT NOT NULL CHECK (source IN ('in_app', 'imported')),
            provider_label TEXT NOT NULL,
            encrypted_payload BLOB NOT NULL,
            scope TEXT NOT NULL DEFAULT 'global'
        );

        CREATE INDEX IF NOT EXISTS idx_reflections_created
            ON reflections (created_utc DESC);

        CREATE TABLE IF NOT EXISTS people (
            seq INTEGER PRIMARY KEY AUTOINCREMENT,
            handle TEXT NOT NULL UNIQUE,
            created_utc TEXT NOT NULL,
            deleted_utc TEXT,
            include_in_reflection INTEGER NOT NULL DEFAULT 1,
            encrypted_profile BLOB
        );

        CREATE INDEX IF NOT EXISTS idx_people_handle
            ON people (handle);
        """;

    private readonly MentalPaths _paths;

    public VaultDatabase(MentalPaths paths)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    }

    public MentalPaths Paths => _paths;

    public string ConnectionString => new SqliteConnectionStringBuilder
    {
        DataSource = _paths.VaultDbPath,
        Mode = SqliteOpenMode.ReadWriteCreate,
        Cache = SqliteCacheMode.Private,
        Pooling = false
    }.ToString();

    public SqliteConnection OpenConnection()
    {
        _paths.EnsureDataDirectory();
        var conn = new SqliteConnection(ConnectionString);
        conn.Open();
        ApplyPragmas(conn);
        return conn;
    }

    public void EnsureSchema()
    {
        using var conn = OpenConnection();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = SchemaSql;
            cmd.ExecuteNonQuery();
        }

        EnsureColumn(conn, "raw_entries", "encrypted_meta", "BLOB");
        EnsureColumn(conn, "reflections", "scope", "TEXT NOT NULL DEFAULT 'global'");
    }

    private static void EnsureColumn(SqliteConnection conn, string tableName, string columnName, string columnDefinition)
    {
        using var checkCmd = conn.CreateCommand();
        checkCmd.CommandText = $"PRAGMA table_info({tableName});";
        using var reader = checkCmd.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
                return;
        }
        reader.Close();

        using var alterCmd = conn.CreateCommand();
        alterCmd.CommandText = $"ALTER TABLE {tableName} ADD COLUMN {columnName} {columnDefinition};";
        alterCmd.ExecuteNonQuery();
    }

    public void CheckpointTruncate()
    {
        if (!File.Exists(_paths.VaultDbPath))
            return;
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
        cmd.ExecuteNonQuery();
    }

    private static void ApplyPragmas(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = FULL;
            PRAGMA secure_delete = ON;
            PRAGMA foreign_keys = ON;
            PRAGMA busy_timeout = 5000;
            """;
        cmd.ExecuteNonQuery();
    }
}
