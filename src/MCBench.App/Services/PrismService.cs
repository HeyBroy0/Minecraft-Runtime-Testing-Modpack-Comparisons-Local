using System.Diagnostics;
using System.Text.RegularExpressions;

namespace MCBench.Services;

public sealed record PrismInstanceInfo(string Id, string DirectoryPath, string Name);

public sealed class PrismService(PortablePaths paths)
{
    private static readonly Regex InstanceIdPattern =
        new(@"^[A-Za-z0-9._-]{1,100}$", RegexOptions.Compiled);

    public string PrismDataDirectory => paths.PrismDataDirectory;
    public string JavaDirectory => paths.JavaDirectory;
    public string InstancesDirectory => Path.Combine(paths.PrismDataDirectory, "instances");

    public IReadOnlyList<PrismInstanceInfo> ListInstalledInstances()
    {
        if (!Directory.Exists(InstancesDirectory))
            return [];

        var result = new List<PrismInstanceInfo>();
        foreach (var directory in Directory.EnumerateDirectories(InstancesDirectory))
        {
            try
            {
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                    continue;

                var cfg = Path.Combine(directory, "instance.cfg");
                var pack = Path.Combine(directory, "mmc-pack.json");
                if (!IsRegularFile(cfg) || !IsRegularFile(pack))
                    continue;

                var name = Path.GetFileName(directory);
                foreach (var line in File.ReadLines(cfg).Take(200))
                {
                    if (line.StartsWith("name=", StringComparison.OrdinalIgnoreCase))
                    {
                        name = line[5..].Trim();
                        break;
                    }
                }

                result.Add(new PrismInstanceInfo(Path.GetFileName(directory), directory, name));
            }
            catch
            {
                // Ignore partial, inaccessible, or malformed instance directories.
            }
        }

        return result.OrderBy(x => x.Id, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public bool TryGetInstanceDirectory(string instanceId, out string? directoryPath)
    {
        directoryPath = null;
        if (!InstanceIdPattern.IsMatch(instanceId ?? ""))
            return false;

        var candidate = Path.GetFullPath(Path.Combine(InstancesDirectory, instanceId));
        var root = Path.GetFullPath(InstancesDirectory) + Path.DirectorySeparatorChar;
        if (!candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            return false;
        try
        {
            if ((File.GetAttributes(candidate) & FileAttributes.ReparsePoint) != 0 ||
                !IsRegularFile(Path.Combine(candidate, "instance.cfg")) ||
                !IsRegularFile(Path.Combine(candidate, "mmc-pack.json")))
                return false;
        }
        catch
        {
            return false;
        }

        directoryPath = candidate;
        return true;
    }

    private static bool IsRegularFile(string path)
    {
        if (!File.Exists(path))
            return false;
        var attributes = File.GetAttributes(path);
        return (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;
    }

    public Process Launch(string executablePath, string? instanceId = null)
    {
        var executable = ValidateExecutable(executablePath);
        if (string.IsNullOrWhiteSpace(instanceId))
            return StartPrism(executable, null, null);

        ValidateInstanceId(instanceId);
        if (!TryGetInstanceDirectory(instanceId, out var instanceDirectory))
        {
            throw new DirectoryNotFoundException(
                $"Prism instance '{instanceId}' was not found in the selected Prism data profile. " +
                $"Expected an instance folder at '{Path.Combine(InstancesDirectory, instanceId)}'. " +
                "Open Prism using MCBench's Launch Prism button, then create/import the instance in that profile, or use Provision instances from the selected repository plan.");
        }

        return StartPrism(executable, "-l", instanceId);
    }

    public Process ImportModpack(string executablePath, string mrpackPath)
    {
        var executable = ValidateExecutable(executablePath);
        if (!File.Exists(mrpackPath))
            throw new FileNotFoundException("Generated Modrinth modpack archive was not found.", mrpackPath);

        Directory.CreateDirectory(InstancesDirectory);
        return StartPrism(executable, "-I", Path.GetFullPath(mrpackPath));
    }

    private Process StartPrism(string executable, string? operation, string? value)
    {
        Directory.CreateDirectory(paths.PrismDataDirectory);
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            UseShellExecute = false
        };

        startInfo.ArgumentList.Add("-d");
        startInfo.ArgumentList.Add(paths.PrismDataDirectory);
        if (!string.IsNullOrWhiteSpace(operation) && value is not null)
        {
            startInfo.ArgumentList.Add(operation);
            startInfo.ArgumentList.Add(value);
        }
        startInfo.ArgumentList.Add("--alive");

        return Process.Start(startInfo)
            ?? throw new InvalidOperationException("Windows did not start Prism Launcher.");
    }

    private static string ValidateExecutable(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
            throw new FileNotFoundException("Prism Launcher executable was not found.", executablePath);
        return Path.GetFullPath(executablePath);
    }

    private static void ValidateInstanceId(string instanceId)
    {
        if (!InstanceIdPattern.IsMatch(instanceId ?? ""))
            throw new ArgumentException("Instance IDs may contain only letters, numbers, dots, underscores, and hyphens.");
    }
}
