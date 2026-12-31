using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using MCBench.Models;

namespace MCBench.Services;

/// <summary>
/// Imports declarative procedure packages. Packages can add workload definitions and world
/// fixtures, but cannot add executable code, DLLs, JARs, scripts, native libraries, or commands.
/// </summary>
public sealed class ProcedureRegistry(PortablePaths paths)
{
    private const long MaximumPackageBytes = 512L * 1024 * 1024;
    private const long MaximumExpandedBytes = 2L * 1024 * 1024 * 1024;
    private const long MaximumManifestBytes = 1024L * 1024;
    private const long MaximumDocumentationBytes = 256L * 1024;
    private const long MaximumFixtureBytes = 1024L * 1024 * 1024;
    private const int MaximumEntries = 64;
    private const int MaximumWorkloads = 100;
    private const int MaximumActionsPerWorkload = 256;

    private static readonly Regex IdPattern = new(@"^[a-zA-Z0-9][a-zA-Z0-9._-]{1,63}$", RegexOptions.Compiled);
    private static readonly Regex VersionPattern = new(@"^[0-9A-Za-z][0-9A-Za-z.+-]{0,63}$", RegexOptions.Compiled);
    private static readonly Regex Sha256Pattern = new(@"^[0-9a-fA-F]{64}$", RegexOptions.Compiled);
    private static readonly Regex ResourceIdPattern = new(@"^[a-z0-9_.-]+:[a-z0-9_./-]+$", RegexOptions.Compiled);
    private static readonly Regex SlugPattern = new(@"^[a-zA-Z0-9][a-zA-Z0-9._-]{0,95}$", RegexOptions.Compiled);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true
    };

    public IReadOnlyList<InstalledProcedure> GetInstalledProcedures()
    {
        if (!Directory.Exists(paths.ProceduresDirectory))
            return [];

        var result = new List<InstalledProcedure>();
        foreach (var idDirectory in Directory.EnumerateDirectories(paths.ProceduresDirectory))
        {
            if (IsReparsePoint(idDirectory) || Path.GetFileName(idDirectory).StartsWith(".", StringComparison.Ordinal))
                continue;

            foreach (var versionDirectory in Directory.EnumerateDirectories(idDirectory))
            {
                if (IsReparsePoint(versionDirectory))
                    continue;

                try
                {
                    var manifestPath = Path.Combine(versionDirectory, "procedure.json");
                    var hashPath = Path.Combine(versionDirectory, "package.sha256");
                    var manifestHashPath = Path.Combine(versionDirectory, "procedure.json.sha256");
                    if (!IsRegularFile(manifestPath) || !IsRegularFile(hashPath) || !IsRegularFile(manifestHashPath))
                        continue;

                    var manifestInfo = new FileInfo(manifestPath);
                    if (manifestInfo.Length is <= 0 or > MaximumManifestBytes)
                        continue;

                    var manifest = JsonSerializer.Deserialize<ProcedureManifest>(
                        File.ReadAllText(manifestPath), JsonOptions);
                    if (manifest is null || !ValidateManifest(manifest, out _))
                        continue;
                    if (!string.Equals(Path.GetFileName(idDirectory), manifest.Id, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(Path.GetFileName(versionDirectory), manifest.Version, StringComparison.Ordinal))
                        continue;

                    var packageHash = File.ReadAllText(hashPath).Trim();
                    var manifestHash = File.ReadAllText(manifestHashPath).Trim();
                    if (!Sha256Pattern.IsMatch(packageHash) ||
                        !Sha256Pattern.IsMatch(manifestHash) ||
                        !string.Equals(ComputeFileSha256(manifestPath), manifestHash, StringComparison.OrdinalIgnoreCase) ||
                        !VerifyInstalledFixtures(manifest, versionDirectory))
                        continue;

                    var required = manifest.Workloads.SelectMany(w => w.RequiredCapabilities)
                        .Distinct(StringComparer.Ordinal);
                    result.Add(new InstalledProcedure(
                        manifest,
                        packageHash.ToLowerInvariant(),
                        versionDirectory,
                        ProcedureCapabilityCatalog.Missing(required)));
                }
                catch
                {
                    // An invalid or partially installed procedure is ignored, not loaded.
                }
            }
        }

        return result
            .OrderBy(x => x.Manifest.Id, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Manifest.Version, StringComparer.Ordinal)
            .ToArray();
    }

    public bool TryGetProcedure(string id, string version, out InstalledProcedure? procedure)
    {
        procedure = GetInstalledProcedures().FirstOrDefault(item =>
            string.Equals(item.Manifest.Id, id, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(item.Manifest.Version, version, StringComparison.Ordinal));
        return procedure is not null;
    }

    public ProcedureImportResult ImportPackage(string archivePath)
    {
        var packageInfo = new FileInfo(archivePath);
        if (!packageInfo.Exists)
            throw new FileNotFoundException("Procedure package was not found.", archivePath);
        if (packageInfo.Length is <= 0 or > MaximumPackageBytes)
            throw new InvalidDataException("Procedure ZIP must be between 1 byte and 512 MiB.");

        Directory.CreateDirectory(paths.ProceduresDirectory);
        if (IsReparsePoint(paths.ProceduresDirectory))
            throw new InvalidOperationException("The Procedures data directory must not be a symbolic link or reparse point.");

        using var archive = ZipFile.OpenRead(archivePath);
        if (archive.Entries.Count is < 1 or > MaximumEntries)
            throw new InvalidDataException($"Procedure ZIP must contain 1 to {MaximumEntries} files.");

        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        long expandedBytes = 0;
        foreach (var entry in archive.Entries)
        {
            ValidateEntryName(entry);
            if (entry.FullName.Equals("fixtures/", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!entries.TryAdd(entry.FullName, entry))
                throw new InvalidDataException($"Procedure ZIP contains duplicate entry '{entry.FullName}'.");

            var isManifest = string.Equals(entry.FullName, "procedure.json", StringComparison.OrdinalIgnoreCase);
            var isDocumentation = entry.FullName.Equals("README.md", StringComparison.OrdinalIgnoreCase) ||
                                  entry.FullName.Equals("LICENSE", StringComparison.OrdinalIgnoreCase) ||
                                  entry.FullName.Equals("LICENSE.txt", StringComparison.OrdinalIgnoreCase);
            var isFixture = entry.FullName.StartsWith("fixtures/", StringComparison.OrdinalIgnoreCase);
            if (!isManifest && !isDocumentation && !isFixture)
                throw new InvalidDataException(
                    $"Unsupported procedure package entry '{entry.FullName}'. Only procedure.json, README/LICENSE text, and declared files under fixtures/ are accepted.");

            var entryLimit = isManifest ? MaximumManifestBytes :
                isDocumentation ? MaximumDocumentationBytes :
                MaximumFixtureBytes;
            if (entry.Length is <= 0 || entry.Length > entryLimit)
                throw new InvalidDataException($"Procedure package entry '{entry.FullName}' is empty or exceeds its {entryLimit / (1024 * 1024)} MiB limit.");

            expandedBytes = checked(expandedBytes + entry.Length);
            if (expandedBytes > MaximumExpandedBytes)
                throw new InvalidDataException("Expanded procedure package exceeds the 2 GiB safety limit.");
        }

        if (!entries.TryGetValue("procedure.json", out var manifestEntry))
            throw new InvalidDataException("Procedure package is missing procedure.json.");

        var manifestText = ReadTextEntry(manifestEntry, MaximumManifestBytes);
        var manifest = JsonSerializer.Deserialize<ProcedureManifest>(manifestText, JsonOptions)
            ?? throw new InvalidDataException("procedure.json is empty or invalid JSON.");
        if (!ValidateManifest(manifest, out var error))
            throw new InvalidDataException(error);

        var fixtureFiles = manifest.Fixtures
            .ToDictionary(f => f.File, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries.Values.Where(e => e.FullName.StartsWith("fixtures/", StringComparison.OrdinalIgnoreCase)))
        {
            if (!fixtureFiles.ContainsKey(entry.FullName))
                throw new InvalidDataException($"Fixture archive '{entry.FullName}' is not declared in procedure.json.");
        }

        foreach (var fixture in manifest.Fixtures)
        {
            if (!entries.TryGetValue(fixture.File, out var fixtureEntry))
                throw new InvalidDataException($"Declared fixture '{fixture.Id}' is missing package file '{fixture.File}'.");
            var actualHash = ComputeSha256(fixtureEntry);
            if (!string.Equals(actualHash, fixture.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Fixture '{fixture.Id}' SHA-256 does not match its manifest.");
        }

        var packageHash = ComputeFileSha256(archivePath);
        var finalDirectory = Path.Combine(paths.ProceduresDirectory, manifest.Id, manifest.Version);
        if (Directory.Exists(finalDirectory) || File.Exists(finalDirectory))
            throw new InvalidOperationException(
                $"Procedure '{manifest.Id}' version '{manifest.Version}' is already installed. Import a new version rather than replacing an installed package.");

        var stagingRoot = Path.Combine(paths.ProceduresDirectory, ".staging");
        Directory.CreateDirectory(stagingRoot);
        if (IsReparsePoint(stagingRoot))
            throw new InvalidOperationException("The Procedure staging directory must not be a symbolic link or reparse point.");
        var stagingDirectory = Path.Combine(stagingRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDirectory);
        try
        {
            File.WriteAllText(
                Path.Combine(stagingDirectory, "procedure.json"),
                manifestText,
                new UTF8Encoding(false));

            foreach (var entry in entries.Values)
            {
                if (entry.FullName.Equals("procedure.json", StringComparison.OrdinalIgnoreCase))
                    continue;

                var destination = Path.Combine(stagingDirectory, entry.FullName.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                using var input = entry.Open();
                using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                input.CopyTo(output);
            }

            File.WriteAllText(
                Path.Combine(stagingDirectory, "package.sha256"),
                packageHash + Environment.NewLine,
                new UTF8Encoding(false));

            var manifestHash = ComputeFileSha256(Path.Combine(stagingDirectory, "procedure.json"));
            File.WriteAllText(
                Path.Combine(stagingDirectory, "procedure.json.sha256"),
                manifestHash + Environment.NewLine,
                new UTF8Encoding(false));

            var installParent = Path.GetDirectoryName(finalDirectory)!;
            Directory.CreateDirectory(installParent);
            if (IsReparsePoint(installParent))
                throw new InvalidOperationException("The Procedure install directory must not be a symbolic link or reparse point.");
            Directory.Move(stagingDirectory, finalDirectory);
        }
        catch
        {
            TryDeleteDirectory(stagingDirectory);
            throw;
        }

        return new ProcedureImportResult(manifest, packageHash, finalDirectory);
    }

    public void RemoveImportedPackageIfUnchanged(string id, string version, string packageSha256)
    {
        var directory = Path.Combine(paths.ProceduresDirectory, id, version);
        var hashPath = Path.Combine(directory, "package.sha256");
        try
        {
            if (IsRegularFile(hashPath) &&
                string.Equals(File.ReadAllText(hashPath).Trim(), packageSha256, StringComparison.OrdinalIgnoreCase))
                TryDeleteDirectory(directory);
        }
        catch { /* Preserve the original bundle-import failure. */ }
    }

    private static bool ValidateManifest(ProcedureManifest manifest, out string error)
    {
        if (manifest.Schema != "mcbench-procedure/v1")
            error = "Procedure schema must be mcbench-procedure/v1.";
        else if (!IdPattern.IsMatch(manifest.Id))
            error = "Procedure ID must use 2-64 letters, numbers, dots, underscores, or hyphens.";
        else if (!VersionPattern.IsMatch(manifest.Version))
            error = "Procedure version contains unsupported characters.";
        else if (string.IsNullOrWhiteSpace(manifest.Name) || manifest.Name.Length > 120)
            error = "Procedure name is required and must be at most 120 characters.";
        else if (string.IsNullOrWhiteSpace(manifest.Publisher) || manifest.Publisher.Length > 100)
            error = "Procedure publisher is required and must be at most 100 characters.";
        else if (manifest.Description.Length > 2000)
            error = "Procedure description must be at most 2000 characters.";
        else if (manifest.MinecraftVersions.Count == 0 ||
                 manifest.MinecraftVersions.Any(v => v != "26.3"))
            error = "This MCBench build accepts procedures targeting Minecraft 26.3 only.";
        else if (manifest.Workloads.Count is < 1 or > MaximumWorkloads)
            error = $"A procedure must declare between 1 and {MaximumWorkloads} workloads.";
        else if (manifest.Fixtures.Count > 32)
            error = "A procedure may declare at most 32 world fixtures.";
        else
        {
            var fixtureIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var workloadIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var fixture in manifest.Fixtures)
            {
                if (!IdPattern.IsMatch(fixture.Id) || !fixtureIds.Add(fixture.Id))
                {
                    error = $"Fixture IDs must be valid and unique (problem at '{fixture.Id}').";
                    return false;
                }

                var expectedPrefix = $"fixtures/{fixture.Id}.";
                if (!fixture.File.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase) ||
                    !(fixture.File.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                      fixture.File.EndsWith(".mcworld", StringComparison.OrdinalIgnoreCase)))
                {
                    error = $"Fixture '{fixture.Id}' must use fixtures/{fixture.Id}.zip or .mcworld.";
                    return false;
                }
                if (!Sha256Pattern.IsMatch(fixture.Sha256))
                {
                    error = $"Fixture '{fixture.Id}' must declare a SHA-256 hash.";
                    return false;
                }
                if (fixture.MinecraftVersion != "26.3")
                {
                    error = $"Fixture '{fixture.Id}' must target Minecraft 26.3.";
                    return false;
                }
            }

            foreach (var workload in manifest.Workloads)
            {
                if (!IdPattern.IsMatch(workload.Id) || !workloadIds.Add(workload.Id))
                {
                    error = $"Workload IDs must be valid and unique (problem at '{workload.Id}').";
                    return false;
                }
                if (string.IsNullOrWhiteSpace(workload.Name) || workload.Name.Length > 120 ||
                    string.IsNullOrWhiteSpace(workload.Domain) || workload.Domain.Length > 80)
                {
                    error = $"Workload '{workload.Id}' needs a name and domain.";
                    return false;
                }
                if (workload.Description.Length > 2000 || workload.Actions.Count is < 1 or > MaximumActionsPerWorkload)
                {
                    error = $"Workload '{workload.Id}' has an oversized description or an invalid action count.";
                    return false;
                }
                if (workload.RuntimeTargets.Count == 0 ||
                    workload.RuntimeTargets.Any(runtime => !ImportPlanService.SupportedRuntimes.Contains(runtime)))
                {
                    error = $"Workload '{workload.Id}' must select one or more supported runtime targets.";
                    return false;
                }
                if (workload.FixtureId is not null && !fixtureIds.Contains(workload.FixtureId))
                {
                    error = $"Workload '{workload.Id}' references undeclared fixture '{workload.FixtureId}'.";
                    return false;
                }

                var requiredCapabilities = new HashSet<string>(workload.RequiredCapabilities, StringComparer.Ordinal);
                foreach (var capability in workload.RequiredCapabilities)
                {
                    if (!ProcedureCapabilityCatalog.TryGet(capability, out _))
                    {
                        error = $"Workload '{workload.Id}' requires unknown capability '{capability}'.";
                        return false;
                    }
                }

                if (workload.Measurements is null)
                {
                    error = $"Workload '{workload.Id}' has a null measurements list.";
                    return false;
                }
                if (workload.Measurements.Count > 8)
                {
                    error = $"Workload '{workload.Id}' may declare at most 8 measurement providers.";
                    return false;
                }

                var measurementKeys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var measurement in workload.Measurements)
                {
                    var providerName = measurement?.Provider ?? "<null>";
                    if (measurement is null ||
                        string.IsNullOrWhiteSpace(measurement.Provider) ||
                        !ProcedureCapabilityCatalog.TryGetMeasurementProviderCapability(
                            measurement.Provider, out var providerCapability))
                    {
                        error = $"Workload '{workload.Id}' declares unknown measurement provider '{providerName}'.";
                        return false;
                    }
                    if (!IsSlug(measurement.Profile))
                    {
                        error = $"Workload '{workload.Id}' provider '{measurement.Provider}' must declare a named profile ID.";
                        return false;
                    }
                    if (!measurementKeys.Add($"{measurement.Provider}/{measurement.Profile}"))
                    {
                        error = $"Workload '{workload.Id}' repeats measurement provider/profile '{measurement.Provider}/{measurement.Profile}'.";
                        return false;
                    }
                    if (measurement.Provider == "network-traffic")
                    {
                        if (measurement.Topology is not ("loopback" or "lan") ||
                            !InRange(measurement.DurationSeconds, 5, 600))
                        {
                            error = $"Workload '{workload.Id}' network-traffic measurement requires topology (loopback or lan) and durationSeconds (5-600).";
                            return false;
                        }
                        if (!workload.Actions.Any(action => action.Action == "orchestrate-network-clients"))
                        {
                            error = $"Workload '{workload.Id}' network-traffic measurement requires an orchestrate-network-clients action.";
                            return false;
                        }
                    }
                    else if (measurement.Topology is not null || measurement.DurationSeconds is not null)
                    {
                        error = $"Workload '{workload.Id}' provider '{measurement.Provider}' does not accept topology or durationSeconds options.";
                        return false;
                    }
                    if (!requiredCapabilities.Contains(providerCapability))
                    {
                        error = $"Workload '{workload.Id}' must list capability '{providerCapability}' because it declares measurement provider '{measurement.Provider}'.";
                        return false;
                    }
                }
                if (workload.Measurements.Count > 0 &&
                    !workload.Actions.Any(action => action.Action.StartsWith("run-", StringComparison.Ordinal)))
                {
                    error = $"Workload '{workload.Id}' declares measurements but has no run-* workload-engine action to define the measurement window.";
                    return false;
                }

                var actionIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var action in workload.Actions)
                {
                    if (!IdPattern.IsMatch(action.Id) || !actionIds.Add(action.Id))
                    {
                        error = $"Action IDs in workload '{workload.Id}' must be valid and unique (problem at '{action.Id}').";
                        return false;
                    }
                    if (!ValidateAction(action, fixtureIds, out error))
                    {
                        error = $"Workload '{workload.Id}', action '{action.Id}': {error}";
                        return false;
                    }
                    if (!ProcedureCapabilityCatalog.TryGetActionCapability(action.Action, out var actionCapability))
                    {
                        error = $"Workload '{workload.Id}' uses unsupported action '{action.Action}'.";
                        return false;
                    }
                    if (!requiredCapabilities.Contains(actionCapability))
                    {
                        error = $"Workload '{workload.Id}' must list capability '{actionCapability}' because action '{action.Action}' requires it.";
                        return false;
                    }
                }
            }

            error = "";
            return true;
        }

        return false;
    }

    private static bool ValidateAction(ProcedureAction action, HashSet<string> fixtureIds, out string error)
    {
        error = "";
        switch (action.Action)
        {
            case "wait-client-ready":
                if (!InRange(action.TimeoutSeconds, 15, 300))
                    error = "timeoutSeconds must be between 15 and 300.";
                break;
            case "open-singleplayer-world":
                if (string.IsNullOrWhiteSpace(action.WorldName) || action.WorldName.Length > 100 ||
                    action.WorldName.Contains('/') || action.WorldName.Contains('\\'))
                    error = "worldName must be a single existing Minecraft save folder name (1-100 characters).";
                break;
            case "wait-elapsed":
                if (!InRange(action.DurationSeconds, 1, 3600))
                    error = "durationSeconds must be between 1 and 3600.";
                break;
            case "clone-world-fixture":
            case "verify-world-fixture":
            case "restore-world-fixture":
                if (string.IsNullOrWhiteSpace(action.FixtureId) || !fixtureIds.Contains(action.FixtureId))
                    error = "fixtureId must refer to a fixture declared in the package.";
                break;
            case "assert-block":
                if (!HasPosition(action) || !IsResourceId(action.ExpectedBlock))
                    error = "x/y/z and a namespaced expectedBlock are required.";
                else if (action.TimeoutSeconds is not null && !InRange(action.TimeoutSeconds, 1, 1800))
                    error = "timeoutSeconds for assert-block must be between 1 and 1800 when supplied.";
                break;
            case "position-player-for-block":
                if (!HasPosition(action) || !IsResourceId(action.ExpectedBlock))
                    error = "x/y/z and a namespaced expectedBlock are required for player positioning.";
                break;
            case "interact-block":
                if (!HasPosition(action) || !IsResourceId(action.ExpectedBlock) ||
                    string.IsNullOrWhiteSpace(action.ExpectedState) ||
                    string.IsNullOrWhiteSpace(action.ResultingState) ||
                    action.ExpectedState.Length > 80 || action.ResultingState.Length > 80)
                    error = "x/y/z, expectedBlock, expectedState, and resultingState are required.";
                break;
            case "assert-entity-count":
                if (!IsResourceId(action.EntityType) || !InRange(action.ExpectedCount, 0, 100000))
                    error = "entityType and expectedCount (0-100000) are required.";
                break;
            case "wait-game-ticks":
                if (!InRange(action.Ticks, 1, 72000))
                    error = "ticks must be between 1 and 72000.";
                else if (action.TimeoutSeconds is not null && !InRange(action.TimeoutSeconds, 1, 1800))
                    error = "timeoutSeconds for wait-game-ticks must be between 1 and 1800 when supplied.";
                break;
            case "set-camera-preset":
                if (!IsSlug(action.CameraPreset))
                    error = "cameraPreset must be a named preset ID.";
                break;
            case "run-minebench-suite":
            case "run-minebench-custom-suite":
                if (!IsSlug(action.SuiteId))
                    error = "suiteId must be a named MineBench suite ID.";
                break;
            case "run-fabric-server-workload":
            case "run-horizon-client-benchmark":
            case "run-horizon-server-benchmark":
            case "run-calcite-server-benchmark":
                if (!IsSlug(action.ScenarioId))
                    error = "scenarioId must be a named, preconfigured scenario ID.";
                if (action.DurationSeconds is not null && !InRange(action.DurationSeconds, 1, 3600))
                    error = "durationSeconds must be between 1 and 3600 when supplied.";
                break;
            case "orchestrate-network-clients":
                if (!InRange(action.ConcurrentClients, 1, 128) ||
                    !InRange(action.DurationSeconds, 5, 600) ||
                    !InRange(action.PayloadBytes, 64, 1048576))
                    error = "concurrentClients (1-128), durationSeconds (5-600), and payloadBytes (64-1048576) are required.";
                break;
            default:
                error = $"unsupported action '{action.Action}'.";
                break;
        }

        return error.Length == 0;
    }

    private static bool HasPosition(ProcedureAction action) =>
        action.X is >= -30000000 and <= 30000000 &&
        action.Y is >= -2048 and <= 4096 &&
        action.Z is >= -30000000 and <= 30000000;

    private static bool InRange(int? value, int minimum, int maximum) =>
        value.HasValue && value.Value >= minimum && value.Value <= maximum;

    private static bool IsResourceId(string? value) => value is not null && ResourceIdPattern.IsMatch(value);
    private static bool IsSlug(string? value) => value is not null && SlugPattern.IsMatch(value);

    private static void ValidateEntryName(ZipArchiveEntry entry)
    {
        var name = entry.FullName;
        if (string.IsNullOrWhiteSpace(name) || name.Contains('\\') ||
            name.StartsWith("/", StringComparison.Ordinal))
            throw new InvalidDataException($"Procedure ZIP entry '{name}' has an unsafe path.");
        if (name.EndsWith("/", StringComparison.Ordinal))
        {
            if (!name.Equals("fixtures/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Only the fixtures/ directory entry is accepted.");
        }
        else if (name.Split('/').Any(part => part is "" or "." or ".."))
        {
            throw new InvalidDataException($"Procedure ZIP entry '{name}' has an unsafe path.");
        }

        var unixType = (entry.ExternalAttributes >> 16) & 0xF000;
        if (unixType == 0xA000)
            throw new InvalidDataException($"Procedure ZIP entry '{name}' is a symbolic link.");
    }

    private static string ReadTextEntry(ZipArchiveEntry entry, long maximumBytes)
    {
        using var input = entry.Open();
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (output.Length + read > maximumBytes)
                throw new InvalidDataException($"Procedure package entry '{entry.FullName}' exceeds its size limit.");
            output.Write(buffer, 0, read);
        }

        return new UTF8Encoding(false, true).GetString(output.ToArray());
    }

    private static string ComputeSha256(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static string ComputeFileSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static bool VerifyInstalledFixtures(ProcedureManifest manifest, string directory)
    {
        foreach (var fixture in manifest.Fixtures)
        {
            var path = Path.Combine(directory, fixture.File.Replace('/', Path.DirectorySeparatorChar));
            if (!IsRegularFile(path))
                return false;
            using var stream = File.OpenRead(path);
            var actual = Convert.ToHexString(SHA256.HashData(stream));
            if (!string.Equals(actual, fixture.Sha256, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }

    private static bool IsRegularFile(string path)
    {
        if (!File.Exists(path))
            return false;
        var attributes = File.GetAttributes(path);
        return (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;
    }

    private static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch { return true; }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch { /* Preserve the original import exception. */ }
    }
}
