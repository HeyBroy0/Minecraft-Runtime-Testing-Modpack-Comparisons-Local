using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using MCBench.Models;

namespace MCBench.Services;

/// <summary>
/// Resolves every variant before importing any of them, uses Prism's native .mrpack importer,
/// then verifies exact components and mod files. Existing instances are never edited or deleted.
/// </summary>
public sealed class PrismInstanceProvisioner(
    PrismService prism,
    ModrinthPackBuilder packBuilder,
    AdapterPackageRegistry adapterPackages)
{
    private static readonly TimeSpan ImportTimeout = TimeSpan.FromMinutes(8);
    private static readonly TimeSpan FileVerificationTimeout = TimeSpan.FromMinutes(8);

    public Task<IReadOnlyList<PrismInstanceInfo>> ProvisionAsync(
        BenchmarkPlan plan,
        string prismExecutablePath,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default) =>
        ProvisionCoreAsync(plan, prismExecutablePath, allowSingleVariant: false, progress, cancellationToken);

    /// <summary>
    /// Provisions Prism/Fabric client candidates from a new Import Plan. It deliberately does not
    /// execute Procedures: provisioning only creates/verifies the candidate runtime environment.
    /// </summary>
    public async Task<IReadOnlyList<PrismInstanceInfo>> ProvisionAsync(
        ImportPlan plan,
        string prismExecutablePath,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (plan.Candidates.Count is < 1 or > 4)
            throw new InvalidOperationException("Import Plan Prism provisioning currently supports 1 to 4 client candidates.");
        if (plan.Target.MinecraftVersion != "26.3" || plan.Target.JavaMajor != 25)
            throw new InvalidOperationException("Import Plan provisioning currently requires Minecraft 26.3 and Java 25.");
        if (string.IsNullOrWhiteSpace(plan.Target.FabricLoaderVersion))
            throw new InvalidOperationException("Pin target.fabricLoaderVersion before provisioning.");
        var unsupported = plan.Candidates
            .Where(candidate => candidate.Runtime != "prism-fabric-client")
            .Select(candidate => $"{candidate.Id} ({candidate.Runtime})")
            .ToArray();
        if (unsupported.Length > 0)
            throw new NotSupportedException(
                "This provisioning path currently creates Prism/Fabric client instances only. Unsupported candidates: " +
                string.Join(", ", unsupported));

        var provisioningPlan = new BenchmarkPlan
        {
            Schema = "mcbench/v1",
            Benchmark = new BenchmarkDefinition
            {
                Id = plan.Plan.Id,
                Name = plan.Plan.Name,
                MinecraftVersion = plan.Target.MinecraftVersion,
                Loader = "fabric",
                FabricLoaderVersion = plan.Target.FabricLoaderVersion,
                JavaMajor = plan.Target.JavaMajor
            },
            Environment = new EnvironmentDefinition
            {
                Client = false,
                Server = false,
                Network = false,
                ProcessObservation = true,
                Execution = "sequential"
            },
            Variants = plan.Candidates.Select(candidate => new BenchmarkVariant
            {
                Id = candidate.Id,
                Name = candidate.Name,
                PrismInstanceId = candidate.PrismInstanceId ?? "",
                Mods = candidate.Mods
            }).ToList()
        };

        var additionalMods = ResolveControlBridgeMods();
        IReadOnlyList<PrismInstanceInfo> instances;
        try
        {
            instances = await ProvisionCoreAsync(
                provisioningPlan, prismExecutablePath, allowSingleVariant: true,
                progress, cancellationToken, additionalMods);
        }
        catch
        {
            // Preserve instance IDs for variants Prism successfully created before a later variant failed.
            for (var i = 0; i < plan.Candidates.Count; i++)
                plan.Candidates[i].PrismInstanceId = provisioningPlan.Variants[i].PrismInstanceId;
            throw;
        }

        for (var i = 0; i < plan.Candidates.Count; i++)
            plan.Candidates[i].PrismInstanceId = instances[i].Id;
        return instances;
    }

    private async Task<IReadOnlyList<PrismInstanceInfo>> ProvisionCoreAsync(
        BenchmarkPlan plan,
        string prismExecutablePath,
        bool allowSingleVariant,
        IProgress<string>? progress,
        CancellationToken cancellationToken,
        IReadOnlyList<LocalModFile>? additionalMods = null)
    {
        using var provisioningBudget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        provisioningBudget.CancelAfter(TimeSpan.FromMinutes(30));
        cancellationToken = provisioningBudget.Token;

        var minimumVariants = allowSingleVariant ? 1 : 2;
        if (plan.Variants.Count < minimumVariants || plan.Variants.Count > 4)
            throw new InvalidOperationException(allowSingleVariant
                ? "Import Plan provisioning supports 1 to 4 Prism candidates."
                : "Legacy comparison-plan provisioning supports 2 to 4 variants.");
        if (string.IsNullOrWhiteSpace(plan.Benchmark.FabricLoaderVersion))
            throw new InvalidOperationException("Pin benchmark.fabricLoaderVersion in the repository plan before provisioning.");

        // Resolve all metadata and build all archives before asking Prism to create any instances.
        // A bad version in the final variant therefore cannot leave earlier variants half-provisioned.
        var prepared = new List<(BenchmarkVariant Variant, ModrinthPackBuild Pack)>();
        foreach (var variant in plan.Variants)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report($"Resolving exact Modrinth versions for '{variant.Name}'.");
            var pack = await packBuilder.BuildAsync(plan, variant, additionalMods ?? [], cancellationToken);
            prepared.Add((variant, pack));
        }

        var provisioned = new List<PrismInstanceInfo>();
        foreach (var item in prepared)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var variant = item.Variant;
            var pack = item.Pack;

            if (!string.IsNullOrWhiteSpace(variant.PrismInstanceId) &&
                prism.TryGetInstanceDirectory(variant.PrismInstanceId, out var existingDirectory))
            {
                var existing = prism.ListInstalledInstances()
                    .FirstOrDefault(x => string.Equals(x.Id, variant.PrismInstanceId, StringComparison.OrdinalIgnoreCase))
                    ?? new PrismInstanceInfo(variant.PrismInstanceId, existingDirectory!, variant.PrismInstanceId);

                if (additionalMods is { Count: > 0 })
                {
                    VerifyManagedInstance(existing.DirectoryPath, existing.Id);
                    await InstallAdditionalModsAsync(existing, additionalMods, progress, cancellationToken);
                }

                variant.PrismInstanceId = existing.Id;
                progress?.Report($"Checking existing instance '{existing.Id}' before resuming provisioning.");
                await VerifyInstanceAsync(existing, pack.Files, plan, progress, cancellationToken);
                provisioned.Add(existing);
                continue;
            }

            var before = prism.ListInstalledInstances()
                .Select(x => x.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var requiredFreeBytes = checked(pack.TotalBytes + 3L * 1024 * 1024 * 1024);
            var availableFreeBytes = GetAvailableDiskSpace(prism.InstancesDirectory);
            if (availableFreeBytes < requiredFreeBytes)
            {
                throw new IOException(
                    $"Prism profile drive has only {availableFreeBytes / 1024d / 1024d / 1024d:0.0} GiB free. " +
                    $"Provisioning '{variant.Name}' requires at least {requiredFreeBytes / 1024d / 1024d / 1024d:0.0} GiB free " +
                    "(resolved mod payload plus a 3 GiB Minecraft/libraries safety reserve). Free disk space and retry.");
            }

            progress?.Report(
                $"Importing '{variant.Name}' into the selected Prism data profile ({pack.ModFileCount} mod files, {pack.TotalBytes / 1024d / 1024d:0.0} MiB). " +
                $"Available disk space: {availableFreeBytes / 1024d / 1024d / 1024d:0.0} GiB.");

            using (var importProcess = prism.ImportModpack(prismExecutablePath, pack.ArchivePath))
            {
                progress?.Report($"Prism import request sent (process {importProcess.Id}) using data root '{prism.InstancesDirectory}'.");
                // Once Prism has been asked to import, let its separate GUI operation settle even
                // if the user cancels. The app does not kill Prism; it must discover/checkpoint
                // any instance that the import has already created.
                await Task.Delay(TimeSpan.FromSeconds(2), CancellationToken.None);
                if (importProcess.HasExited && SafeExitCode(importProcess) != 0)
                    throw new InvalidOperationException(
                        $"Prism's import command exited with code {SafeExitCode(importProcess)}. Make sure Prism is installed and the selected Prism data profile can be opened.");
            }

            // Prism import is a separate GUI process and is not force-terminated on cancellation.
            // Once requested, finish discovering the created folder for at most the fixed 8-minute
            // timeout so the generated ID can be checkpointed rather than creating a duplicate.
            var instance = await WaitForNewInstanceAsync(before, CancellationToken.None);
            // Persist the ID in the in-memory plan before verification so a failed verification
            // can be diagnosed/resumed without losing track of the created Prism instance.
            variant.PrismInstanceId = instance.Id;
            await VerifyInstanceAsync(instance, pack.Files, plan, progress, cancellationToken);
            if (additionalMods is { Count: > 0 })
                WriteManagedInstanceMarker(instance, plan.Benchmark.Id, variant.Id);
            provisioned.Add(instance);
            progress?.Report($"Provisioned '{variant.Name}' as Prism instance '{instance.Id}'.");
        }

        return provisioned;
    }

    private IReadOnlyList<LocalModFile> ResolveControlBridgeMods()
    {
        var packages = adapterPackages.GetInstalledPackages();
        var bridge = packages
            .Where(package =>
                package.Manifest.HostIntegrationId == AdapterPackageRegistry.PrismFabricControlHostIntegrationId &&
                package.Manifest.Version == PrismFabricClientRuntimeAdapter.BridgeVersion)
            .OrderByDescending(package => package.Manifest.Version, StringComparer.Ordinal)
            .FirstOrDefault();
        var tickAdapter = packages
            .Where(package =>
                package.Manifest.HostIntegrationId == AdapterPackageRegistry.PrismFabricGameTickHostIntegrationId &&
                package.Manifest.Version == FabricGameTickWaitActionAdapter.ExtensionVersion)
            .OrderByDescending(package => package.Manifest.Version, StringComparer.Ordinal)
            .FirstOrDefault();

        if (tickAdapter is not null && bridge is null)
            throw new InvalidOperationException(
                "The Fabric Game Tick Wait add-on requires the Prism/Fabric Control Bridge Adapter Package to be installed first.");
        if (bridge is null)
            return [];

        var result = new List<LocalModFile>
        {
            ResolveAdapterMod(bridge, "Control Bridge")
        };
        if (tickAdapter is not null)
            result.Add(ResolveAdapterMod(tickAdapter, "Game Tick Wait"));

        return result;
    }

    private static LocalModFile ResolveAdapterMod(InstalledAdapterPackage package, string displayName)
    {
        if (package.Manifest.Artifact is null || !package.ArtifactVerified)
            throw new InvalidDataException($"The installed {displayName} Adapter Package has no verified Fabric companion JAR.");
        var path = Path.Combine(package.InstallDirectory,
            package.Manifest.Artifact.File.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
            throw new FileNotFoundException($"The installed {displayName} companion JAR is missing.", path);
        return new LocalModFile(path, Path.GetFileName(path));
    }

    private static async Task InstallAdditionalModsAsync(
        PrismInstanceInfo instance,
        IReadOnlyList<LocalModFile> additionalMods,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        var modsDirectory = Path.Combine(instance.DirectoryPath, "minecraft", "mods");
        Directory.CreateDirectory(modsDirectory);

        foreach (var mod in additionalMods)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = Path.GetFullPath(mod.FilePath);
            if (!File.Exists(source))
                throw new FileNotFoundException($"Adapter companion JAR '{mod.FileName}' is missing.", source);

            var target = Path.Combine(modsDirectory, mod.FileName);
            if (File.Exists(target))
            {
                var targetHash = await HashSha512Async(target, cancellationToken);
                var sourceHash = await HashSha512Async(source, cancellationToken);
                if (!string.Equals(targetHash, sourceHash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(
                        $"Managed Prism instance '{instance.Id}' already contains a different '{mod.FileName}'. It was not overwritten.");
                continue;
            }

            var temporary = target + ".mcbench-" + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await using (var input = File.OpenRead(source))
                await using (var output = new FileStream(
                    temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 128, useAsync: true))
                {
                    await input.CopyToAsync(output, cancellationToken);
                    await output.FlushAsync(cancellationToken);
                }

                var sourceHashAfterCopy = await HashSha512Async(source, cancellationToken);
                var copiedHash = await HashSha512Async(temporary, cancellationToken);
                if (!string.Equals(sourceHashAfterCopy, copiedHash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Copied adapter JAR '{mod.FileName}' failed SHA-512 verification.");
                File.Move(temporary, target, overwrite: false);
                progress?.Report($"Installed supplemental adapter JAR '{mod.FileName}' into managed Prism instance '{instance.Id}'.");
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
            }
        }
    }

    private static async Task<string> HashSha512Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var digest = await SHA512.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(digest).ToLowerInvariant();
    }

    private static void WriteManagedInstanceMarker(PrismInstanceInfo instance, string planId, string candidateId)
    {
        var path = Path.Combine(instance.DirectoryPath, "mcbench-managed.json");
        var marker = new
        {
            schema = "mcbench/managed-instance/v1",
            instanceId = instance.Id,
            planId,
            candidateId,
            createdUtc = DateTimeOffset.UtcNow
        };
        File.WriteAllText(path, JsonSerializer.Serialize(marker, new JsonSerializerOptions { WriteIndented = true }),
            new System.Text.UTF8Encoding(false));
    }

    private static void VerifyManagedInstance(string instanceDirectory, string instanceId)
    {
        var path = Path.Combine(instanceDirectory, "mcbench-managed.json");
        if (!File.Exists(path))
            throw new InvalidOperationException(
                $"Prism instance '{instanceId}' was not created by MCBench. The Control Bridge will not modify a manually selected Prism instance. Clear the candidate instance ID and provision a fresh MCBench instance.");
        using var marker = JsonDocument.Parse(File.ReadAllText(path));
        if (!marker.RootElement.TryGetProperty("instanceId", out var storedId) ||
            !string.Equals(storedId.GetString(), instanceId, StringComparison.Ordinal))
            throw new InvalidDataException($"Prism instance '{instanceId}' has an invalid MCBench ownership marker.");
    }

    private async Task<PrismInstanceInfo> WaitForNewInstanceAsync(
        HashSet<string> before,
        CancellationToken cancellationToken)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < ImportTimeout)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var added = prism.ListInstalledInstances()
                .Where(x => !before.Contains(x.Id))
                .ToArray();

            if (added.Length == 1)
                return added[0];
            if (added.Length > 1)
                throw new InvalidOperationException(
                    "Prism created more than one new instance during a single import. No instance was deleted; inspect the Prism profile before retrying.");

            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
        }

        throw new TimeoutException(
            $"Prism did not create a new instance in '{prism.InstancesDirectory}' within 8 minutes. " +
            "Make sure Prism is using the selected data profile, complete any visible import prompt, and check Prism's launcher log. " +
            "The generated .mrpack is preserved in Data/Cache/GeneratedPacks.");
    }

    private static async Task VerifyInstanceAsync(
        PrismInstanceInfo instance,
        IReadOnlyList<ModrinthResolvedFile> expected,
        BenchmarkPlan plan,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        VerifyPackComponents(instance, plan);

        var modDirectory = Path.Combine(instance.DirectoryPath, "minecraft", "mods");
        var expectedNames = expected.Select(x => x.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < FileVerificationTimeout)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var allPresent = expected.All(file =>
            {
                var path = Path.Combine(modDirectory, file.FileName);
                return File.Exists(path) && new FileInfo(path).Length == file.FileSize;
            });
            if (allPresent)
                break;

            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
        }

        var missing = expected
            .Where(file =>
            {
                var path = Path.Combine(modDirectory, file.FileName);
                return !File.Exists(path) || new FileInfo(path).Length != file.FileSize;
            })
            .Select(x => x.FileName)
            .Take(10)
            .ToArray();
        if (missing.Length > 0)
            throw new TimeoutException(
                $"Prism created instance '{instance.Id}', but did not finish installing all expected mod files within 8 minutes. " +
                $"Missing/incomplete: {string.Join(", ", missing)}. The instance was not deleted or launched.");

        var installedJarNames = Directory.Exists(modDirectory)
            ? Directory.EnumerateFiles(modDirectory, "*.jar", SearchOption.TopDirectoryOnly)
                .Select(Path.GetFileName)
                .Where(x => x is not null)
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unexpected = installedJarNames.Except(expectedNames, StringComparer.OrdinalIgnoreCase).Take(10).ToArray();
        if (unexpected.Length > 0)
            throw new InvalidDataException(
                $"Prism instance '{instance.Id}' contains extra mod JARs not listed by the pinned plan: {string.Join(", ", unexpected)}. " +
                "The instance was left untouched; remove or review these files manually before benchmarking.");

        foreach (var file in expected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.Combine(modDirectory, file.FileName);
            await using var stream = File.OpenRead(path);
            var digest = await SHA512.HashDataAsync(stream, cancellationToken);
            var actual = Convert.ToHexString(digest).ToLowerInvariant();
            if (!string.Equals(actual, file.Sha512, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    $"Installed file '{file.FileName}' in Prism instance '{instance.Id}' failed SHA-512 verification. " +
                    "The instance was left in place for inspection; it will not be launched.");
        }

        progress?.Report($"Verified Minecraft/Fabric components and {expected.Count} Modrinth mod files in '{instance.Id}'.");
    }

    private static void VerifyPackComponents(PrismInstanceInfo instance, BenchmarkPlan plan)
    {
        var packPath = Path.Combine(instance.DirectoryPath, "mmc-pack.json");
        if (!File.Exists(packPath))
            throw new InvalidDataException($"Prism instance '{instance.Id}' has no mmc-pack.json component manifest.");

        using var document = JsonDocument.Parse(File.ReadAllText(packPath));
        if (!document.RootElement.TryGetProperty("components", out var components) ||
            components.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"Prism instance '{instance.Id}' has an invalid component manifest.");

        var minecraftVersion = FindComponentVersion(components, "net.minecraft");
        var fabricVersion = FindComponentVersion(components, "net.fabricmc.fabric-loader");
        if (!string.Equals(minecraftVersion, plan.Benchmark.MinecraftVersion, StringComparison.Ordinal))
            throw new InvalidDataException(
                $"Prism instance '{instance.Id}' resolved Minecraft '{minecraftVersion}', expected '{plan.Benchmark.MinecraftVersion}'.");
        if (!string.Equals(fabricVersion, plan.Benchmark.FabricLoaderVersion, StringComparison.Ordinal))
            throw new InvalidDataException(
                $"Prism instance '{instance.Id}' resolved Fabric Loader '{fabricVersion}', expected '{plan.Benchmark.FabricLoaderVersion}'.");
    }

    private static string? FindComponentVersion(JsonElement components, string uid)
    {
        foreach (var component in components.EnumerateArray())
        {
            if (component.TryGetProperty("uid", out var componentUid) &&
                componentUid.ValueKind == JsonValueKind.String &&
                string.Equals(componentUid.GetString(), uid, StringComparison.Ordinal) &&
                component.TryGetProperty("version", out var version) &&
                version.ValueKind == JsonValueKind.String)
                return version.GetString();
        }

        return null;
    }

    private static long GetAvailableDiskSpace(string path)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(path));
        if (string.IsNullOrWhiteSpace(root))
            throw new IOException("Could not determine the drive containing the Prism profile.");

        var drive = new DriveInfo(root);
        if (!drive.IsReady)
            throw new IOException($"The Prism profile drive '{root}' is not ready.");
        return drive.AvailableFreeSpace;
    }

    private static int SafeExitCode(Process process)
    {
        try { return process.ExitCode; }
        catch { return 0; }
    }
}
