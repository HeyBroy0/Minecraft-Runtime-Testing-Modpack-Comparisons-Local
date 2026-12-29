namespace MCBench.Models;

public sealed class ModuleManifest
{
    public string Schema { get; set; } = "";
    public string Id { get; set; } = "";
    public string Version { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string MinecraftVersion { get; set; } = "";
    public string Loader { get; set; } = "";
    public string Adapter { get; set; } = "";
    public string? License { get; set; }
    public string? Source { get; set; }
}

public sealed record ModuleImportResult(
    ModuleManifest Manifest,
    string PackageSha256,
    string InstallDirectory);
