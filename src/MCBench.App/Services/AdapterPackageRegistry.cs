using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using MCBench.Models;

namespace MCBench.Services;

/// <summary>
/// Installs signed-by-hash adapter descriptors and optional Fabric companion JARs.
/// It never loads imported .NET assemblies, scripts, or native executables into MCBench.
/// A verified companion JAR is data until a reviewed host integration installs it in a game instance.
/// </summary>
public sealed class AdapterPackageRegistry(PortablePaths paths)
{
    public const string PrismFabricControlHostIntegrationId = "mcbench.prism-fabric-client-control";
    public const string PrismFabricGameTickHostIntegrationId = "mcbench.fabric-game-tick-wait";
    private const long MaximumArchiveBytes = 160L * 1024 * 1024;
    private const long MaximumArtifactBytes = 128L * 1024 * 1024;
    private const int MaximumEntries = 8;
    private static readonly Regex IdPattern = new("^[a-z0-9][a-z0-9._-]{1,63}$", RegexOptions.Compiled);
    private static readonly Regex ShaPattern = new("^[0-9a-fA-F]{64}$", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true
    };

    public IReadOnlyList<InstalledAdapterPackage> GetInstalledPackages()
    {
        if (!Directory.Exists(paths.AdaptersDirectory))
            return [];

        var installed = new List<InstalledAdapterPackage>();
        foreach (var idDirectory in Directory.EnumerateDirectories(paths.AdaptersDirectory))
        {
            if (IsReparsePoint(idDirectory))
                continue;
            foreach (var versionDirectory in Directory.EnumerateDirectories(idDirectory))
            {
                if (IsReparsePoint(versionDirectory))
                    continue;
                try
                {
                    var manifestPath = Path.Combine(versionDirectory, "adapter.json");
                    var packageHashPath = Path.Combine(versionDirectory, "package.sha256");
                    var manifestHashPath = Path.Combine(versionDirectory, "adapter.json.sha256");
                    if (!IsRegularFile(manifestPath) || !IsRegularFile(packageHashPath) ||
                        !IsRegularFile(manifestHashPath))
                        continue;

                    var manifestText = File.ReadAllText(manifestPath);
                    var manifest = JsonSerializer.Deserialize<AdapterManifest>(manifestText, JsonOptions);
                    if (manifest is null || !ValidateManifest(manifest, out _))
                        continue;
                    if (!string.Equals(Path.GetFileName(idDirectory), manifest.Id, StringComparison.Ordinal) ||
                        !string.Equals(Path.GetFileName(versionDirectory), manifest.Version, StringComparison.Ordinal))
                        continue;

                    var packageHash = File.ReadAllText(packageHashPath).Trim();
                    var manifestHash = File.ReadAllText(manifestHashPath).Trim();
                    if (!ShaPattern.IsMatch(packageHash) || !ShaPattern.IsMatch(manifestHash) ||
                        !string.Equals(HashFile(manifestPath), manifestHash, StringComparison.OrdinalIgnoreCase))
                        continue;

                    var artifactVerified = VerifyArtifact(manifest, versionDirectory);
                    if (manifest.Artifact is not null && !artifactVerified)
                        continue;

                    // Imported code is not executed. Only this reviewed, built-in host integration
                    // is considered available, and only when its declared Fabric JAR passed hash checks.
                    var hostAvailable =
                        (manifest.HostIntegrationId is PrismFabricControlHostIntegrationId or PrismFabricGameTickHostIntegrationId) &&
                        manifest.Artifact is not null &&
                        artifactVerified;
                    var status = hostAvailable
                        ? $"Reviewed host integration '{manifest.HostIntegrationId}' available; companion artifact verified."
                        : "Installed and integrity-checked; no reviewed host integration is registered for this package.";
                    installed.Add(new InstalledAdapterPackage(
                        manifest, packageHash.ToLowerInvariant(), versionDirectory,
                        artifactVerified, hostAvailable, status));
                }
                catch
                {
                    // Ignore incomplete or tampered package directories.
                }
            }
        }

        return installed.OrderBy(x => x.Manifest.Id, StringComparer.Ordinal)
            .ThenBy(x => x.Manifest.Version, StringComparer.Ordinal).ToArray();
    }

