namespace MCBench.Models;

public sealed class ExperimentBundleManifest
{
    public string Schema { get; set; } = "";
    public string Id { get; set; } = "";
    public string Version { get; set; } = "";
    public string Name { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string Description { get; set; } = "";

    // v1 compatibility: one adapter at adapter/adapter.json.
    public string AdapterManifestPath { get; set; } = "";

    // v2: one or more independently versioned adapters at adapters/<name>/adapter.json.
    public List<string> AdapterManifestPaths { get; set; } = [];

    public string ProcedureManifestPath { get; set; } = "";
    public string ImportPlanPath { get; set; } = "";
    public List<string> FixturePaths { get; set; } = [];
}

public sealed record InstalledExperimentBundle(
    ExperimentBundleManifest Manifest,
    string PackageSha256,
    string InstallDirectory,
    string AdapterId,
    string AdapterVersion,
    string ProcedureId,
    string ProcedureVersion,
    string ImportPlanPath,
    bool PlanStructurallyValid,
    string RuntimeStatus);

public sealed record ExperimentBundleImportResult(
    ExperimentBundleManifest Manifest,
    string PackageSha256,
    string InstallDirectory,
    AdapterPackageImportResult Adapter,
    ProcedureImportResult Procedure,
    string ImportPlanPath,
    int ScheduledExecutions,
    IReadOnlyList<string> MissingCapabilities,
    IReadOnlyList<AdapterPackageImportResult> AdditionalAdapters)
{
    public IReadOnlyList<AdapterPackageImportResult> Adapters =>
        new[] { Adapter }.Concat(AdditionalAdapters).ToArray();
}
