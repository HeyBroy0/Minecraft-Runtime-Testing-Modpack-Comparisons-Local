namespace MCBench.Models;

/// <summary>
/// Declarative experiment plan. It contains data and references only; it never contains
/// executable paths, shell commands, scripts, or free-form Minecraft commands.
/// </summary>
public sealed class ImportPlan
{
    public string Schema { get; set; } = "";
    public ImportPlanMetadata Plan { get; set; } = new();
    public ImportPlanTarget Target { get; set; } = new();
    public List<ImportCandidate> Candidates { get; set; } = [];
    public List<ImportPlanStep> Steps { get; set; } = [];
    public ImportExecutionSettings Execution { get; set; } = new();
    public ImportPlanResults Results { get; set; } = new();
}

public sealed class ImportPlanMetadata
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
}

public sealed class ImportPlanTarget
{
    public string MinecraftVersion { get; set; } = "26.3";
    public int JavaMajor { get; set; } = 25;
    public string? FabricLoaderVersion { get; set; }
}

public sealed class ImportCandidate
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>prism-fabric-client, prism-fabric-server, horizon-client, horizon-server, or calcite-server.</summary>
    public string Runtime { get; set; } = "prism-fabric-client";
    public string? PrismInstanceId { get; set; }
    public List<ModReference> Mods { get; set; } = [];
}

public sealed class ImportPlanStep
{
    public string Id { get; set; } = "";
    public string ProcedureId { get; set; } = "";
    public string ProcedureVersion { get; set; } = "";
    public string WorkloadId { get; set; } = "";
    public List<string> CandidateIds { get; set; } = [];
    public int Repetitions { get; set; } = 5;
    public int WarmupRepetitions { get; set; } = 1;
    public bool ResetBeforeEachRepetition { get; set; } = true;
}

public sealed class ImportExecutionSettings
{
    /// <summary>Only sequential execution is currently supported.</summary>
    public string Mode { get; set; } = "sequential";
    /// <summary>paired-randomized or candidate-major.</summary>
    public string Order { get; set; } = "paired-randomized";
    public int RandomSeed { get; set; } = 20261230;
    public int MaximumDurationMinutes { get; set; } = 120;
    public bool StopOnInvalidObservation { get; set; } = true;
}

public sealed class ImportPlanResults
{
    public List<string> Formats { get; set; } = ["json", "csv"];
    public bool Upload { get; set; }
}

public sealed record ImportPlanValidationResult(
    ImportPlan? Plan,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings,
    int ScheduledExecutions,
    IReadOnlyList<string> MissingCapabilities)
{
    public bool IsValid => Plan is not null && Errors.Count == 0;
    public bool IsRunnable => IsValid && MissingCapabilities.Count == 0;
}

public sealed record ScheduledProcedureExecution(
    int Ordinal,
    int StepOrdinal,
    string StepId,
    string ProcedureId,
    string ProcedureVersion,
    string WorkloadId,
    string CandidateId,
    int Repetition,
    bool IsWarmup,
    bool ResetBeforeExecution,
    string PairBlockId);

public sealed record CompiledImportPlan(
    string PlanId,
    string PlanName,
    int RandomSeed,
    IReadOnlyList<ScheduledProcedureExecution> Executions);