    public AdapterPackageImportResult ImportPackage(string archivePath)
    {
        var info = new FileInfo(archivePath);
        if (!info.Exists)
            throw new FileNotFoundException("Adapter package was not found.", archivePath);
        if (info.Length is <= 0 or > MaximumArchiveBytes)
            throw new InvalidDataException("Adapter package must be between 1 byte and 160 MiB.");

        using var archive = ZipFile.OpenRead(archivePath);
        if (archive.Entries.Count is < 1 or > MaximumEntries)
            throw new InvalidDataException($"Adapter package must contain 1 to {MaximumEntries} files.");

        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            ValidateEntry(entry);
            if (!entries.TryAdd(entry.FullName, entry))
                throw new InvalidDataException($"Adapter package repeats entry '{entry.FullName}'.");
            if (entry.FullName.Equals("adapter.json", StringComparison.OrdinalIgnoreCase))
            {
                if (entry.Length is <= 0 or > 128 * 1024)
                    throw new InvalidDataException("adapter.json must be between 1 byte and 128 KiB.");
            }
            else if (entry.FullName.StartsWith("artifacts/", StringComparison.OrdinalIgnoreCase) &&
                     entry.FullName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            {
                if (entry.Length is <= 0 or > MaximumArtifactBytes)
                    throw new InvalidDataException("A Fabric companion JAR must be between 1 byte and 128 MiB.");
            }
            else if (!entry.FullName.Equals("README.md", StringComparison.OrdinalIgnoreCase) &&
                     !entry.FullName.Equals("LICENSE", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Unsupported adapter package entry '{entry.FullName}'.");
            }
        }

        if (!entries.TryGetValue("adapter.json", out var manifestEntry))
            throw new InvalidDataException("Adapter package is missing adapter.json.");
        var manifestText = ReadUtf8(manifestEntry, 128 * 1024);
        var manifest = JsonSerializer.Deserialize<AdapterManifest>(manifestText, JsonOptions)
            ?? throw new InvalidDataException("adapter.json is empty or invalid.");
        if (!ValidateManifest(manifest, out var error))
            throw new InvalidDataException(error);

        byte[]? artifactBytes = null;
        if (manifest.Artifact is not null)
        {
            if (!entries.TryGetValue(manifest.Artifact.File, out var artifactEntry))
                throw new InvalidDataException($"Adapter artifact '{manifest.Artifact.File}' is missing.");
            using var stream = artifactEntry.Open();
            using var output = new MemoryStream();
            stream.CopyTo(output);
            artifactBytes = output.ToArray();
            var actualHash = HashBytes(artifactBytes);
            if (!string.Equals(actualHash, manifest.Artifact.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Adapter companion artifact SHA-256 does not match adapter.json.");
        }
        else if (entries.Keys.Any(x => x.StartsWith("artifacts/", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException("The package contains an undeclared artifact.");
        }

        var packageHash = HashFile(archivePath);
        return InstallValidated(manifest, manifestText, artifactBytes, packageHash);
    }

    public void RemoveImportedPackageIfUnchanged(string id, string version, string packageSha256)
    {
        var directory = Path.Combine(paths.AdaptersDirectory, id, version);
        var hashPath = Path.Combine(directory, "package.sha256");
        try
        {
            if (!IsRegularFile(hashPath))
                return;
            if (string.Equals(File.ReadAllText(hashPath).Trim(), packageSha256, StringComparison.OrdinalIgnoreCase))
                Directory.Delete(directory, recursive: true);
        }
        catch { /* Never hide the original bundle-import failure. */ }
    }

    private AdapterPackageImportResult InstallValidated(
        AdapterManifest manifest, string manifestText, byte[]? artifactBytes, string packageHash)
    {
        var finalDirectory = Path.Combine(paths.AdaptersDirectory, manifest.Id, manifest.Version);
        if (Directory.Exists(finalDirectory) || File.Exists(finalDirectory))
            throw new InvalidOperationException($"Adapter '{manifest.Id}' version '{manifest.Version}' is already installed.");

        Directory.CreateDirectory(paths.AdaptersDirectory);
        if (IsReparsePoint(paths.AdaptersDirectory))
            throw new InvalidOperationException("The Adapters directory must not be a symbolic link or reparse point.");
        var stagingRoot = Path.Combine(paths.AdaptersDirectory, ".staging");
        Directory.CreateDirectory(stagingRoot);
        if (IsReparsePoint(stagingRoot))
            throw new InvalidOperationException("The Adapter staging directory must not be a symbolic link or reparse point.");
        var staging = Path.Combine(stagingRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var manifestPath = Path.Combine(staging, "adapter.json");
            File.WriteAllText(manifestPath, manifestText, new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(staging, "package.sha256"), packageHash + Environment.NewLine, new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(staging, "adapter.json.sha256"), HashFile(manifestPath) + Environment.NewLine, new UTF8Encoding(false));
            if (artifactBytes is not null && manifest.Artifact is not null)
            {
                var artifactPath = Path.Combine(staging, manifest.Artifact.File.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(artifactPath)!);
                File.WriteAllBytes(artifactPath, artifactBytes);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(finalDirectory)!);
            Directory.Move(staging, finalDirectory);
        }
        catch
        {
            TryDelete(staging);
            throw;
        }

        return new AdapterPackageImportResult(manifest, packageHash, finalDirectory,
            artifactBytes is not null,
            "Package installed and hashes verified. Imported code is not executed; a reviewed host integration is required.");
    }

    private static bool ValidateManifest(AdapterManifest manifest, out string error)
    {
        if (manifest.Schema != "mcbench-adapter/v1")
            error = "Adapter schema must be mcbench-adapter/v1.";
        else if (!IdPattern.IsMatch(manifest.Id) || !Regex.IsMatch(manifest.Version, "^[0-9A-Za-z][0-9A-Za-z.+-]{0,63}$"))
            error = "Adapter ID or version contains unsupported characters.";
        else if (string.IsNullOrWhiteSpace(manifest.Name) || manifest.Name.Length > 120 ||
                 string.IsNullOrWhiteSpace(manifest.Publisher) || manifest.Publisher.Length > 100)
            error = "Adapter name and publisher are required and must fit their length limits.";
        else if (manifest.Description.Length > 2000)
            error = "Adapter description must be at most 2000 characters.";
        else if (manifest.HostApiVersion != "mcbench-adapter-host/v1")
            error = "Adapter host API must be mcbench-adapter-host/v1.";
        else if (!IdPattern.IsMatch(manifest.HostIntegrationId))
            error = "hostIntegrationId must be a lowercase adapter integration ID.";
        else if (manifest.RuntimeTargets.Count == 0 ||
                 manifest.RuntimeTargets.Any(x => !ImportPlanService.SupportedRuntimes.Contains(x)) ||
                 manifest.RuntimeTargets.Distinct(StringComparer.Ordinal).Count() != manifest.RuntimeTargets.Count)
            error = "Adapter runtimeTargets must be a non-empty unique list of supported runtime IDs.";
        else if (manifest.Capabilities.Count == 0 ||
                 manifest.Capabilities.Any(x => !ProcedureCapabilityCatalog.TryGet(x, out _)) ||
                 manifest.Capabilities.Distinct(StringComparer.Ordinal).Count() != manifest.Capabilities.Count)
            error = "Adapter capabilities must be a non-empty unique list of known host capability IDs.";
        else if (manifest.Artifact is not null &&
                 (manifest.Artifact.File != $"artifacts/{manifest.Id}.jar" ||
                  manifest.Artifact.Kind != "fabric-mod" ||
                  !ShaPattern.IsMatch(manifest.Artifact.Sha256)))
            error = "An adapter artifact must be a pinned Fabric companion JAR at artifacts/<adapter-id>.jar with a SHA-256 hash.";
        else if ((manifest.HostIntegrationId is PrismFabricControlHostIntegrationId or PrismFabricGameTickHostIntegrationId) &&
                 manifest.Artifact is null)
            error = "This reviewed Prism/Fabric integration requires its declared Fabric companion JAR in the Adapter Package.";
        else
        {
            error = "";
            return true;
        }
        return false;
    }

    private static bool VerifyArtifact(AdapterManifest manifest, string directory)
    {
        if (manifest.Artifact is null)
            return true;
        var path = Path.Combine(directory, manifest.Artifact.File.Replace('/', Path.DirectorySeparatorChar));
        if (!IsRegularFile(path))
            return false;
        using var stream = File.OpenRead(path);
        var actualSha256 = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        return string.Equals(actualSha256, manifest.Artifact.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    private static void ValidateEntry(ZipArchiveEntry entry)
    {
        var name = entry.FullName;
        if (string.IsNullOrWhiteSpace(name) || name.Contains('\\') || name.StartsWith("/", StringComparison.Ordinal) ||
            name.Split('/').Any(part => part is "" or "." or "..") || name.EndsWith("/", StringComparison.Ordinal))
            throw new InvalidDataException($"Adapter ZIP entry '{name}' has an unsafe path.");
        if (((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
            throw new InvalidDataException($"Adapter ZIP entry '{name}' is a symbolic link.");
    }

    private static string ReadUtf8(ZipArchiveEntry entry, int maxBytes)
    {
        using var input = entry.Open();
        using var output = new MemoryStream();
        input.CopyTo(output);
        if (output.Length > maxBytes)
            throw new InvalidDataException($"Entry '{entry.FullName}' exceeds its size limit.");
        return new UTF8Encoding(false, true).GetString(output.ToArray());
    }

    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return HashBytes(SHA256.HashData(stream));
    }

    private static string HashBytes(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static bool IsRegularFile(string path) => File.Exists(path) &&
        (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;
    private static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch { return true; }
    }
    private static void TryDelete(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); }
        catch { }
    }
}
