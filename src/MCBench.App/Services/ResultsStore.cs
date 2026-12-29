using Microsoft.Data.Sqlite;

namespace MCBench.Services;

public sealed class ResultsStore(string databasePath)
{
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);

        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString());

        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA foreign_keys = ON;

            CREATE TABLE IF NOT EXISTS benchmark_runs (
                run_id TEXT PRIMARY KEY NOT NULL,
                benchmark_id TEXT NOT NULL,
                plan_name TEXT NOT NULL,
                plan_path TEXT NOT NULL,
                plan_sha256 TEXT NOT NULL,
                source_commit TEXT,
                status TEXT NOT NULL,
                started_utc TEXT NOT NULL,
                completed_utc TEXT,
                environment_json TEXT,
                summary_json TEXT
            );

            CREATE INDEX IF NOT EXISTS ix_benchmark_runs_benchmark_id
                ON benchmark_runs (benchmark_id);

            CREATE TABLE IF NOT EXISTS run_artifacts (
                artifact_id INTEGER PRIMARY KEY AUTOINCREMENT,
                run_id TEXT NOT NULL,
                kind TEXT NOT NULL,
                relative_path TEXT NOT NULL,
                sha256 TEXT,
                FOREIGN KEY(run_id) REFERENCES benchmark_runs(run_id)
            );

            CREATE TABLE IF NOT EXISTS installed_modules (
                module_id TEXT NOT NULL,
                version TEXT NOT NULL,
                package_sha256 TEXT NOT NULL,
                installed_utc TEXT NOT NULL,
                enabled INTEGER NOT NULL DEFAULT 1,
                PRIMARY KEY(module_id, version)
            );
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
