using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using MCBench.Models;

namespace MCBench.Services;

/// <summary>
/// Installs one reproducible experiment bundle by composing the existing Adapter, Procedure,
/// and Import Plan registries. The bundle is a transport/container format, not a fourth workload format.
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
    private static readonly Regex IdPattern = new("^[a-z0-9][a-z0-9._-]{1,63}$", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true
    };

    public IReadOnlyList<InstalledExperimentBundle> GetInstalledBundles()
    {
        if (!Directory.Exists(paths.ExperimentsDirectory))
            return [];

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
                    var manifest = JsonSerializer.Deserialize<ExperimentBundleManifest>(File.ReadAllText(manifestPath), JsonOptions);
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
                    var planResult = plans.LoadAndValidate(planPath);
                    var adapter = adapters.GetInstalledPackages().FirstOrDefault(x =>
                        x.Manifest.Id == manifest.Id + ".adapter" ||
                        x.Manifest.Name == manifest.Name + " adapter");
                    var procedure = procedures.GetInstalledProcedures().FirstOrDefault(x =>
                        x.Manifest.Id == manifest.Id + ".procedure" ||
                        x.Manifest.Name == manifest.Name + " procedure");
                    if (adapter is null || procedure is null)
                        continue;
                    var importPlan = planResult.Plan;
                    result.Add(new InstalledExperimentBundle(
                        manifest, packageHash, versionDirectory,
                        adapter.Manifest.Id, adapter.Manifest.Version,
                        procedure.Manifest.Id, procedure.Manifest.Version,
                        planPath, planResult.IsValid,
                        importPlan is null || !planResult.IsValid || planResult.MissingCapabilities.Count > 0 ||
                        !adapter.HostIntegrationAvailable
                            ? "Imported and integrity-checked; plan is not executable until its host integration and required capabilities are registered."
                            : "Imported; plan is valid and the declared host integration is available."));
                }
                catch
                {
                    // Keep a corrupt/incomplete bundle invisible; individual parts remain in their registries.
                }
            }
        }
        return result.OrderBy(x => x.Manifest.Id, StringComparer.Ordinal)
            .ThenBy(x => x.Manifest.Version, StringComparer.Ordinal).ToArray();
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

        if (!entries.ContainsKey(manifest.AdapterManifestPath) ||
            !entries.ContainsKey(manifest.ProcedureManifestPath) ||
            !entries.ContainsKey(manifest.ImportPlanPath))
            throw new InvalidDataException("Bundle references an adapter manifest, procedure manifest, or Import Plan file that is missing.");

        var adapterJson = ReadUtf8(entries[manifest.AdapterManifestPath], 128 * 1024);
        string? adapterArtifactEntryPath = null;
        using (var adapterDocument = JsonDocument.Parse(adapterJson))
        {
            var root = adapterDocument.RootElement;
            if (!root.TryGetProperty("id", out var adapterIdElement) ||
                adapterIdElement.GetString() != manifest.Id + ".adapter" ||
                !root.TryGetProperty("version", out var adapterVersionElement) ||
                adapterVersionElement.GetString() != manifest.Version)
                throw new InvalidDataException("Adapter identity and version must match the enclosing Experiment Bundle.");

            if (root.TryGetProperty("artifact", out var artifactElement) &&
                artifactElement.ValueKind != JsonValueKind.Null)
            {
                var expectedArtifactFile = $"artifacts/{manifest.Id}.adapter.jar";
                if (artifactElement.ValueKind != JsonValueKind.Object ||
                    !artifactElement.TryGetProperty("file", out var artifactFileElement) ||
                    artifactFileElement.ValueKind != JsonValueKind.String ||
                    !string.Equals(artifactFileElement.GetString(), expectedArtifactFile, StringComparison.Ordinal))
                    throw new InvalidDataException(
                        $"The adapter companion artifact must be declared at '{expectedArtifactFile}'.");
                adapterArtifactEntryPath = "adapter/" + expectedArtifactFile;
            }
        }

        var expected = new HashSet<string>(StringComparer.Ordinal)
        {
            "bundle.json", "README.md", manifest.AdapterManifestPath,
            manifest.ProcedureManifestPath, manifest.ImportPlanPath
        };
        if (adapterArtifactEntryPath is not null)
            expected.Add(adapterArtifactEntryPath);
        foreach (var fixture in manifest.FixturePaths)
            expected.Add(fixture);
        if (entries.Keys.Any(name => !expected.Contains(name)))
            throw new InvalidDataException("Bundle contains an undeclared file. Only bundle.json, README.md, the component files, an adapter-declared companion artifact, and declared fixtures are accepted.");
        if (manifest.FixturePaths.Any(path => !entries.ContainsKey(path)))
            throw new InvalidDataException("Bundle is missing a fixture declared in bundle.json.");
        if (adapterArtifactEntryPath is not null && !entries.ContainsKey(adapterArtifactEntryPath))
            throw new InvalidDataException($"Bundle is missing the adapter companion artifact '{adapterArtifactEntryPath}'.");
        if (adapterArtifactEntryPath is null &&
            entries.Keys.Any(name => name.StartsWith("adapter/artifacts/", StringComparison.Ordinal)))
            throw new InvalidDataException("Bundle contains an adapter artifact that is not declared in adapter/adapter.json.");

        var procedureJson = ReadUtf8(entries[manifest.ProcedureManifestPath], 1024 * 1024);
        var planYaml = ReadUtf8(entries[manifest.ImportPlanPath], 4 * 1024 * 1024);
        using (var procedureDocument = JsonDocument.Parse(procedureJson))
        {
            var root = procedureDocument.RootElement;
            if (!root.TryGetProperty("id", out var procedureIdElement) ||
                procedureIdElement.GetString() != manifest.Id + ".procedure" ||
                !root.TryGetProperty("version", out var procedureVersionElement) ||
                procedureVersionElement.GetString() != manifest.Version)
                throw new InvalidDataException("Procedure identity and version must match the enclosing Experiment Bundle.");
        }
        var packageHash = HashFile(archivePath);
        var bundleRoot = Path.Combine(paths.ExperimentsDirectory, manifest.Id, manifest.Version);
        if (Directory.Exists(bundleRoot) || File.Exists(bundleRoot))
            throw new InvalidOperationException($"Experiment Bundle '{manifest.Id}' version '{manifest.Version}' is already installed.");

        var adapterId = manifest.Id + ".adapter";
        var procedureId = manifest.Id + ".procedure";
        var adapterVersion = manifest.Version;
        var procedureVersion = manifest.Version;
        var importedAdapter = false;
        var importedProcedure = false;
        string? adapterPackageHash = null;
        string? procedurePackageHash = null;
        var stagingRoot = Path.Combine(paths.CacheDirectory, "BundleStaging");
        Directory.CreateDirectory(stagingRoot);
        var staging = Path.Combine(stagingRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        string? planTemp = null;
        string? installedPlanPath = null;

        try
        {
            var adapterZip = Path.Combine(staging, "adapter.zip");
            using (var output = ZipFile.Open(adapterZip, ZipArchiveMode.Create))
            {
                WriteEntry(output, "adapter.json", Encoding.UTF8.GetBytes(adapterJson));
                if (adapterArtifactEntryPath is not null &&
                    entries.TryGetValue(adapterArtifactEntryPath, out var adapterArtifact))
                    CopyEntry(adapterArtifact, output, $"artifacts/{adapterId}.jar");
            }

            var adapterResult = adapters.ImportPackage(adapterZip);
            importedAdapter = true;
            adapterPackageHash = adapterResult.PackageSha256;
            
            var procedureZip = Path.Combine(staging, "procedure.zip");
            using (var output = ZipFile.Open(procedureZip, ZipArchiveMode.Create))
            {
                WriteEntry(output, "procedure.json", Encoding.UTF8.GetBytes(procedureJson));
                foreach (var fixturePath in manifest.FixturePaths)
                    CopyEntry(entries[fixturePath], output, "fixtures/" + Path.GetFileName(fixturePath));
            }

            var procedureResult = procedures.ImportPackage(procedureZip);
            importedProcedure = true;
            procedurePackageHash = procedureResult.PackageSha256;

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
            Directory.CreateDirectory(staging + Path.DirectorySeparatorChar + "bundle-install");
            var bundleStage = Path.Combine(staging, "bundle-install");
            File.WriteAllText(Path.Combine(bundleStage, "bundle.json"), manifestText, new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(bundleStage, "bundle.sha256"), packageHash + Environment.NewLine, new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(bundleStage, "plan.path"), installedPlanPath, new UTF8Encoding(false));
            File.Copy(installedPlanPath, Path.Combine(bundleStage, planFileName), false);
            File.Copy(archivePath, Path.Combine(bundleStage, "source.bundle.zip"), false);
            Directory.Move(bundleStage, bundleRoot);

            return new ExperimentBundleImportResult(
                manifest, packageHash, bundleRoot, adapterResult, procedureResult,
                installedPlanPath, validation.ScheduledExecutions, validation.MissingCapabilities);
        }
        catch
        {
            if (installedPlanPath is not null)
            {
                try { File.Delete(installedPlanPath); } catch { }
            }
            if (importedProcedure && procedurePackageHash is not null)
                procedures.RemoveImportedPackageIfUnchanged(procedureId, procedureVersion, procedurePackageHash);
            if (importedAdapter && adapterPackageHash is not null)
                adapters.RemoveImportedPackageIfUnchanged(adapterId, adapterVersion, adapterPackageHash);
            try { if (Directory.Exists(bundleRoot)) Directory.Delete(bundleRoot, true); } catch { }
            throw;
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
        }
    }

    private static bool ValidateManifest(ExperimentBundleManifest manifest, out string error)
    {
        if (manifest.Schema != "mcbench/experiment-bundle/v1")
            error = "Experiment Bundle schema must be mcbench/experiment-bundle/v1.";
        else if (!IdPattern.IsMatch(manifest.Id) || !Regex.IsMatch(manifest.Version, "^[0-9A-Za-z][0-9A-Za-z.+-]{0,63}$"))
            error = "Experiment Bundle ID or version contains unsupported characters.";
        else if (string.IsNullOrWhiteSpace(manifest.Name) || manifest.Name.Length > 120 ||
                 string.IsNullOrWhiteSpace(manifest.Publisher) || manifest.Publisher.Length > 100)
            error = "Experiment Bundle name and publisher are required.";
        else if (manifest.Description.Length > 2000)
            error = "Experiment Bundle description must be at most 2000 characters.";
        else if (manifest.AdapterManifestPath != "adapter/adapter.json" ||
                 manifest.ProcedureManifestPath != "procedure/procedure.json" ||
                 manifest.ImportPlanPath != "plan/import-plan.yaml")
            error = "Bundle component paths must use adapter/adapter.json, procedure/procedure.json, and plan/import-plan.yaml.";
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
