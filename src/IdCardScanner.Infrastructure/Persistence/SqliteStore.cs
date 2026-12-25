using System.Globalization;
using IdCardScanner.Core;
using IdCardScanner.Core.Models;
using Microsoft.Data.Sqlite;

namespace IdCardScanner.Infrastructure.Persistence;

/// <summary>
/// Local SQLite storage for job metadata (JSON documents) and key/value settings.
/// Replaces the prototype's browser localStorage. No network access, no personal records.
/// </summary>
public sealed class SqliteStore
{
    private readonly string _connectionString;
    private readonly object _gate = new();

    public SqliteStore(string databasePath)
    {
        var dir = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath }.ToString();
        Initialize();
    }

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    private void Initialize()
    {
        lock (_gate)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS jobs (
                    id TEXT PRIMARY KEY,
                    updated_at TEXT NOT NULL,
                    is_demo INTEGER NOT NULL DEFAULT 0,
                    data_json TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS settings (
                    key TEXT PRIMARY KEY,
                    value TEXT NOT NULL
                );
                """;
            cmd.ExecuteNonQuery();
        }
    }

    public void UpsertJob(Job job)
    {
        lock (_gate)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO jobs (id, updated_at, is_demo, data_json)
                VALUES ($id, $updated, $demo, $json)
                ON CONFLICT(id) DO UPDATE SET
                    updated_at = excluded.updated_at,
                    is_demo = excluded.is_demo,
                    data_json = excluded.data_json;
                """;
            cmd.Parameters.AddWithValue("$id", job.Id);
            cmd.Parameters.AddWithValue("$updated", job.UpdatedAt);
            cmd.Parameters.AddWithValue("$demo", job.IsDemo ? 1 : 0);
            cmd.Parameters.AddWithValue("$json", JsonDefaults.Serialize(job));
            cmd.ExecuteNonQuery();
        }
    }

    public Job? GetJob(string id)
    {
        lock (_gate)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT data_json FROM jobs WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            var json = cmd.ExecuteScalar() as string;
            if (string.IsNullOrEmpty(json)) return null;
            try { return JsonDefaults.Deserialize<Job>(json); }
            catch { return null; }
        }
    }

    public List<Job> ListJobs()
    {
        lock (_gate)
        {
            var list = new List<Job>();
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT data_json FROM jobs ORDER BY updated_at DESC;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                try
                {
                    var job = JsonDefaults.Deserialize<Job>(reader.GetString(0));
                    if (job != null) list.Add(job);
                }
                catch { /* skip corrupt rows, never crash the library */ }
            }
            return list;
        }
    }

    public int CountJobs()
    {
        lock (_gate)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM jobs;";
            return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }

    public void DeleteJob(string id)
    {
        lock (_gate)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM jobs WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public void ClearJobs()
    {
        lock (_gate)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM jobs;";
            cmd.ExecuteNonQuery();
        }
    }

    public string? GetSetting(string key)
    {
        lock (_gate)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT value FROM settings WHERE key = $key;";
            cmd.Parameters.AddWithValue("$key", key);
            return cmd.ExecuteScalar() as string;
        }
    }

    public void SetSetting(string key, string value)
    {
        lock (_gate)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO settings (key, value) VALUES ($key, $value)
                ON CONFLICT(key) DO UPDATE SET value = excluded.value;
                """;
            cmd.Parameters.AddWithValue("$key", key);
            cmd.Parameters.AddWithValue("$value", value);
            cmd.ExecuteNonQuery();
        }
    }

    public Dictionary<string, string> GetAllSettings()
    {
        lock (_gate)
        {
            var dict = new Dictionary<string, string>();
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT key, value FROM settings;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) dict[reader.GetString(0)] = reader.GetString(1);
            return dict;
        }
    }
}
