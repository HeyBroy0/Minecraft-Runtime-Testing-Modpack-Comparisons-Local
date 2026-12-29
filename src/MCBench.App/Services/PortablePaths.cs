namespace MCBench.Services;

public sealed class PortablePaths
{
    public string ApplicationDirectory { get; } = AppContext.BaseDirectory;
    public string DataDirectory { get; }
    public string PrismToolsDirectory { get; }
    public string PrismDataDirectory { get; }
    public string JavaDirectory { get; }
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
        PrismDataDirectory = Path.Combine(DataDirectory, "PrismData");
        JavaDirectory = Path.Combine(DataDirectory, "Java");
        PlansDirectory = Path.Combine(DataDirectory, "Plans");
        ModulesDirectory = Path.Combine(DataDirectory, "Modules");
        ResultsDirectory = Path.Combine(DataDirectory, "Results");
        CacheDirectory = Path.Combine(DataDirectory, "Cache");
        LogsDirectory = Path.Combine(DataDirectory, "Logs");
        DatabaseDirectory = Path.Combine(DataDirectory, "Database");
        DatabasePath = Path.Combine(DatabaseDirectory, "mcbench.sqlite");
        SettingsPath = Path.Combine(DataDirectory, "settings.json");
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
