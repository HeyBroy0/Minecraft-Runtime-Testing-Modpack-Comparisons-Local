namespace MCBench.Services;

public sealed class PortablePaths
{
    public string ApplicationDirectory { get; } = AppContext.BaseDirectory;
    public string DataDirectory { get; }
    public string PrismToolsDirectory { get; }
    public string PrismDataDirectory { get; private set; }
    public string JavaDirectory => Path.Combine(PrismDataDirectory, "java");
    public string PlansDirectory { get; }
    public string ModulesDirectory { get; }
    public string ResultsDirectory { get; }
    public string CacheDirectory { get; }
    public string LogsDirectory { get; }
    public string DatabaseDirectory { get; }
    public string DatabasePath { get; }
    public string SettingsPath { get; }

    public PortablePaths()
    {
        DataDirectory = Path.Combine(ApplicationDirectory, "Data");
        PrismToolsDirectory = Path.Combine(DataDirectory, "Tools", "Prism");
        PlansDirectory = Path.Combine(DataDirectory, "Plans");
        ModulesDirectory = Path.Combine(DataDirectory, "Modules");
        ResultsDirectory = Path.Combine(DataDirectory, "Results");
        CacheDirectory = Path.Combine(DataDirectory, "Cache");
        LogsDirectory = Path.Combine(DataDirectory, "Logs");
        DatabaseDirectory = Path.Combine(DataDirectory, "Database");
        DatabasePath = Path.Combine(DatabaseDirectory, "mcbench.sqlite");
        SettingsPath = Path.Combine(DataDirectory, "settings.json");

        // Prefer an existing standard Windows Prism profile. The old fixed Data/PrismData
        // override created a second, empty Prism root that appeared to reset the user's launcher.
        var legacyPortableProfile = Path.Combine(DataDirectory, "PrismData");
        var appDataRoot = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var standardWindowsProfile = string.IsNullOrWhiteSpace(appDataRoot)
            ? legacyPortableProfile
            : Path.GetFullPath(Path.Combine(appDataRoot, "PrismLauncher"));

        // Preserve a valid profile created by earlier MCBench versions rather than silently
        // switching roots and making the user's previously imported instances appear missing.
        PrismDataDirectory = LooksLikePrismProfile(legacyPortableProfile)
            ? Path.GetFullPath(legacyPortableProfile)
            : standardWindowsProfile;
    }

    public void SetPrismDataDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            throw new ArgumentException("A Prism data directory is required.", nameof(directory));

        PrismDataDirectory = Path.GetFullPath(directory);
    }

    public static bool LooksLikePrismProfile(string directory)
    {
        try
        {
            if (!Directory.Exists(directory))
                return false;

            if (File.Exists(Path.Combine(directory, "prismlauncher.cfg")) ||
                File.Exists(Path.Combine(directory, "accounts.json")))
                return true;

            var instances = Path.Combine(directory, "instances");
            return Directory.Exists(instances) &&
                   Directory.EnumerateDirectories(instances).Any(instance =>
                       File.Exists(Path.Combine(instance, "instance.cfg")) &&
                       File.Exists(Path.Combine(instance, "mmc-pack.json")));
        }
        catch
        {
            return false;
        }
    }

    public void Initialize()
    {
        foreach (var directory in new[]
        {
            DataDirectory, PrismToolsDirectory, PrismDataDirectory, JavaDirectory,
            PlansDirectory, ModulesDirectory, ResultsDirectory, CacheDirectory,
            LogsDirectory, DatabaseDirectory
        })
        {
            Directory.CreateDirectory(directory);
        }
    }
}
