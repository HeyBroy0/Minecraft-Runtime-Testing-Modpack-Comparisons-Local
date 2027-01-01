using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using MCBench.Models;

namespace MCBench.Services;

/// <summary>
/// Installs a reproducible Experiment Bundle by composing independently versioned Adapter
/// Packages, a Procedure, an Import Plan, and any declared fixture archives.
/// v1 remains supported for older single-adapter bundles; v2 supports multiple adapters.
/// </summary>
public sealed class ExperimentBundleService(
    PortablePaths paths,
    AdapterPackageRegistry adapters,
    ProcedureRegistry procedures,
    ImportPlanService plans)
{
    private const long MaximumArchiveBytes = 640L * 1024 * 1024;
    private const long MaximumExpandedBytes = 2L * 1024 * 1024 * 1024;
    private const int MaximumEntries = 80;
    private const int MaximumAdapters = 16;
    private static readonly Regex IdPattern = new("^[a-z0-9][a-z0-9._-]{1,63}$", RegexOptions.Compiled);
    private static readonly Regex VersionPattern = new("^[0-9A-Za-z][0-9A-Za-z.+-]{0,63}$", RegexOptions.Compiled);
    private static readonly Regex V2AdapterPathPattern =
        new("^adapters/[a-z0-9][a-z0-9._-]{1,63}/adapter\\.json$", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true
    };

    private sealed record AdapterDescriptor(
        string ManifestPath,
        string ManifestText,
        AdapterManifest Manifest,
        string? ArtifactEntryPath);

    public IReadOnlyList<InstalledExperimentBundle> GetInstalledBundles()
    {
        if (!Directory.Exists(paths.ExperimentsDirectory))
            return [];

        var installedPackages = adapters.GetInstalledPackages();
        var installedProcedures = procedures.GetInstalledProcedures();
        var result = new List<InstalledExperimentBundle>();
        foreach (var idDirectory in Directory.EnumerateDirectories(paths.ExperimentsDirectory))
        {
            if (IsReparsePoint(idDirectory))
                continue;
            foreach (var versionDirectory in Directory.EnumerateDirectories(idDirectory))
            {
                if (IsReparsePoint(versionDirectory))
                    continue;
                try
                {
                    var manifestPath = Path.Combine(versionDirectory, "bundle.json");
                    var hashPath = Path.Combine(versionDirectory, "bundle.sha256");
                    var planPathFile = Path.Combine(versionDirectory, "plan.path");
                    if (!IsRegularFile(manifestPath) || !IsRegularFile(hashPath) || !IsRegularFile(planPathFile))
                        continue;

                    var manifest = JsonSerializer.Deserialize<ExperimentBundleManifest>(
                        File.ReadAllText(manifestPath), JsonOptions);
                    if (manifest is null || !ValidateManifest(manifest, out _))
                        continue;
                    if (!string.Equals(Path.GetFileName(idDirectory), manifest.Id, StringComparison.Ordinal) ||
                        !string.Equals(Path.GetFileName(versionDirectory), manifest.Version, StringComparison.Ordinal))
                        continue;

                    var packageHash = File.ReadAllText(hashPath).Trim();
                    var planPath = File.ReadAllText(planPathFile).Trim();
                    var sourceBundle = Path.Combine(versionDirectory, "source.bundle.zip");
                    if (!Regex.IsMatch(packageHash, "^[0-9a-f]{64}$") ||
                        !IsRegularFile(sourceBundle) ||
                        !string.Equals(HashFile(sourceBundle), packageHash, StringComparison.OrdinalIgnoreCase) ||
                        !File.Exists(planPath))
                        continue;

                    using var archive = ZipFile.OpenRead(sourceBundle);
                    var entries = archive.Entries.ToDictionary(entry => entry.FullName, StringComparer.Ordinal);
                    var adapterDescriptors = ReadAdapterDescriptors(manifest, entries);
                    var installedAdapters = new List<InstalledAdapterPackage>();
                    var allAdaptersInstalled = true;
                    foreach (var descriptor in adapterDescriptors)
                    {
                        var package = installedPackages.FirstOrDefault(item =>
                            item.Manifest.Id == descriptor.Manifest.Id &&
                            item.Manifest.Version == descriptor.Manifest.Version);
                        if (package is null)
                        {
                            allAdaptersInstalled = false;
                            break;
                        }
                        installedAdapters.Add(package);
                    }
                    if (!allAdaptersInstalled || installedAdapters.Count == 0)
                        continue;

                    var procedureJson = ReadUtf8(entries[manifest.ProcedureManifestPath], 1024 * 1024);
                    using var procedureDocument = JsonDocument.Parse(procedureJson);
                    var procedureRoot = procedureDocument.RootElement;
                    var procedureId = procedureRoot.GetProperty("id").GetString() ?? "";
                    var procedureVersion = procedureRoot.GetProperty("version").GetString() ?? "";
                    var procedure = installedProcedures.FirstOrDefault(item =>
                        item.Manifest.Id == procedureId && item.Manifest.Version == procedureVersion);
                    if (procedure is null)
                        continue;

                    var planResult = plans.LoadAndValidate(planPath);
                    var allHostIntegrationsAvailable = installedAdapters.All(item => item.HostIntegrationAvailable);
                    var runtimeStatus = importStatus(planResult, allHostIntegrationsAvailable, installedAdapters.Count);
                    result.Add(new InstalledExperimentBundle(
                        manifest,
                        packageHash,
                        versionDirectory,
                        string.Join(", ", installedAdapters.Select(item => item.Manifest.Id)),
                        string.Join(", ", installedAdapters.Select(item => item.Manifest.Version)),
                        procedure.Manifest.Id,
                        procedure.Manifest.Version,
                        planPath,
                        planResult.IsValid,
                        runtimeStatus));
                }
                catch
                {
                    // Keep a corrupt/incomplete bundle invisible; individual parts remain in their registries.
                }
            }
        }

        return result.OrderBy(item => item.Manifest.Id, StringComparer.Ordinal)
            .ThenBy(item => item.Manifest.Version, StringComparer.Ordinal)
            .ToArray();

        static string importStatus(
            ImportPlanValidationResult planResult,
            bool allAdaptersAvailable,
            int adapterCount)
        {
            if (!planResult.IsValid)
                return "Imported components are present, but the bundled Import Plan is not structurally valid.";
            if (planResult.MissingCapabilities.Count > 0 || !allAdaptersAvailable)
                return $"Imported and integrity-checked ({adapterCount} Adapter Packages); the plan is not executable until all required capabilities and reviewed host integrations are available.";
            return $"Imported; the plan is valid and all {adapterCount} declared Adapter Package host integrations are available.";
        }
    }

    public ExperimentBundleImportResult ImportBundle(string archivePath)
    {
        var info = new FileInfo(archivePath);
        if (!info.Exists)
            throw new FileNotFoundException("Experiment Bundle was not found.", archivePath);
        if (info.Length is <= 0 or > MaximumArchiveBytes)
            throw new InvalidDataException("Experiment Bundle must be between 1 byte and 640 MiB.");

        using var archive = ZipFile.OpenRead(archivePath);
        if (archive.Entries.Count is < 4 or > MaximumEntries)
            throw new InvalidDataException($"Experiment Bundle must contain 4 to {MaximumEntries} files.");

        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        long expanded = 0;
        foreach (var entry in archive.Entries)
        {
            ValidateEntry(entry);
            if (!entries.TryAdd(entry.FullName, entry))
                throw new InvalidDataException($"Experiment Bundle repeats '{entry.FullName}'.");
            expanded = checked(expanded + entry.Length);
            if (expanded > MaximumExpandedBytes)
                throw new InvalidDataException("Experiment Bundle expands beyond the 2 GiB safety limit.");
            if (entry.Length > 1024L * 1024 * 1024)
                throw new InvalidDataException($"Bundle entry '{entry.FullName}' exceeds the 1 GiB per-file limit.");
        }

        if (!entries.TryGetValue("bundle.json", out var bundleEntry))
            throw new InvalidDataException("Experiment Bundle is missing root-level bundle.json.");
        var manifestText = ReadUtf8(bundleEntry, 128 * 1024);
        var manifest = JsonSerializer.Deserialize<ExperimentBundleManifest>(manifestText, JsonOptions)
            ?? throw new InvalidDataException("bundle.json is empty or invalid.");
        if (!ValidateManifest(manifest, out var manifestError))
            throw new InvalidDataException(manifestError);

        if (!entries.ContainsKey(manifest.ProcedureManifestPath) ||
            !entries.ContainsKey(manifest.ImportPlanPath))
            throw new InvalidDataException("Bundle references a Procedure manifest or Import Plan file that is missing.");

        var adapterDescriptors = ReadAdapterDescriptors(manifest, entries);
        var procedureJson = ReadUtf8(entries[manifest.ProcedureManifestPath], 1024 * 1024);
        var planYaml = ReadUtf8(entries[manifest.ImportPlanPath], 4 * 1024 * 1024);
        using (var procedureDocument = JsonDocument.Parse(procedureJson))
        {
            var root = procedureDocument.RootElement;
            if (!root.TryGetProperty("id", out var procedureIdElement) ||
                procedureIdElement.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("version", out var procedureVersionElement) ||
                procedureVersionElement.ValueKind != JsonValueKind.String ||
                !IdPattern.IsMatch(procedureIdElement.GetString() ?? "") ||
                !VersionPattern.IsMatch(procedureVersionElement.GetString() ?? ""))
                throw new InvalidDataException("Procedure manifest must declare a valid ID and version.");
        }

        var expected = new HashSet<string>(StringComparer.Ordinal)
        {
            "bundle.json", "README.md", manifest.ProcedureManifestPath, manifest.ImportPlanPath
        };
        foreach (var descriptor in adapterDescriptors)
        {
            expected.Add(descriptor.ManifestPath);
            if (descriptor.ArtifactEntryPath is not null)
                expected.Add(descriptor.ArtifactEntryPath);
        }
        foreach (var fixture in manifest.FixturePaths)
            expected.Add(fixture);

        if (entries.Keys.Any(name => !expected.Contains(name)))
            throw new InvalidDataException("Bundle contains an undeclared file. Only bundle.json, README.md, declared adapter manifests/artifacts, the Procedure, the Import Plan, and declared fixtures are accepted.");
        if (manifest.FixturePaths.Any(path => !entries.ContainsKey(path)))
            throw new InvalidDataException("Bundle is missing a fixture declared in bundle.json.");

        var packageHash = HashFile(archivePath);
        var bundleRoot = Path.Combine(paths.ExperimentsDirectory, manifest.Id, manifest.Version);
        if (Directory.Exists(bundleRoot) || File.Exists(bundleRoot))
            throw new InvalidOperationException($"Experiment Bundle '{manifest.Id}' version '{manifest.Version}' is already installed.");

        var procedureDocumentRoot = JsonDocument.Parse(procedureJson);
        using (procedureDocumentRoot)
        {
            var root = procedureDocumentRoot.RootElement;
            var procedureId = root.GetProperty("id").GetString()!;
            var procedureVersion = root.GetProperty("version").GetString()!;
            var procedureManifest = JsonSerializer.Deserialize<ProcedureManifest>(procedureJson, JsonOptions)
                ?? throw new InvalidDataException("Procedure manifest is empty or invalid.");
            var importedAdapters = new List<(AdapterPackageImportResult Result, bool ImportedByThisBundle)>();
            var previouslyInstalledAdapters = adapters.GetInstalledPackages();
            var previouslyInstalledProcedures = procedures.GetInstalledProcedures();
            var procedureImported = false;
            string? procedurePackageHash = null;
            var procedureIdForRollback = procedureId;
            var procedureVersionForRollback = procedureVersion;
            var stagingRoot = Path.Combine(paths.CacheDirectory, "BundleStaging");
            Directory.CreateDirectory(stagingRoot);
            var staging = Path.Combine(stagingRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            string? planTemp = null;
            string? installedPlanPath = null;

            try
            {
                for (var index = 0; index < adapterDescriptors.Count; index++)
                {
                    var descriptor = adapterDescriptors[index];
                    var adapterZip = Path.Combine(staging, $"adapter-{index + 1:D2}.zip");
                    using (var output = ZipFile.Open(adapterZip, ZipArchiveMode.Create))
                    {
                        WriteEntry(output, "adapter.json", Encoding.UTF8.GetBytes(descriptor.ManifestText));
                        if (descriptor.ArtifactEntryPath is not null)
                            CopyEntry(entries[descriptor.ArtifactEntryPath], output, descriptor.Manifest.Artifact!.File);
                    }

                    var previouslyInstalled = previouslyInstalledAdapters.FirstOrDefault(item =>
                        item.Manifest.Id == descriptor.Manifest.Id &&
                        item.Manifest.Version == descriptor.Manifest.Version);
                    if (previouslyInstalled is not null)
                    {
                        var installedManifest = JsonSerializer.Serialize(previouslyInstalled.Manifest, JsonOptions);
                        var bundledManifest = JsonSerializer.Serialize(descriptor.Manifest, JsonOptions);
                        if (!string.Equals(installedManifest, bundledManifest, StringComparison.Ordinal))
                            throw new InvalidOperationException(
                                $"Adapter '{descriptor.Manifest.Id}' v{descriptor.Manifest.Version} is already installed with a different manifest. The bundle cannot replace an installed package.");
                        importedAdapters.Add((
                            new AdapterPackageImportResult(
                                previouslyInstalled.Manifest,
                                previouslyInstalled.PackageSha256,
                                previouslyInstalled.InstallDirectory,
                                previouslyInstalled.ArtifactVerified,
                                previouslyInstalled.Status),
                            false));
                    }
                    else
                    {
                        importedAdapters.Add((adapters.ImportPackage(adapterZip), true));
                    }
                }

                var procedureZip = Path.Combine(staging, "procedure.zip");
                using (var output = ZipFile.Open(procedureZip, ZipArchiveMode.Create))
                {
                    WriteEntry(output, "procedure.json", Encoding.UTF8.GetBytes(procedureJson));
                    foreach (var fixturePath in manifest.FixturePaths)
                        CopyEntry(entries[fixturePath], output, "fixtures/" + Path.GetFileName(fixturePath));
                }

                var previouslyInstalledProcedure = previouslyInstalledProcedures.FirstOrDefault(item =>
                    item.Manifest.Id == procedureId && item.Manifest.Version == procedureVersion);
                ProcedureImportResult procedureResult;
                if (previouslyInstalledProcedure is not null)
                {
                    var installedManifest = JsonSerializer.Serialize(previouslyInstalledProcedure.Manifest, JsonOptions);
                    var bundledManifest = JsonSerializer.Serialize(procedureManifest, JsonOptions);
                    if (!string.Equals(installedManifest, bundledManifest, StringComparison.Ordinal))
                        throw new InvalidOperationException(
                            $"Procedure '{procedureId}' v{procedureVersion} is already installed with a different manifest. The bundle cannot replace an installed package.");
                    procedureResult = new ProcedureImportResult(
                        previouslyInstalledProcedure.Manifest,
                        previouslyInstalledProcedure.PackageSha256,
                        previouslyInstalledProcedure.InstallDirectory);
                }
                else
                {
                    procedureResult = procedures.ImportPackage(procedureZip);
                    procedureImported = true;
                    procedurePackageHash = procedureResult.PackageSha256;
                }

                planTemp = Path.Combine(staging, "import-plan.yaml");
                File.WriteAllText(planTemp, planYaml, new UTF8Encoding(false));
                var validation = plans.LoadAndValidate(planTemp);
                if (!validation.IsValid || validation.Plan is null)
                    throw new InvalidDataException("Import Plan in bundle failed validation: " +
                        string.Join(" ", validation.Errors));

                if (!string.Equals(validation.Plan.Plan.Id, manifest.Id, StringComparison.Ordinal))
                    throw new InvalidDataException("Import Plan ID must equal the Experiment Bundle ID.");
                if (!validation.Plan.Steps.Any(step =>
                        step.ProcedureId == procedureResult.Manifest.Id &&
                        step.ProcedureVersion == procedureResult.Manifest.Version))
                    throw new InvalidDataException("Import Plan must reference the Procedure included in this bundle.");

                Directory.CreateDirectory(paths.PlansDirectory);
                var planFileName = $"bundle-{manifest.Id}-{manifest.Version}-{validation.Plan.Plan.Id}.yaml";
                installedPlanPath = Path.Combine(paths.PlansDirectory, planFileName);
                if (File.Exists(installedPlanPath))
                    throw new InvalidOperationException($"Import Plan file '{planFileName}' already exists.");
                File.Move(planTemp, installedPlanPath);

                Directory.CreateDirectory(Path.GetDirectoryName(bundleRoot)!);
                var bundleStage = Path.Combine(staging, "bundle-install");
                Directory.CreateDirectory(bundleStage);
                File.WriteAllText(Path.Combine(bundleStage, "bundle.json"), manifestText, new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(bundleStage, "bundle.sha256"), packageHash + Environment.NewLine, new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(bundleStage, "plan.path"), installedPlanPath, new UTF8Encoding(false));
                File.Copy(installedPlanPath, Path.Combine(bundleStage, planFileName), false);
                File.Copy(archivePath, Path.Combine(bundleStage, "source.bundle.zip"), false);
                Directory.Move(bundleStage, bundleRoot);

                return new ExperimentBundleImportResult(
                    manifest,
                    packageHash,
                    bundleRoot,
                    importedAdapters[0].Result,
                    procedureResult,
                    installedPlanPath,
                    validation.ScheduledExecutions,
                    validation.MissingCapabilities,
                    importedAdapters.Skip(1).Select(item => item.Result).ToArray());
            }
            catch
            {
                if (installedPlanPath is not null)
                {
                    try { File.Delete(installedPlanPath); } catch { }
                }
                if (procedureImported && procedurePackageHash is not null)
                    procedures.RemoveImportedPackageIfUnchanged(
                        procedureIdForRollback, procedureVersionForRollback, procedurePackageHash);
                foreach (var imported in importedAdapters.Where(item => item.ImportedByThisBundle).Reverse())
                {
                    adapters.RemoveImportedPackageIfUnchanged(
                        imported.Result.Manifest.Id,
                        imported.Result.Manifest.Version,
                        imported.Result.PackageSha256);
                }
                try { if (Directory.Exists(bundleRoot)) Directory.Delete(bundleRoot, true); } catch { }
                throw;
            }
            finally
            {
                try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
            }
        }
    }

    private static List<AdapterDescriptor> ReadAdapterDescriptors(
        ExperimentBundleManifest manifest,
        IReadOnlyDictionary<string, ZipArchiveEntry> entries)
    {
        var descriptors = new List<AdapterDescriptor>();
        var adapterIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var manifestPath in GetAdapterManifestPaths(manifest))
        {
            if (!entries.TryGetValue(manifestPath, out var adapterEntry))
                throw new InvalidDataException($"Bundle is missing Adapter Package manifest '{manifestPath}'.");

            var adapterText = ReadUtf8(adapterEntry, 128 * 1024);
            var adapterManifest = JsonSerializer.Deserialize<AdapterManifest>(adapterText, JsonOptions)
                ?? throw new InvalidDataException($"Adapter manifest '{manifestPath}' is empty or invalid.");
            if (!IdPattern.IsMatch(adapterManifest.Id) || !VersionPattern.IsMatch(adapterManifest.Version))
                throw new InvalidDataException($"Adapter manifest '{manifestPath}' has an invalid ID or version.");
            if (!adapterIds.Add(adapterManifest.Id))
                throw new InvalidDataException($"Bundle repeats Adapter Package ID '{adapterManifest.Id}'.");
            
            string? artifactEntryPath = null;
            if (adapterManifest.Artifact is not null)
            {
                var expectedArtifact = $"artifacts/{adapterManifest.Id}.jar";
                if (!string.Equals(adapterManifest.Artifact.File, expectedArtifact, StringComparison.Ordinal))
                    throw new InvalidDataException(
                        $"Adapter '{adapterManifest.Id}' must declare its companion artifact at '{expectedArtifact}'.");
                var parent = manifestPath[..manifestPath.LastIndexOf('/')];
                artifactEntryPath = $"{parent}/{adapterManifest.Artifact.File}";
                if (!entries.ContainsKey(artifactEntryPath))
                    throw new InvalidDataException(
                        $"Bundle is missing Adapter Package '{adapterManifest.Id}' artifact '{artifactEntryPath}'.");
            }

            descriptors.Add(new AdapterDescriptor(
                manifestPath, adapterText, adapterManifest, artifactEntryPath));
        }

        return descriptors;
    }

    private static IReadOnlyList<string> GetAdapterManifestPaths(ExperimentBundleManifest manifest) =>
        manifest.Schema == "mcbench/experiment-bundle/v1"
            ? [manifest.AdapterManifestPath]
            : manifest.AdapterManifestPaths;

    private static bool ValidateManifest(ExperimentBundleManifest manifest, out string error)
    {
        if (manifest.Schema is not ("mcbench/experiment-bundle/v1" or "mcbench/experiment-bundle/v2"))
            error = "Experiment Bundle schema must be mcbench/experiment-bundle/v1 or v2.";
        else if (!IdPattern.IsMatch(manifest.Id) || !VersionPattern.IsMatch(manifest.Version))
            error = "Experiment Bundle ID or version contains unsupported characters.";
        else if (string.IsNullOrWhiteSpace(manifest.Name) || manifest.Name.Length > 120 ||
                 string.IsNullOrWhiteSpace(manifest.Publisher) || manifest.Publisher.Length > 100)
            error = "Experiment Bundle name and publisher are required.";
        else if (manifest.Description.Length > 2000)
            error = "Experiment Bundle description must be at most 2000 characters.";
        else if (manifest.ProcedureManifestPath != "procedure/procedure.json" ||
                 manifest.ImportPlanPath != "plan/import-plan.yaml")
            error = "Bundle component paths must use procedure/procedure.json and plan/import-plan.yaml.";
        else if (manifest.Schema == "mcbench/experiment-bundle/v1" &&
                 (manifest.AdapterManifestPath != "adapter/adapter.json" || manifest.AdapterManifestPaths.Count != 0))
            error = "Bundle v1 requires adapterManifestPath=adapter/adapter.json and does not allow adapterManifestPaths.";
        else if (manifest.Schema == "mcbench/experiment-bundle/v2" &&
                 (manifest.AdapterManifestPath.Length != 0 ||
                  manifest.AdapterManifestPaths.Count is < 1 or > MaximumAdapters ||
                  manifest.AdapterManifestPaths.Any(path => !V2AdapterPathPattern.IsMatch(path)) ||
                  manifest.AdapterManifestPaths.Distinct(StringComparer.Ordinal).Count() != manifest.AdapterManifestPaths.Count))
            error = $"Bundle v2 requires 1 to {MaximumAdapters} unique adapterManifestPaths under adapters/<adapter-name>/adapter.json and does not allow the v1 adapterManifestPath.";
        else if (manifest.FixturePaths.Count > 32 ||
                 manifest.FixturePaths.Any(path => !Regex.IsMatch(path, "^fixtures/[A-Za-z0-9][A-Za-z0-9._-]{1,63}\\.(zip|mcworld)$")))
            error = "Bundle fixturePaths must be a list of at most 32 named ZIP or MCWORLD files under fixtures/.";
        else if (manifest.FixturePaths.Distinct(StringComparer.Ordinal).Count() != manifest.FixturePaths.Count)
            error = "Bundle fixturePaths contains duplicates.";
        else
        {
            error = "";
            return true;
        }
        return false;
    }

    private static void ValidateEntry(ZipArchiveEntry entry)
    {
        var name = entry.FullName;
        if (string.IsNullOrWhiteSpace(name) || name.Contains('\\') ||
            name.StartsWith("/", StringComparison.Ordinal) ||
            name.Split('/').Any(part => part is "" or "." or "..") ||
            name.EndsWith("/", StringComparison.Ordinal))
            throw new InvalidDataException($"Bundle entry '{name}' has an unsafe path.");
        if (((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
            throw new InvalidDataException($"Bundle entry '{name}' is a symbolic link.");
    }

    private static string ReadUtf8(ZipArchiveEntry entry, int maxBytes)
    {
        using var input = entry.Open();
        using var output = new MemoryStream();
        input.CopyTo(output);
        if (output.Length > maxBytes)
            throw new InvalidDataException($"Bundle entry '{entry.FullName}' exceeds its size limit.");
        return new UTF8Encoding(false, true).GetString(output.ToArray());
    }

    private static void CopyEntry(ZipArchiveEntry source, ZipArchive destination, string destinationName)
    {
        var target = destination.CreateEntry(destinationName, CompressionLevel.Optimal);
        using var input = source.Open();
        using var output = target.Open();
        input.CopyTo(output);
    }

    private static void WriteEntry(ZipArchive archive, string name, byte[] content)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        stream.Write(content, 0, content.Length);
    }

    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static bool IsRegularFile(string path) => File.Exists(path) &&
        (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;

    private static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch { return true; }
    }
}
