using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using MCBench.Models;

namespace MCBench.Services;

public sealed class ModrinthPackBuilder(PortablePaths paths)
{
    private const int MaximumMods = 100;
    private const int MaximumDependencyDepth = 8;
    private const long MaximumModFileBytes = 256L * 1024 * 1024;
    private const long MaximumTotalModBytes = 2L * 1024 * 1024 * 1024;
    private static readonly Regex SafeFileName = new(@"^[A-Za-z0-9][A-Za-z0-9._+() -]{0,179}\.jar$", RegexOptions.Compiled);
    private static readonly Regex Sha1Pattern = new("^[0-9a-fA-F]{40}$", RegexOptions.Compiled);
    private static readonly Regex Sha512Pattern = new("^[0-9a-fA-F]{128}$", RegexOptions.Compiled);
    private static readonly HttpClient Api = CreateApiClient();
    private static readonly HttpClient Meta = CreateMetaClient();
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public Task<ModrinthPackBuild> BuildAsync(
        BenchmarkPlan plan,
        BenchmarkVariant variant,
        CancellationToken cancellationToken = default) =>
        BuildAsync(plan, variant, [], cancellationToken);

    public async Task<ModrinthPackBuild> BuildAsync(
        BenchmarkPlan plan,
        BenchmarkVariant variant,
        IReadOnlyList<LocalModFile> additionalMods,
        CancellationToken cancellationToken = default)
    {
        if (plan.Benchmark.Loader != "fabric")
            throw new InvalidOperationException("Automatic instance provisioning currently supports Fabric only.");
        if (string.IsNullOrWhiteSpace(plan.Benchmark.FabricLoaderVersion))
            throw new InvalidOperationException("benchmark.fabricLoaderVersion must pin an exact Fabric Loader version in the repository plan.");
        if (!Regex.IsMatch(plan.Benchmark.FabricLoaderVersion, @"^[0-9A-Za-z.+_-]{1,64}$"))
            throw new InvalidDataException("benchmark.fabricLoaderVersion contains unsupported characters.");
        await ValidateFabricLoaderAsync(
            plan.Benchmark.MinecraftVersion,
            plan.Benchmark.FabricLoaderVersion,
            cancellationToken);

        var filesByHash = new Dictionary<string, ModrinthPackFile>(StringComparer.OrdinalIgnoreCase);
        var fileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var completedVersions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rootProjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var mod in variant.Mods)
        {
            if (!string.Equals(mod.Source, "modrinth", StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException($"Variant '{variant.Name}' contains source '{mod.Source}'. This provisioner currently supports pinned Modrinth mods only.");
            if (string.IsNullOrWhiteSpace(mod.Project) || string.IsNullOrWhiteSpace(mod.Version))
                throw new InvalidDataException($"Every mod in variant '{variant.Name}' must specify a Modrinth project slug/ID and exact version ID.");
            if (!rootProjects.Add(mod.Project))
                throw new InvalidDataException($"Variant '{variant.Name}' repeats Modrinth project '{mod.Project}'.");
            var projectId = await GetProjectIdAsync(mod.Project, cancellationToken);
            await AddVersionAsync(
                mod.Version,
                projectId,
                plan.Benchmark.MinecraftVersion,
                filesByHash,
                fileNames,
                completedVersions,
                0,
                cancellationToken);
        }

        if (filesByHash.Count > MaximumMods)
            throw new InvalidDataException($"Resolved client mod count must not exceed {MaximumMods}; found {filesByHash.Count}. A zero-mod vanilla baseline is valid.");
        var localModFiles = new List<ModrinthResolvedFile>();
        foreach (var localMod in additionalMods)
        {
            if (!SafeFileName.IsMatch(localMod.FileName) ||
                localMod.FileName.Contains("..", StringComparison.Ordinal) ||
                !fileNames.Add(localMod.FileName))
                throw new InvalidDataException($"Additional local mod filename '{localMod.FileName}' is unsafe or conflicts with another mod.");
            var fileInfo = new FileInfo(localMod.FilePath);
            if (!fileInfo.Exists || fileInfo.Length is <= 0 or > MaximumModFileBytes)
                throw new InvalidDataException($"Additional local mod '{localMod.FileName}' is missing or exceeds the 256 MiB per-mod limit.");
            await using var localStream = File.OpenRead(localMod.FilePath);
            var localSha512 = Convert.ToHexString(await SHA512.HashDataAsync(localStream, cancellationToken)).ToLowerInvariant();
            localModFiles.Add(new ModrinthResolvedFile(localMod.FileName, fileInfo.Length, localSha512));
        }

        if (filesByHash.Count + localModFiles.Count > MaximumMods)
            throw new InvalidDataException($"Resolved client mod count including local adapter JARs must not exceed {MaximumMods}.");
        var totalModBytes = filesByHash.Values.Sum(x => x.FileSize) + localModFiles.Sum(x => x.FileSize);
        if (totalModBytes > MaximumTotalModBytes)
            throw new InvalidDataException(
                $"Resolved mod files total {totalModBytes / 1024d / 1024d:0} MiB, exceeding the 2 GiB provisioning safety limit.");

        var safePlanId = Regex.Replace(plan.Benchmark.Id, @"[^A-Za-z0-9._-]", "-");
        var safeVariantId = Regex.Replace(variant.Id, @"[^A-Za-z0-9._-]", "-");
        var uniqueSuffix = Guid.NewGuid().ToString("N")[..8];
        var uniqueName = $"MCBench-{safePlanId}-{safeVariantId}-{uniqueSuffix}";
        if (uniqueName.Length > 72)
            uniqueName = uniqueName[..72];
        var index = new ModrinthIndex
        {
            VersionId = $"{safePlanId}-{safeVariantId}-{Guid.NewGuid():N}",
            Name = uniqueName,
            Summary = "Generated by MCBench from a commit-pinned benchmark plan.",
            Files = filesByHash.Values.OrderBy(x => x.Path, StringComparer.OrdinalIgnoreCase).ToList(),
            Dependencies = new Dictionary<string, string>
            {
                ["minecraft"] = plan.Benchmark.MinecraftVersion,
                ["fabric-loader"] = plan.Benchmark.FabricLoaderVersion
            }
        };

        var packDirectory = Path.Combine(paths.CacheDirectory, "GeneratedPacks");
        Directory.CreateDirectory(packDirectory);
        var packPath = Path.Combine(packDirectory, $"{safePlanId}-{safeVariantId}-{Guid.NewGuid():N}.mrpack");
        using (var archive = ZipFile.Open(packPath, ZipArchiveMode.Create))
        {
            // ZipArchive permits only one writable entry stream at a time. Keep the
            // manifest stream's lifetime inside this scope so it is closed before
            // CreateEntry is called for any bundled local adapter JAR.
            var entry = archive.CreateEntry("modrinth.index.json", CompressionLevel.Optimal);
            await using (var stream = entry.Open())
            {
                await JsonSerializer.SerializeAsync(stream, index, JsonOptions, cancellationToken);
            }

            foreach (var localMod in additionalMods)
            {
                var modEntry = archive.CreateEntry($"overrides/mods/{localMod.FileName}", CompressionLevel.Optimal);
                await using var output = modEntry.Open();
                await using var input = File.OpenRead(localMod.FilePath);
                await input.CopyToAsync(output, cancellationToken);
            }
        }

        var resolvedFiles = filesByHash.Values
            .Select(file => new ModrinthResolvedFile(
                file.Path["mods/".Length..],
                file.FileSize,
                file.Hashes["sha512"]))
            .Concat(localModFiles)
            .ToArray();
        return new ModrinthPackBuild(
            packPath,
            uniqueName,
            resolvedFiles.Length,
            resolvedFiles.Sum(x => x.FileSize),
            resolvedFiles);
    }

    private async Task AddVersionAsync(
        string versionId,
        string expectedProjectId,
        string minecraftVersion,
        Dictionary<string, ModrinthPackFile> filesByHash,
        HashSet<string> fileNames,
        HashSet<string> completedVersions,
        int depth,
        CancellationToken cancellationToken)
    {
        if (depth > MaximumDependencyDepth)
            throw new InvalidDataException($"Modrinth dependency chain exceeds {MaximumDependencyDepth} levels.");
        if (!completedVersions.Add(versionId))
            return;
        if (completedVersions.Count > MaximumMods * 2)
            throw new InvalidDataException("Modrinth dependency graph is too large (more than 200 version nodes).");

        var encodedId = Uri.EscapeDataString(versionId);
        using var response = await Api.GetAsync($"/v2/version/{encodedId}", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidDataException($"Modrinth version ID '{versionId}' was not found.");
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellationToken));
        var root = document.RootElement;

        var returnedProject = GetString(root, "project_id");
        if (!string.Equals(returnedProject, expectedProjectId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Modrinth version '{versionId}' belongs to project '{returnedProject}', not expected project '{expectedProjectId}'.");

        if (!ArrayContains(root, "game_versions", minecraftVersion) ||
            !ArrayContains(root, "loaders", "fabric"))
            throw new InvalidDataException($"Modrinth version '{versionId}' is not compatible with Minecraft {minecraftVersion} / Fabric.");
        if (root.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String &&
            status.GetString() is "archived" or "draft")
            throw new InvalidDataException($"Modrinth version '{versionId}' has status '{status.GetString()}' and cannot be installed.");

        if (root.TryGetProperty("files", out var filesElement) &&
            filesElement.ValueKind == JsonValueKind.Array)
        {
            var primaryFiles = filesElement.EnumerateArray()
                .Where(f => f.TryGetProperty("primary", out var primary) && primary.ValueKind == JsonValueKind.True)
                .ToArray();
            var candidates = primaryFiles.Length > 0 ? primaryFiles : filesElement.EnumerateArray().ToArray();
            if (candidates.Length == 0)
                throw new InvalidDataException($"Modrinth version '{versionId}' has no downloadable files.");

            var file = candidates[0];
            var fileName = GetString(file, "filename");
            var urlText = GetString(file, "url");
            var size = file.TryGetProperty("size", out var sizeElement) ? sizeElement.GetInt64() : 0;
            if (!SafeFileName.IsMatch(fileName) || fileName.Contains("..", StringComparison.Ordinal))
                throw new InvalidDataException($"Modrinth version '{versionId}' has an unsafe or unsupported client file name '{fileName}'.");
            if (size is <= 0 or > MaximumModFileBytes)
                throw new InvalidDataException($"Modrinth file '{fileName}' has an invalid or excessive size.");
            if (!Uri.TryCreate(urlText, UriKind.Absolute, out var fileUri) ||
                fileUri.Scheme != Uri.UriSchemeHttps ||
                !string.Equals(fileUri.Host, "cdn.modrinth.com", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Modrinth file '{fileName}' does not use the trusted HTTPS Modrinth CDN.");

            var hashes = file.GetProperty("hashes");
            var sha1 = GetString(hashes, "sha1").ToLowerInvariant();
            var sha512 = GetString(hashes, "sha512").ToLowerInvariant();
            if (!Sha1Pattern.IsMatch(sha1) || !Sha512Pattern.IsMatch(sha512))
                throw new InvalidDataException($"Modrinth file '{fileName}' does not have valid SHA-1 and SHA-512 hashes.");

            if (file.TryGetProperty("env", out var env) && env.ValueKind == JsonValueKind.Object &&
                env.TryGetProperty("client", out var clientSide) && clientSide.ValueKind == JsonValueKind.String &&
                clientSide.GetString() == "unsupported")
            {
                // Client-only Prism instances do not install explicitly server-only mods.
            }
            else
            {
                if (!fileNames.Add(fileName))
                    throw new InvalidDataException($"Two resolved mod versions use the same filename '{fileName}'. Pin a non-conflicting file set.");
                var packFile = new ModrinthPackFile
                {
                    Path = $"mods/{fileName}",
                    Hashes = new Dictionary<string, string> { ["sha1"] = sha1, ["sha512"] = sha512 },
                    Downloads = [fileUri.AbsoluteUri],
                    FileSize = size
                };
                if (file.TryGetProperty("env", out var fileEnv) && fileEnv.ValueKind == JsonValueKind.Object)
                    packFile.Env = JsonSerializer.Deserialize<Dictionary<string, string>>(fileEnv.GetRawText(), JsonOptions);
                filesByHash[sha512] = packFile;
            }
        }

        if (root.TryGetProperty("dependencies", out var dependencies) &&
            dependencies.ValueKind == JsonValueKind.Array)
        {
            foreach (var dependency in dependencies.EnumerateArray())
            {
                var dependencyType = GetString(dependency, "dependency_type");
                if (!string.Equals(dependencyType, "required", StringComparison.OrdinalIgnoreCase))
                    continue;

                var dependencyVersion = GetString(dependency, "version_id");
                var dependencyProject = GetString(dependency, "project_id");
                if (string.IsNullOrWhiteSpace(dependencyVersion) || string.IsNullOrWhiteSpace(dependencyProject))
                    throw new InvalidDataException(
                        $"Modrinth version '{versionId}' declares a required dependency without an immutable version ID. MCBench will not guess a version; choose a release whose required dependencies are fully pinned by Modrinth.");

                await AddVersionAsync(
                    dependencyVersion,
                    dependencyProject,
                    minecraftVersion,
                    filesByHash,
                    fileNames,
                    completedVersions,
                    depth + 1,
                    cancellationToken);
            }
        }
    }

    private static async Task<string> GetProjectIdAsync(string projectSlugOrId, CancellationToken cancellationToken)
    {
        using var response = await Api.GetAsync($"/v2/project/{Uri.EscapeDataString(projectSlugOrId)}", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidDataException($"Modrinth project '{projectSlugOrId}' was not found.");
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellationToken));
        return GetString(document.RootElement, "id");
    }

    private static async Task ValidateFabricLoaderAsync(
        string minecraftVersion,
        string requestedLoaderVersion,
        CancellationToken cancellationToken)
    {
        using var response = await Meta.GetAsync(
            $"/v2/versions/loader/{Uri.EscapeDataString(minecraftVersion)}",
            cancellationToken);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellationToken));
        var found = document.RootElement.EnumerateArray().Any(item =>
            item.TryGetProperty("loader", out var loader) &&
            loader.TryGetProperty("version", out var version) &&
            string.Equals(version.GetString(), requestedLoaderVersion, StringComparison.Ordinal));
        if (!found)
            throw new InvalidDataException(
                $"Fabric Loader version '{requestedLoaderVersion}' is not listed as compatible with Minecraft {minecraftVersion}. Check the pinned loader version in the repository plan.");
    }

    private static bool ArrayContains(JsonElement root, string propertyName, string value)
    {
        return root.TryGetProperty(propertyName, out var property) &&
               property.ValueKind == JsonValueKind.Array &&
               property.EnumerateArray().Any(x =>
                   x.ValueKind == JsonValueKind.String &&
                   string.Equals(x.GetString(), value, StringComparison.OrdinalIgnoreCase));
    }

    private static string GetString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var property) &&
               property.ValueKind == JsonValueKind.String
            ? property.GetString() ?? ""
            : "";
    }

    private static HttpClient CreateApiClient()
    {
        var client = new HttpClient { BaseAddress = new Uri("https://api.modrinth.com"), Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MCBench/0.2 (+https://github.com/HeyBroy0/Minecraft-Runtime-Testing-Modpack-Comparisons-Local)");
        return client;
    }

    private static HttpClient CreateMetaClient()
    {
        var client = new HttpClient { BaseAddress = new Uri("https://meta.fabricmc.net"), Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MCBench/0.2");
        return client;
    }

    private sealed class ModrinthIndex
    {
        public int FormatVersion { get; set; } = 1;
        public string Game { get; set; } = "minecraft";
        public string VersionId { get; set; } = "";
        public string Name { get; set; } = "";
        public string Summary { get; set; } = "";
        public List<ModrinthPackFile> Files { get; set; } = [];
        public Dictionary<string, string> Dependencies { get; set; } = [];
    }

    private sealed class ModrinthPackFile
    {
        public string Path { get; set; } = "";
        public Dictionary<string, string> Hashes { get; set; } = [];
        public List<string> Downloads { get; set; } = [];
        public long FileSize { get; set; }
        public Dictionary<string, string>? Env { get; set; }
    }
}

public sealed record LocalModFile(string FilePath, string FileName);

public sealed record ModrinthResolvedFile(string FileName, long FileSize, string Sha512);

public sealed record ModrinthPackBuild(
    string ArchivePath,
    string UniquePackName,
    int ModFileCount,
    long TotalBytes,
    IReadOnlyList<ModrinthResolvedFile> Files);
