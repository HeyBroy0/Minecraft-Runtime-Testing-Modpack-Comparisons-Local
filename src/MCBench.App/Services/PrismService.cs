using System.Diagnostics;
using System.Text.RegularExpressions;

namespace MCBench.Services;

public sealed class PrismService(PortablePaths paths)
{
    public Process? Launch(string executablePath, string? instanceId = null)
    {
        if (!File.Exists(executablePath))
            throw new FileNotFoundException("Prism Launcher executable was not found.", executablePath);

        var normalizedInstance = instanceId?.Trim();
        if (!string.IsNullOrWhiteSpace(normalizedInstance) &&
            !Regex.IsMatch(normalizedInstance, @"^[A-Za-z0-9._-]{1,100}$"))
        {
            throw new ArgumentException("Instance IDs may contain only letters, numbers, dots, underscores, and hyphens.");
        }

        Directory.CreateDirectory(paths.PrismDataDirectory);
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = Path.GetDirectoryName(executablePath)!,
            UseShellExecute = false
        };

        startInfo.ArgumentList.Add("-d");
        startInfo.ArgumentList.Add(paths.PrismDataDirectory);

        if (!string.IsNullOrWhiteSpace(normalizedInstance))
        {
            startInfo.ArgumentList.Add("-l");
            startInfo.ArgumentList.Add(normalizedInstance);
        }

        return Process.Start(startInfo);
    }
}
