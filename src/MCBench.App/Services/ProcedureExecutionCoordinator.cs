using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MCBench.Models;

namespace MCBench.Services;

/// <summary>
/// Executes a compiled Import Plan sequentially through registered runtime adapters,
/// workload engines, and measurement providers. It refuses to run when any required
/// capability or integration route is missing.
/// </summary>
public sealed class ProcedureExecutionCoordinator(
    ImportPlanService planService,
    ImportPlanCompiler compiler,
    ProcedureRegistry procedures,
    BenchmarkAdapterRegistry adapters,
    PortablePaths paths,
    ResultsStore resultsStore)
{
    private static readonly TimeSpan GracefulStopTimeout = TimeSpan.FromSeconds(20);
    private readonly SemaphoreSlim _runGate = new(1, 1);

    public ImportPlanExecutionPreflightResult Preflight(ImportPlan plan)
    {
        var validation = planService.Validate(plan);
        if (!validation.IsValid || validation.Plan is null)
            return new ImportPlanExecutionPreflightResult(validation, []);

        var missing = new HashSet<string>(StringComparer.Ordinal);
        var candidateById = plan.Candidates.ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);

        foreach (var step in plan.Steps)
        {
            if (!procedures.TryGetProcedure(step.ProcedureId, step.ProcedureVersion, out var installed) ||
                installed is null)
                continue;

            var workload = installed.Manifest.Workloads.FirstOrDefault(w =>
                string.Equals(w.Id, step.WorkloadId, StringComparison.OrdinalIgnoreCase));
            if (workload is null)
                continue;

            var selectedIds = step.CandidateIds.Count == 0
                ? plan.Candidates.Select(c => c.Id)
                : step.CandidateIds;

            foreach (var candidateId in selectedIds)
            {
                if (!candidateById.TryGetValue(candidateId, out var candidate))
                    continue;

                if (!adapters.TryGetRuntimeAdapter(candidate.Runtime, out _))
                {
                    missing.Add($"No runtime adapter is registered for '{candidate.Runtime}' (candidate '{candidate.Id}').");
                    continue;
                }

                foreach (var action in workload.Actions)
                {
                    if (!adapters.SupportsAction(action.Action, candidate.Runtime))
                    {
                        var kind = action.Action.StartsWith("run-", StringComparison.Ordinal)
                            ? "workload engine"
                            : "runtime adapter action";
                        missing.Add($"No {kind} is registered for action '{action.Action}' on runtime '{candidate.Runtime}'.");
                    }
                }

                foreach (var measurement in workload.Measurements)
                {
                    if (!adapters.SupportsMeasurement(
                            measurement.Provider, measurement.Profile, candidate.Runtime))
                    {
                        missing.Add(
                            $"No measurement provider '{measurement.Provider}' with profile '{measurement.Profile}' is registered for runtime '{candidate.Runtime}'.");
                    }
                }
            }
        }

        return new ImportPlanExecutionPreflightResult(
            validation,
            missing.OrderBy(x => x, StringComparer.Ordinal).ToArray());
    }

    public async Task<ImportPlanRunReport> RunAsync(
        ImportPlan plan,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var preflight = Preflight(plan);
        if (!preflight.IsRunnable)
        {
            var details = preflight.Validation.Errors
                .Concat(preflight.Validation.MissingCapabilities.Select(x => $"Missing capability: {x}"))
                .Concat(preflight.MissingAdapters.Select(x => $"Missing integration: {x}"));
            throw new InvalidOperationException(
                "Import Plan is not executable in this application build:" +
                Environment.NewLine + string.Join(Environment.NewLine, details));
        }

        if (!await _runGate.WaitAsync(0, cancellationToken))
            throw new InvalidOperationException("An Import Plan execution is already running. Concurrent benchmark runs are disabled.");

        try
        {
            var compiled = compiler.Compile(plan);
            var started = DateTimeOffset.UtcNow;
            var runId = $"{started:yyyyMMddTHHmmssfffZ}-{Guid.NewGuid():N}";
            var runDirectory = Path.Combine(paths.ResultsDirectory, runId);
            Directory.CreateDirectory(runDirectory);

            await WriteJsonAsync(
                Path.Combine(runDirectory, "plan.json"),
                plan,
                CancellationToken.None);
            await resultsStore.StartImportPlanRunAsync(
                runId, plan, started, runDirectory, CancellationToken.None);

            var candidateById = plan.Candidates.ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);
            var records = new List<ProcedureExecutionRecord>();
            var warnings = new List<string>();
            var status = "completed";

            using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            budget.CancelAfter(TimeSpan.FromMinutes(plan.Execution.MaximumDurationMinutes));

            try
            {
                foreach (var scheduled in compiled.Executions)
                {
                    budget.Token.ThrowIfCancellationRequested();

                    if (!procedures.TryGetProcedure(scheduled.ProcedureId, scheduled.ProcedureVersion, out var installed) ||
                        installed is null)
                        throw new InvalidOperationException(
                            $"Procedure '{scheduled.ProcedureId}' version '{scheduled.ProcedureVersion}' failed integrity verification during execution.");

                    var workload = installed.Manifest.Workloads.FirstOrDefault(w =>
                        string.Equals(w.Id, scheduled.WorkloadId, StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidOperationException($"Workload '{scheduled.WorkloadId}' is no longer installed.");

                    var candidate = candidateById[scheduled.CandidateId];
                    if (!adapters.TryGetRuntimeAdapter(candidate.Runtime, out var runtimeAdapter) || runtimeAdapter is null)
                        throw new InvalidOperationException($"Runtime adapter for '{candidate.Runtime}' was removed before execution.");

                    var executionDirectory = Path.Combine(runDirectory, $"execution-{scheduled.Ordinal:D5}");
                    Directory.CreateDirectory(executionDirectory);

                    progress?.Report(
                        $"Execution {scheduled.Ordinal}/{compiled.Executions.Count}: {workload.Name} on '{candidate.Name}' " +
                        $"({(scheduled.IsWarmup ? "warm-up" : "measured")} repetition {scheduled.Repetition}).");

                    var fixtureSources = installed.Manifest.Fixtures.ToDictionary(
                        fixture => fixture.Id,
                        fixture => new ProcedureFixtureExecutionSource(
                            fixture.Id,
                            Path.GetFullPath(Path.Combine(
                                installed.InstallDirectory,
                                fixture.File.Replace('/', Path.DirectorySeparatorChar))),
                            fixture.Sha256,
                            fixture.MinecraftVersion,
                            fixture.DataVersion,
                            fixture.WorldFolderName),
                        StringComparer.OrdinalIgnoreCase);

                    var context = new ProcedureActionExecutionContext(
                        runId,
                        runDirectory,
                        executionDirectory,
                        plan,
                        candidate,
                        workload,
                        scheduled,
                        fixtureSources,
                        progress);

                    var record = await ExecuteOneAsync(
                        runtimeAdapter,
                        workload,
                        scheduled,
                        candidate,
                        context,
                        plan.Execution.StopOnInvalidObservation,
                        progress,
                        budget.Token);

                    records.Add(record);
                    await WriteJsonAsync(
                        Path.Combine(executionDirectory, "execution.json"),
                        record,
                        CancellationToken.None);

                    if (!string.IsNullOrWhiteSpace(record.Failure))
                    {
                        if (budget.IsCancellationRequested)
                            throw new OperationCanceledException(budget.Token);

                        warnings.Add(
                            $"Execution {scheduled.Ordinal} ({scheduled.StepId}/{scheduled.CandidateId}) failed: {record.Failure}");
                        throw new InvalidOperationException(record.Failure);
                    }

                    if (!record.Valid)
                        warnings.Add(
                            $"Execution {scheduled.Ordinal} was completed but marked invalid. It remains in raw output and must not be used in aggregate comparison.");
                }
            }
            catch (OperationCanceledException)
            {
                status = "cancelled";
                warnings.Add("Import Plan execution was cancelled or reached its configured time budget. Active measurement and runtime sessions were asked to stop gracefully.");
            }
            catch (Exception ex)
            {
                status = "failed";
                warnings.Add(ex.Message);
            }

            var completed = DateTimeOffset.UtcNow;
            var report = new ImportPlanRunReport(
                runId,
                plan.Plan.Id,
                plan.Plan.Name,
                status,
                started,
                completed,
                runDirectory,
                records,
                warnings);

            await WriteJsonAsync(Path.Combine(runDirectory, "result.json"), report, CancellationToken.None);
            await File.WriteAllTextAsync(
                Path.Combine(runDirectory, "metrics.csv"),
                BuildMetricsCsv(records),
                new UTF8Encoding(false),
                CancellationToken.None);
            await resultsStore.CompleteImportPlanRunAsync(report, CancellationToken.None);

            progress?.Report($"Import Plan {status}. Results saved to {runDirectory}.");
            return report;
        }
        finally
        {
            _runGate.Release();
        }
    }

    private sealed record ActiveMeasurement(
        ProcedureMeasurement Declaration,
        IMeasurementProvider Provider,
        IMeasurementSession Session,
        DateTimeOffset StartedUtc);

    private async Task<ProcedureExecutionRecord> ExecuteOneAsync(
        IBenchmarkRuntimeAdapter runtimeAdapter,
        ProcedureWorkload workload,
        ScheduledProcedureExecution scheduled,
        ImportCandidate candidate,
        ProcedureActionExecutionContext context,
        bool stopOnInvalidObservation,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        var started = DateTimeOffset.UtcNow;
        IBenchmarkRuntimeSession? session = null;
        var actionResults = new List<ProcedureActionResult>();
        var measurementResults = new List<MeasurementExecutionRecord>();
        var activeMeasurements = new List<ActiveMeasurement>();
        var shutdownConfirmed = false;
        int? processId = null;
        string? failure = null;

        var workloadActionIndexes = workload.Actions
            .Select((action, index) => (action, index))
            .Where(item => item.action.Action.StartsWith("run-", StringComparison.Ordinal))
            .Select(item => item.index)
            .ToArray();
        var firstWorkloadAction = workloadActionIndexes.Length == 0 ? -1 : workloadActionIndexes[0];
        var lastWorkloadAction = workloadActionIndexes.Length == 0 ? -1 : workloadActionIndexes[^1];

        async Task StartMeasurementsAsync()
        {
            foreach (var declaration in workload.Measurements)
            {
                if (!adapters.TryGetMeasurementProvider(
                        declaration.Provider,
                        declaration.Profile,
                        candidate.Runtime,
                        out var provider) || provider is null)
                    throw new InvalidOperationException(
                        $"Measurement provider '{declaration.Provider}' profile '{declaration.Profile}' is no longer registered for runtime '{candidate.Runtime}'.");

                var providerStarted = DateTimeOffset.UtcNow;
                var providerSession = await provider.StartAsync(
                    new MeasurementStartContext(context, declaration),
                    session!,
                    cancellationToken);

                activeMeasurements.Add(new ActiveMeasurement(
                    declaration,
                    provider,
                    providerSession,
                    providerStarted));

                progress?.Report(
                    $"  Started measurement provider {provider.Id}/{declaration.Profile} ({provider.Version}).");
            }
        }

        async Task StopMeasurementsAsync()
        {
            foreach (var active in activeMeasurements.ToArray().Reverse())
            {
                MeasurementCaptureResult? capture = null;
                string? providerFailure = null;
                try
                {
                    using var stopBudget = new CancellationTokenSource(GracefulStopTimeout);
                    capture = await active.Session.StopAsync(stopBudget.Token);

                    if (capture.Metrics.Count > 1000 || capture.Artifacts.Count > 256)
                        throw new InvalidDataException(
                            $"Measurement provider '{active.Provider.Id}' returned too many metrics or artifacts.");
                    ValidateMetrics(capture.Metrics, $"measurement provider '{active.Provider.Id}'");

                    var verifiedArtifacts = VerifyArtifacts(context.ExecutionDirectory, capture.Artifacts);
                    var completedAt = capture.CompletedUtc == default
                        ? DateTimeOffset.UtcNow
                        : capture.CompletedUtc;
                    measurementResults.Add(new MeasurementExecutionRecord(
                        active.Provider.Id,
                        active.Provider.Version,
                        active.Declaration.Profile,
                        capture.StartedUtc == default ? active.StartedUtc : capture.StartedUtc,
                        completedAt,
                        capture.Completed && capture.Valid,
                        capture.Status,
                        capture.Message,
                        capture.Metrics,
                        verifiedArtifacts));

                    if (!capture.Completed)
                        providerFailure = capture.Message ??
                            $"Measurement provider '{active.Provider.Id}' did not complete.";
                    else if (!capture.Valid && stopOnInvalidObservation)
                        providerFailure = capture.Message ??
                            $"Measurement provider '{active.Provider.Id}' marked the observation invalid.";

                    progress?.Report(
                        $"  Measurement {active.Provider.Id}/{active.Declaration.Profile}: {capture.Status}" +
                        (capture.Valid ? "" : " (invalid observation)"));
                }
                catch (Exception ex)
                {
                    providerFailure = $"Measurement provider '{active.Provider.Id}' failed: {ex.Message}";
                    measurementResults.Add(new MeasurementExecutionRecord(
                        active.Provider.Id,
                        active.Provider.Version,
                        active.Declaration.Profile,
                        active.StartedUtc,
                        DateTimeOffset.UtcNow,
                        false,
                        "failed",
                        providerFailure,
                        [],
                        []));
                }
                finally
                {
                    try
                    {
                        await active.Session.DisposeAsync();
                    }
                    catch (Exception ex)
                    {
                        providerFailure ??=
                            $"Measurement provider '{active.Provider.Id}' cleanup failed: {ex.Message}";
                    }
                    activeMeasurements.Remove(active);
                }

                if (providerFailure is not null)
                    failure ??= providerFailure;
            }
        }

        try
        {
            var startContext = new RuntimeAdapterStartContext(context);
            await runtimeAdapter.PrepareAsync(startContext, cancellationToken);

            session = await runtimeAdapter.StartAsync(
                startContext,
                cancellationToken);

            processId = session.ProcessId;

            if (scheduled.ResetBeforeExecution)
            {
                await session.ResetBeforeExecutionAsync(
                    workload,
                    scheduled,
                    context,
                    cancellationToken);
            }

            for (var actionIndex = 0; actionIndex < workload.Actions.Count; actionIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var action = workload.Actions[actionIndex];

                if (!scheduled.IsWarmup &&
                    actionIndex == firstWorkloadAction &&
                    workload.Measurements.Count > 0)
                    await StartMeasurementsAsync();

                ProcedureActionResult result;
                string handlerId;
                string handlerVersion;
                if (adapters.TryGetWorkloadEngine(action.Action, candidate.Runtime, out var engine) &&
                    engine is not null)
                {
                    result = await engine.ExecuteAsync(action, context, session, cancellationToken);
                    handlerId = engine.Id;
                    handlerVersion = engine.Version;
                }
                else if (adapters.TryGetRuntimeActionAdapter(action.Action, candidate.Runtime, out var actionAdapter) &&
                         actionAdapter is not null)
                {
                    result = await actionAdapter.ExecuteAsync(action, context, session, cancellationToken);
                    handlerId = actionAdapter.Id;
                    handlerVersion = actionAdapter.Version;
                }
                else
                {
                    result = await session.ExecuteActionAsync(action, context, cancellationToken);
                    handlerId = runtimeAdapter.Id;
                    handlerVersion = runtimeAdapter.Version;
                }

                if (!string.Equals(result.ActionId, action.Id, StringComparison.Ordinal))
                    throw new InvalidDataException(
                        $"Adapter returned action ID '{result.ActionId}' for requested action '{action.Id}'.");

                if (result.Metrics.Count > 1000 || result.Artifacts.Count > 256)
                    throw new InvalidDataException($"Action '{action.Id}' returned too many metrics or artifacts.");
                ValidateMetrics(result.Metrics, $"action '{action.Id}'");

                result = result with
                {
                    Artifacts = VerifyArtifacts(context.ExecutionDirectory, result.Artifacts),
                    HandlerId = handlerId,
                    HandlerVersion = handlerVersion
                };
                actionResults.Add(result);

                progress?.Report(
                    $"  {action.Id}: {result.Status}{(result.Valid ? "" : " (invalid observation)")}");

                if (!result.Completed)
                    throw new InvalidOperationException(
                        result.Message ?? $"Action '{action.Id}' did not complete successfully.");

                if (!result.Valid && stopOnInvalidObservation)
                    throw new InvalidOperationException(
                        result.Message ?? $"Action '{action.Id}' marked the observation invalid; the plan stops on invalid observations.");

                if (!scheduled.IsWarmup &&
                    actionIndex == lastWorkloadAction &&
                    activeMeasurements.Count > 0)
                {
                    await StopMeasurementsAsync();
                    if (failure is not null)
                        throw new InvalidOperationException(failure);
                }
            }
        }
        catch (Exception ex)
        {
            failure ??= ex.Message;
        }
        finally
        {
            // Provider sessions are closed before the runtime, so a collector can still query
            // the target process while it finalizes its output.
            await StopMeasurementsAsync();

            if (session is not null)
            {
                try
                {
                    using var stopBudget = new CancellationTokenSource(GracefulStopTimeout);
                    var stop = await session.StopAsync(stopBudget.Token);
                    shutdownConfirmed = stop.Graceful;
                    if (!stop.Graceful)
                        failure ??= stop.Message ??
                            "Runtime adapter did not confirm graceful shutdown; no later candidate was launched.";
                }
                catch (Exception ex)
                {
                    failure ??= $"Runtime adapter shutdown failed: {ex.Message}";
                }

                try
                {
                    await session.DisposeAsync();
                }
                catch (Exception ex)
                {
                    failure ??= $"Runtime adapter cleanup failed: {ex.Message}";
                }
            }
        }

        var completed = DateTimeOffset.UtcNow;
        var valid = failure is null &&
                    actionResults.All(action => action.Valid) &&
                    measurementResults.All(measurement => measurement.Valid);

        return new ProcedureExecutionRecord(
            scheduled.Ordinal,
            scheduled.StepId,
            scheduled.ProcedureId,
            scheduled.ProcedureVersion,
            scheduled.WorkloadId,
            scheduled.CandidateId,
            candidate.Name,
            candidate.Runtime,
            scheduled.Repetition,
            scheduled.IsWarmup,
            runtimeAdapter.Id,
            runtimeAdapter.Version,
            processId,
            started,
            completed,
            valid,
            shutdownConfirmed,
            failure,
            actionResults,
            measurementResults);
    }

    private static void ValidateMetrics(
        IReadOnlyList<AdapterMetric> metrics,
        string source)
    {
        if (metrics.Any(metric =>
                string.IsNullOrWhiteSpace(metric.Name) ||
                metric.Name.Length > 120 ||
                metric.Unit is null ||
                metric.Unit.Length > 40 ||
                !double.IsFinite(metric.Value)))
            throw new InvalidDataException($"{source} returned an invalid metric name, unit, or non-finite value.");
    }

    private static IReadOnlyList<AdapterArtifact> VerifyArtifacts(
        string executionDirectory,
        IReadOnlyList<AdapterArtifact> artifacts)
    {
        var verified = new List<AdapterArtifact>();
        var root = Path.GetFullPath(executionDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
            Path.DirectorySeparatorChar;

        foreach (var artifact in artifacts)
        {
            if (string.IsNullOrWhiteSpace(artifact.RelativePath) || Path.IsPathRooted(artifact.RelativePath))
                throw new InvalidDataException("Adapters must return artifact paths relative to the current execution directory.");

            var fullPath = Path.GetFullPath(Path.Combine(executionDirectory, artifact.RelativePath));
            if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Adapter artifact '{artifact.RelativePath}' escapes its execution directory.");

            var currentPath = Path.GetFullPath(executionDirectory);
            var relativePath = Path.GetRelativePath(currentPath, fullPath);
            foreach (var segment in relativePath.Split(
                         [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                         StringSplitOptions.RemoveEmptyEntries))
            {
                currentPath = Path.Combine(currentPath, segment);
                if (File.Exists(currentPath) || Directory.Exists(currentPath))
                {
                    if ((File.GetAttributes(currentPath) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException($"Adapter artifact '{artifact.RelativePath}' traverses a symbolic link or reparse point.");
                }
            }

            if (!File.Exists(fullPath))
                throw new FileNotFoundException($"Adapter-declared artifact '{artifact.RelativePath}' was not created.", fullPath);

            var actualHash = ComputeSha256(fullPath);
            if (!string.IsNullOrWhiteSpace(artifact.Sha256) &&
                !string.Equals(actualHash, artifact.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Adapter artifact '{artifact.RelativePath}' failed SHA-256 verification.");

            verified.Add(artifact with { Sha256 = actualHash });
        }

        return verified;
    }

    private static string BuildMetricsCsv(IEnumerable<ProcedureExecutionRecord> executions)
    {
        var builder = new StringBuilder();
        builder.AppendLine(
            "execution_ordinal,step_id,procedure_id,workload_id,candidate_id,repetition,is_warmup,metric_valid,execution_valid,source_type,source_id,source_version,metric_name,value,unit");

        foreach (var execution in executions.Where(item => !item.IsWarmup))
        {
            foreach (var action in execution.Actions)
            {
                foreach (var metric in action.Metrics)
                {
                    AppendMetric(
                        builder, execution, action.Valid, "action",
                        $"{action.HandlerId}/{action.ActionId}", action.HandlerVersion, metric);
                }
            }

            foreach (var measurement in execution.Measurements)
            {
                foreach (var metric in measurement.Metrics)
                {
                    AppendMetric(
                        builder,
                        execution,
                        measurement.Valid,
                        "measurement",
                        $"{measurement.ProviderId}/{measurement.Profile}",
                        measurement.ProviderVersion,
                        metric);
                }
            }
        }

        return builder.ToString();
    }

    private static void AppendMetric(
        StringBuilder builder,
        ProcedureExecutionRecord execution,
        bool metricValid,
        string sourceType,
        string sourceId,
        string sourceVersion,
        AdapterMetric metric)
    {
        builder.Append(Csv(execution.Ordinal.ToString(CultureInfo.InvariantCulture))).Append(',')
            .Append(Csv(execution.StepId)).Append(',')
            .Append(Csv(execution.ProcedureId)).Append(',')
            .Append(Csv(execution.WorkloadId)).Append(',')
            .Append(Csv(execution.CandidateId)).Append(',')
            .Append(Csv(execution.Repetition.ToString(CultureInfo.InvariantCulture))).Append(',')
            .Append("false").Append(',')
            .Append(metricValid ? "true" : "false").Append(',')
            .Append(execution.Valid ? "true" : "false").Append(',')
            .Append(Csv(sourceType)).Append(',')
            .Append(Csv(sourceId)).Append(',')
            .Append(Csv(sourceVersion)).Append(',')
            .Append(Csv(metric.Name)).Append(',')
            .Append(Csv(metric.Value.ToString("R", CultureInfo.InvariantCulture))).Append(',')
            .Append(Csv(metric.Unit)).AppendLine();
    }

    private static string Csv(string value) =>
        "\"" + value.Replace("\"", "\"\"") + "\"";

    private static string ComputeSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static async Task WriteJsonAsync<T>(
        string path,
        T value,
        CancellationToken cancellationToken)
    {
        await File.WriteAllTextAsync(
            path,
            JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }),
            new UTF8Encoding(false),
            cancellationToken);
    }
}
