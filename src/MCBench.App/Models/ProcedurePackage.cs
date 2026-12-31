namespace MCBench.Models;

public sealed class ProcedureManifest
{
    public string Schema { get; set; } = "";
    public string Id { get; set; } = "";
    public string Version { get; set; } = "";
    public string Name { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string Description { get; set; } = "";
    public List<string> MinecraftVersions { get; set; } = [];
    public List<ProcedureFixture> Fixtures { get; set; } = [];
    public List<ProcedureWorkload> Workloads { get; set; } = [];
}

public sealed class ProcedureFixture
{
    public string Id { get; set; } = "";
    /// <summary>Package-relative fixture archive path, currently fixtures/&lt;id&gt;.zip or .mcworld.</summary>
    public string File { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string MinecraftVersion { get; set; } = "";
    public int? DataVersion { get; set; }
}

public sealed class ProcedureWorkload
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Domain { get; set; } = "";
    public string Description { get; set; } = "";
    public List<string> RuntimeTargets { get; set; } = [];
    public string? FixtureId { get; set; }
    public List<string> RequiredCapabilities { get; set; } = [];
    public List<ProcedureMeasurement> Measurements { get; set; } = [];
    public List<ProcedureAction> Actions { get; set; } = [];
}

public sealed class ProcedureMeasurement
{
    public string Provider { get; set; } = "";
    public string Profile { get; set; } = "";
    /// <summary>Required only by network-traffic: loopback or lan.</summary>
    public string? Topology { get; set; }
    /// <summary>Optional measurement window limit in seconds, 5-600.</summary>
    public int? DurationSeconds { get; set; }
}

public sealed class ProcedureAction
{
    public string Id { get; set; } = "";
    public string Action { get; set; } = "";
    public string? FixtureId { get; set; }
    public int? X { get; set; }
    public int? Y { get; set; }
    public int? Z { get; set; }
    public string? ExpectedBlock { get; set; }
    public string? ExpectedState { get; set; }
    public string? ResultingState { get; set; }
    public int? ExpectedCount { get; set; }
    public string? EntityType { get; set; }
    public int? Ticks { get; set; }
    public int? DurationSeconds { get; set; }
    public int? TimeoutSeconds { get; set; }
    public string? SuiteId { get; set; }
    public string? ScenarioId { get; set; }
    public string? CameraPreset { get; set; }
    public int? ConcurrentClients { get; set; }
    public int? PayloadBytes { get; set; }
}

public sealed record InstalledProcedure(
    ProcedureManifest Manifest,
    string PackageSha256,
    string InstallDirectory,
    IReadOnlyList<string> MissingCapabilities)
{
    public bool IsRunnable => MissingCapabilities.Count == 0;
}

public sealed record ProcedureImportResult(
    ProcedureManifest Manifest,
    string PackageSha256,
    string InstallDirectory);
