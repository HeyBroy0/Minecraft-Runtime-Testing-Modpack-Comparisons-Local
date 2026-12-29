using System.Security.Cryptography;
using System.Text.Json;
using MCBench.Models;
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
            PRAGMA busy_timeout = 5000;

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

    public async Task SaveRunAsync(
        BenchmarkRunReport report,
        string jsonPath,
        string csvPath,
        string planSnapshotPath,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString());
        await connection.OpenAsync(cancellationToken);

        using var transaction = connection.BeginTransaction();
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT OR REPLACE INTO benchmark_runs
                (run_id, benchmark_id, plan_name, plan_path, plan_sha256, source_commit,
                 status, started_utc, completed_utc, environment_json, summary_json)
                VALUES
                ($runId, $benchmarkId, $planName, $planPath, $planSha256, NULL,
                 $status, $startedUtc, $completedUtc, $environmentJson, $summaryJson);
                """;
            command.Parameters.AddWithValue("$runId", report.RunId);
            command.Parameters.AddWithValue("$benchmarkId", report.BenchmarkId);
            command.Parameters.AddWithValue("$planName", report.PlanName);
            command.Parameters.AddWithValue("$planPath", report.PlanPath);
            command.Parameters.AddWithValue("$planSha256", report.PlanSha256);
            command.Parameters.AddWithValue("$status", report.Status);
            command.Parameters.AddWithValue("$startedUtc", report.StartedUtc.ToString("O"));
            command.Parameters.AddWithValue("$completedUtc", report.CompletedUtc?.ToString("O") ?? (object)DBNull.Value);
            command.Parameters.AddWithValue("$environmentJson", JsonSerializer.Serialize(report.Environment));
            command.Parameters.AddWithValue("$summaryJson", JsonSerializer.Serialize(new
            {
                observationCount = report.Observations.Count,
                warningCount = report.Warnings.Count,
                report.ResultsDirectory
            }));
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        foreach (var artifact in new[] {
                     (Kind: "result-json", Path: jsonPath),
                     (Kind: "observations-csv", Path: csvPath),
                     (Kind: "plan-snapshot", Path: planSnapshotPath)
                 })
        {
            var bytes = await File.ReadAllBytesAsync(artifact.Path, cancellationToken);
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO run_artifacts (run_id, kind, relative_path, sha256)
                VALUES ($runId, $kind, $path, $sha256);
                """;
            command.Parameters.AddWithValue("$runId", report.RunId);
            command.Parameters.AddWithValue("$kind", artifact.Kind);
            command.Parameters.AddWithValue("$path",
                Path.Combine(Path.GetFileName(report.ResultsDirectory), Path.GetFileName(artifact.Path)).Replace('\\', '/'));
            command.Parameters.AddWithValue("$sha256", Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        transaction.Commit();
    }
}
