using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;
using MCBench.Models;

namespace MCBench.Services;

/// <summary>
/// Installs data-only module descriptors. Module packages are never loaded as .NET assemblies,
/// scripts, or executables. The adapter identifier must map to an adapter compiled into MCBench.
/// </summary>
public sealed class ModuleRegistry(PortablePaths paths)
{
    private const long MaximumPackageBytes = 2 * 1024 * 1024;
    private const long MaximumExpandedBytes = 512 * 1024;
    private const int MaximumEntries = 3;
    private static readonly Regex IdPattern = new(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,47}$", RegexOptions.Compiled);
    private static readonly Regex VersionPattern = new(@"^[0-9A-Za-z][0-9A-Za-z.+-]{0,63}$", RegexOptions.Compiled);
    private static readonly HashSet<string> SupportedAdapters = new(StringComparer.Ordinal)
    {
        "minecraft-process-observer"
    };
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true
    };

    public IReadOnlyList<ModuleManifest> GetAvailableModules()
    {
        var modules = new List<ModuleManifest> { BuiltInModule() };
        if (!Directory.Exists(paths.ModulesDirectory))
            return modules;

        foreach (var idDirectory in Directory.EnumerateDirectories(paths.ModulesDirectory))
        {
            if ((File.GetAttributes(idDirectory) & FileAttributes.ReparsePoint) != 0)
                continue;

            foreach (var versionDirectory in Directory.EnumerateDirectories(idDirectory))
            {
                if ((File.GetAttributes(versionDirectory) & FileAttributes.ReparsePoint) != 0)
                    continue;

                var manifestPath = Path.Combine(versionDirectory, "module.json");
                try
                {
                    var info = new FileInfo(manifestPath);
                    if (!info.Exists || info.Length > 64 * 1024)
                        continue;

                    var manifest = JsonSerializer.Deserialize<ModuleManifest>(
                        File.ReadAllText(manifestPath), JsonOptions);
                    if (manifest is not null && ValidateManifest(manifest, out _))
                        modules.Add(manifest);
                }
                catch
                {
                    // An invalid module is ignored; it cannot prevent the app from starting.
                }
            }
        }

        return modules
            .GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(m => m.Version, StringComparer.Ordinal).First())
            .OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public bool TryGetModule(string id, out ModuleManifest? manifest)
    {
        manifest = GetAvailableModules().FirstOrDefault(
            m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
        return manifest is not null;
    }

    public bool SupportsAdapter(string moduleId, string adapter)
    {
        return TryGetModule(moduleId, out var manifest) &&
            manifest is not null &&
            string.Equals(manifest.Adapter, adapter, StringComparison.Ordinal);
    }

    public ModuleImportResult ImportPackage(string archivePath)
    {
        var packageInfo = new FileInfo(archivePath);
        if (!packageInfo.Exists)
            throw new FileNotFoundException("Module package was not found.", archivePath);
        if (packageInfo.Length is <= 0 or > MaximumPackageBytes)
            throw new InvalidDataException("Module ZIP must be between 1 byte and 2 MiB.");

        using var archive = ZipFile.OpenRead(archivePath);
        if (archive.Entries.Count is < 1 or > MaximumEntries)
            throw new InvalidDataException("Module ZIP must contain 1 to 3 root-level text files.");

        long expandedBytes = 0;
        var entryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ZipArchiveEntry? manifestEntry = null;
        var optionalText = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            if (entry.FullName.Contains('/') || entry.FullName.Contains('\\') ||
                !string.Equals(entry.Name, entry.FullName, StringComparison.Ordinal))
                throw new InvalidDataException("Module ZIP entries must be root-level files; directory paths are not accepted.");

            var unixType = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixType == 0xA000)
                throw new InvalidDataException("Symbolic links are not allowed in module packages.");

            var name = entry.FullName;
            if (!entryNames.Add(name))
                throw new InvalidDataException($"Module ZIP contains a duplicate entry '{name}'.");
            if (name.Equals("module.json", StringComparison.OrdinalIgnoreCase))
            {
                manifestEntry = entry;
            }
            else if (name.Equals("README.md", StringComparison.OrdinalIgnoreCase) ||
                     name.Equals("LICENSE", StringComparison.OrdinalIgnoreCase) ||
                     name.Equals("LICENSE.txt", StringComparison.OrdinalIgnoreCase))
            {
                // Read below after all archive metadata has been checked.
            }
            else
            {
                throw new InvalidDataException(
                    $"Unsupported module package entry '{name}'. Only module.json, README.md, and LICENSE text files are accepted.");
            }

            var maxEntryBytes = name.Equals("module.json", StringComparison.OrdinalIgnoreCase) ? 64 * 1024 : 128 * 1024;
            if (entry.Length > maxEntryBytes)
                throw new InvalidDataException($"Module entry '{name}' exceeds its size limit.");
            expandedBytes += entry.Length;
            if (expandedBytes > MaximumExpandedBytes)
                throw new InvalidDataException("Expanded module package exceeds the 512 KiB safety limit.");
        }

        if (manifestEntry is null)
            throw new InvalidDataException("Module package is missing its root-level module.json manifest.");

        var manifestText = ReadTextEntry(manifestEntry, 64 * 1024);
        var manifest = JsonSerializer.Deserialize<ModuleManifest>(manifestText, JsonOptions)
            ?? throw new InvalidDataException("module.json is empty or invalid JSON.");

        if (!ValidateManifest(manifest, out var validationError))
            throw new InvalidDataException(validationError);

        if (GetAvailableModules().Any(m => string.Equals(m.Id, manifest.Id, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(
                $"Module ID '{manifest.Id}' is already available. Use a different ID rather than silently replacing an installed module.");

        foreach (var entry in archive.Entries.Where(e =>
                     e.FullName.Equals("README.md", StringComparison.OrdinalIgnoreCase) ||
                     e.FullName.Equals("LICENSE", StringComparison.OrdinalIgnoreCase) ||
                     e.FullName.Equals("LICENSE.txt", StringComparison.OrdinalIgnoreCase)))
        {
            optionalText[entry.Name] = ReadTextEntry(entry, 128 * 1024);
        }

        var installDirectory = Path.Combine(paths.ModulesDirectory, manifest.Id, manifest.Version);
        Directory.CreateDirectory(installDirectory);
        File.WriteAllText(Path.Combine(installDirectory, "module.json"), manifestText, new UTF8Encoding(false));
        foreach (var item in optionalText)
            File.WriteAllText(Path.Combine(installDirectory, item.Key), item.Value, new UTF8Encoding(false));

        var packageHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archivePath))).ToLowerInvariant();
        File.WriteAllText(Path.Combine(installDirectory, "package.sha256"), packageHash + Environment.NewLine);
        return new ModuleImportResult(manifest, packageHash, installDirectory);
    }

    private static string ReadTextEntry(ZipArchiveEntry entry, int maximumBytes)
    {
        using var input = entry.Open();
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (output.Length + read > maximumBytes)
                throw new InvalidDataException($"Module entry '{entry.Name}' exceeds its size limit.");
            output.Write(buffer, 0, read);
        }

        return new UTF8Encoding(false, true).GetString(output.ToArray());
    }

    private static bool ValidateManifest(ModuleManifest manifest, out string error)
    {
        if (manifest.Schema != "mcbench-module/v1")
            error = "Module schema must be mcbench-module/v1.";
        else if (string.IsNullOrWhiteSpace(manifest.Id) || !IdPattern.IsMatch(manifest.Id))
            error = "Module ID must use 1-48 letters, numbers, dots, underscores, or hyphens and start with a letter or number.";
        else if (string.IsNullOrWhiteSpace(manifest.Version) || !VersionPattern.IsMatch(manifest.Version))
            error = "Module version contains unsupported characters.";
        else if (string.IsNullOrWhiteSpace(manifest.Name) || manifest.Name.Length > 120)
            error = "Module name is required and must be at most 120 characters.";
        else if ((manifest.Description?.Length ?? 0) > 1000)
            error = "Module description must be at most 1000 characters.";
        else if (manifest.MinecraftVersion != "26.3" ||
                 !string.Equals(manifest.Loader, "fabric", StringComparison.OrdinalIgnoreCase))
            error = "This application build accepts Minecraft 26.3 / Fabric modules only.";
        else if (!SupportedAdapters.Contains(manifest.Adapter))
            error = $"Adapter '{manifest.Adapter}' is not built into this MCBench version. Module packages cannot add executable adapters.";
        else if (manifest.Source is { Length: > 500 } || manifest.License is { Length: > 120 })
            error = "Module source or license metadata is too long.";
        else
        {
            error = "";
            return true;
        }

        return false;
    }

    private static ModuleManifest BuiltInModule() => new()
    {
        Schema = "mcbench-module/v1",
        Id = "mcbench-process-observer",
        Version = "1.0.0",
        Name = "Minecraft process observer",
        Description = "Measures Minecraft Java process startup and resource usage; it does not measure FPS or tick performance.",
        MinecraftVersion = "26.3",
        Loader = "fabric",
        Adapter = "minecraft-process-observer",
        License = "MCBench"
    };
}
