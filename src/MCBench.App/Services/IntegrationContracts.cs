using System.Net.Http;
using System.Text.Json;
using MCBench.Models;

namespace MCBench.Services;

/// <summary>
/// Owns one target runtime's process/session lifecycle and typed in-runtime controls.
/// Implementations must start only the selected candidate, enforce readiness/timeout rules,
/// and stop gracefully; they must never forcibly terminate Minecraft or a server process.
/// </summary>
public interface IBenchmarkRuntimeAdapter
{
    string Id { get; }
    string Version { get; }
    IReadOnlyCollection<string> RuntimeTargets { get; }
    IReadOnlyCollection<string> SupportedActions { get; }

    /// <summary>
    /// Prepare the candidate before launching its process: provision or verify the selected
    /// instance, stage a fresh declared fixture copy, and apply bounded runtime configuration.
    /// This must not launch the game or modify the immutable installed fixture.
    /// </summary>
    Task PrepareAsync(
        RuntimeAdapterStartContext context,
        CancellationToken cancellationToken);

    Task<IBenchmarkRuntimeSession> StartAsync(
        RuntimeAdapterStartContext context,
        CancellationToken cancellationToken);
}


/// <summary>
/// Contributes a narrow set of typed actions to an already registered runtime. Multiple
/// action adapters may cooperate on the same runtime without competing for process lifecycle.
/// </summary>
public interface IRuntimeActionAdapter
{
    string Id { get; }
    string Version { get; }
    IReadOnlyCollection<string> RuntimeTargets { get; }
    IReadOnlyCollection<string> SupportedActions { get; }

    Task<ProcedureActionResult> ExecuteAsync(
        ProcedureAction action,
        ProcedureActionExecutionContext context,
        IBenchmarkRuntimeSession runtimeSession,
        CancellationToken cancellationToken);
}

/// <summary>
/// A runtime session may expose authenticated, run-scoped channels belonging to installed
/// companion adapters. Endpoint IDs and routes are validated by the runtime session.
/// </summary>
public interface IRuntimeExtensionSession
{
    Task<JsonElement> SendExtensionRequestAsync(
        string extensionId,
        HttpMethod method,
        string relativePath,
        object? body,
        CancellationToken cancellationToken);
}

public interface IBenchmarkRuntimeSession : IAsyncDisposable
{
    int? ProcessId { get; }

    Task ResetBeforeExecutionAsync(
        ProcedureWorkload workload,
        ScheduledProcedureExecution schedule,
        ProcedureActionExecutionContext context,
        CancellationToken cancellationToken);

    Task<ProcedureActionResult> ExecuteActionAsync(
        ProcedureAction action,
        ProcedureActionExecutionContext context,
        CancellationToken cancellationToken);

    Task<AdapterStopResult> StopAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Runs a benchmark engine such as MineBench or a server scenario harness. It is separate from
/// the runtime adapter: the engine defines and performs a workload, while the runtime adapter
/// owns the Minecraft/Horizon/Calcite session.
/// </summary>
public interface IWorkloadEngine
{
    string Id { get; }
    string Version { get; }
    IReadOnlyCollection<string> RuntimeTargets { get; }
    IReadOnlyCollection<string> SupportedActions { get; }

    Task<ProcedureActionResult> ExecuteAsync(
        ProcedureAction action,
        ProcedureActionExecutionContext context,
        IBenchmarkRuntimeSession runtimeSession,
        CancellationToken cancellationToken);
}

/// <summary>
/// Collects measurements independently from the engine performing the workload. The provider
/// starts before the first run-* workload action and stops after the last; this ensures telemetry
/// such as PresentMon overlaps the actual benchmark window rather than running sequentially.
/// </summary>
public interface IMeasurementProvider
{
    string Id { get; }
    string Version { get; }
    IReadOnlyCollection<string> RuntimeTargets { get; }
    IReadOnlyCollection<string> SupportedProfiles { get; }

    Task<IMeasurementSession> StartAsync(
        MeasurementStartContext context,
        IBenchmarkRuntimeSession runtimeSession,
        CancellationToken cancellationToken);
}

public sealed record MeasurementStartContext(
    ProcedureActionExecutionContext Execution,
    ProcedureMeasurement Measurement);

public interface IMeasurementSession : IAsyncDisposable
{
    Task<MeasurementCaptureResult> StopAsync(CancellationToken cancellationToken);
}
