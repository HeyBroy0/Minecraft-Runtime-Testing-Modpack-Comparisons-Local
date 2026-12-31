using System.Text.Json;

namespace MCBench.Services;

public sealed class AppSettings
{
    public string? PrismExecutable { get; set; }
    public string? PrismDataDirectory { get; set; }
    public string? GitHubRepository { get; set; }
    public bool UploadEnabled { get; set; }
}

public sealed class SettingsStore(string path)
{
    private readonly JsonSerializerOptions _options = new() { WriteIndented = true };

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(path))
                return new AppSettings();

            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), _options) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = path + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(settings, _options));
        File.Move(temporaryPath, path, true);
    }
}
