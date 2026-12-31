namespace MCBench.Models;

public sealed record AdapterMetric(string Name, double Value, string Unit);

/// <summary>
/// A file produced by an adapter. RelativePath is relative to the current execution directory,
/// never an arbitrary path supplied by an Import Plan.
/// </summary>
public sealed record AdapterArtifact(
    string Kind,
    string RelativePath,
    string? MediaType = null,
    string? Sha256 = null);

public sealed record ProcedureActionResult(
    string ActionId,
    bool Completed,
    bool Valid,
    string Status,
    string? Message,
    IReadOnlyList<AdapterMetric> Metrics,
    IReadOnlyList<AdapterArtifact> Artifacts,
    string HandlerId = "",
    string HandlerVersion = "");

public sealed record AdapterStopResult(bool Graceful, string? Message);

public sealed record MeasurementCaptureResult(
    bool Completed,
    bool Valid,
    string Status,
    string? Message,
    DateTimeOffset StartedUtc,
    DateTimeOffset CompletedUtc,
    IReadOnlyList<AdapterMetric> Metrics,
    IReadOnlyList<AdapterArtifact> Artifacts);

public sealed record MeasurementExecutionRecord(
    string ProviderId,
    string ProviderVersion,
    string Profile,
    DateTimeOffset StartedUtc,
    DateTimeOffset CompletedUtc,
    bool Valid,
    string Status,
    string? Message,
    IReadOnlyList<AdapterMetric> Metrics,
    IReadOnlyList<AdapterArtifact> Artifacts);

public sealed record RuntimeAdapterStartContext(
    ProcedureActionExecutionContext Execution);

public sealed record ProcedureFixtureExecutionSource(
    string Id,
    string FilePath,
    string Sha256,
    string MinecraftVersion,
    int? DataVersion,
    string? WorldFolderName);

public sealed record ProcedureActionExecutionContext(
    string RunId,
    string RunDirectory,
    string ExecutionDirectory,
    ImportPlan Plan,
    ImportCandidate Candidate,
    ProcedureWorkload Workload,
    ScheduledProcedureExecution Schedule,
    IReadOnlyDictionary<string, ProcedureFixtureExecutionSource> Fixtures,
    IProgress<string>? Progress);

public sealed record ProcedureExecutionRecord(
    int Ordinal,
    string StepId,
    string ProcedureId,
    string ProcedureVersion,
    string WorkloadId,
    string CandidateId,
    string CandidateName,
    string Runtime,
    int Repetition,
    bool IsWarmup,
    string RuntimeAdapterId,
    string RuntimeAdapterVersion,
    int? ProcessId,
    DateTimeOffset StartedUtc,
    DateTimeOffset CompletedUtc,
    bool Valid,
    bool GracefulShutdownConfirmed,
    string? Failure,
    IReadOnlyList<ProcedureActionResult> Actions,
    IReadOnlyList<MeasurementExecutionRecord> Measurements);

public sealed record ImportPlanRunReport(
    string RunId,
    string PlanId,
    string PlanName,
    string Status,
    DateTimeOffset StartedUtc,
    DateTimeOffset CompletedUtc,
    string ResultsDirectory,
    IReadOnlyList<ProcedureExecutionRecord> Executions,
    IReadOnlyList<string> Warnings);

public sealed record ImportPlanExecutionPreflightResult(
    ImportPlanValidationResult Validation,
    IReadOnlyList<string> MissingAdapters)
{
    public bool IsRunnable =>
        Validation.IsValid &&
        Validation.MissingCapabilities.Count == 0 &&
        MissingAdapters.Count == 0;
}
