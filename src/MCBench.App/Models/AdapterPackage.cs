namespace MCBench.Models;

public sealed class AdapterManifest
{
    public string Schema { get; set; } = "";
    public string Id { get; set; } = "";
    public string Version { get; set; } = "";
    public string Name { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string Description { get; set; } = "";
    public string HostApiVersion { get; set; } = "";
    public string HostIntegrationId { get; set; } = "";
    public List<string> RuntimeTargets { get; set; } = [];
    public List<string> Capabilities { get; set; } = [];
    public AdapterArtifactManifest? Artifact { get; set; }
}

public sealed class AdapterArtifactManifest
{
    public string File { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string Kind { get; set; } = "fabric-mod";
}

public sealed record InstalledAdapterPackage(
    AdapterManifest Manifest,
    string PackageSha256,
    string InstallDirectory,
    bool ArtifactVerified,
    bool HostIntegrationAvailable,
    string Status);

public sealed record AdapterPackageImportResult(
    AdapterManifest Manifest,
    string PackageSha256,
    string InstallDirectory,
    bool ArtifactVerified,
    string Status);
