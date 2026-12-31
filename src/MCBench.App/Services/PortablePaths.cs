namespace MCBench.Services;

public sealed class PortablePaths
{
    public string ApplicationDirectory { get; }
    public string DataDirectory { get; }
    public string PrismToolsDirectory { get; }
    public string PrismDataDirectory { get; private set; }
    public string JavaDirectory => Path.Combine(PrismDataDirectory, "java");
    public string PlansDirectory { get; }
    public string ModulesDirectory { get; }
    public string ProceduresDirectory { get; }
    public string AdaptersDirectory { get; }
    public string ExperimentsDirectory { get; }
    public string ResultsDirectory { get; }
    public string CacheDirectory { get; }
    public string LogsDirectory { get; }
    public string DatabaseDirectory { get; }
    public string DatabasePath { get; }
    public string SettingsPath { get; }

    public PortablePaths(string? applicationDirectory = null)
    {
        ApplicationDirectory = Path.GetFullPath(applicationDirectory ?? AppContext.BaseDirectory);
        DataDirectory = Path.Combine(ApplicationDirectory, "Data");
        PrismToolsDirectory = Path.Combine(DataDirectory, "Tools", "Prism");
        PlansDirectory = Path.Combine(DataDirectory, "Plans");
        ModulesDirectory = Path.Combine(DataDirectory, "Modules"); // Legacy metadata-only profiles.
        ProceduresDirectory = Path.Combine(DataDirectory, "Procedures");
        AdaptersDirectory = Path.Combine(DataDirectory, "Adapters");
        ExperimentsDirectory = Path.Combine(DataDirectory, "Experiments");
        ResultsDirectory = Path.Combine(DataDirectory, "Results");
        CacheDirectory = Path.Combine(DataDirectory, "Cache");
        LogsDirectory = Path.Combine(DataDirectory, "Logs");
        DatabaseDirectory = Path.Combine(DataDirectory, "Database");
        DatabasePath = Path.Combine(DatabaseDirectory, "mcbench.sqlite");
        SettingsPath = Path.Combine(DataDirectory, "settings.json");

        var appDataRoot = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        PrismDataDirectory = string.IsNullOrWhiteSpace(appDataRoot)
            ? Path.Combine(DataDirectory, "PrismData")
            : Path.GetFullPath(Path.Combine(appDataRoot, "PrismLauncher"));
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
        catch { return false; }
    }

    public void Initialize()
    {
        foreach (var directory in new[]
        {
            DataDirectory, PrismToolsDirectory, PrismDataDirectory, JavaDirectory,
            PlansDirectory, ModulesDirectory, ProceduresDirectory, AdaptersDirectory,
            ExperimentsDirectory, ResultsDirectory, CacheDirectory, LogsDirectory, DatabaseDirectory
        })
            Directory.CreateDirectory(directory);
    }
}
