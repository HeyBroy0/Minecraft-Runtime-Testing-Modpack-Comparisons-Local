using MCBench.Services;
using Microsoft.Win32;
using System.Diagnostics;
using System.Windows;

namespace MCBench;

public partial class MainWindow : Window
{
    private readonly PortablePaths _paths = new();
    private readonly SettingsStore _settings;
    private readonly ResultsStore _resultsStore;
    private readonly PlanService _planService = new();
    private readonly PrismService _prismService;

    public MainWindow()
    {
        InitializeComponent();
        _paths.Initialize();
        _settings = new SettingsStore(_paths.SettingsPath);
        _resultsStore = new ResultsStore(_paths.DatabasePath);
        _prismService = new PrismService(_paths);
        Loaded += MainWindow_Loaded;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await _resultsStore.InitializeAsync();
            WorkspacePathText.Text = _paths.DataDirectory;
            PrismPathTextBox.Text = _settings.Load().PrismExecutable ?? "";
            RefreshMachineStatus();
            RefreshPrismStatus();
            AddActivity("Portable workspace initialised.");
            AddActivity("Local SQLite database ready.");
            AddActivity("Benchmark execution is not enabled in this milestone.");
        }
        catch (Exception ex)
        {
            AddActivity($"Startup error: {ex.Message}");
            MessageBox.Show(this, ex.Message, "MCBench startup error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RefreshMachineStatus()
    {
        var environment = EnvironmentProbe.Read();
        OperatingSystemText.Text = environment.OperatingSystem;
        ProcessorText.Text = environment.Processor;
        ArchitectureText.Text = environment.Architecture;
        MemoryText.Text = environment.PhysicalMemoryGiB > 0
            ? $"{environment.PhysicalMemoryGiB:0.0} GiB"
            : "Unavailable";
    }

    private void RefreshPrismStatus()
    {
        var path = PrismPathTextBox.Text;
        var configured = !string.IsNullOrWhiteSpace(path) && File.Exists(path);
        PrismStatusText.Text = configured ? "Launcher found" : "Not configured";
        PrismStatusText.Foreground = configured
            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(24, 121, 78))
            : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(154, 101, 0));
    }

    private void AddActivity(string message)
    {
        ActivityList.Items.Insert(0, $"[{DateTime.Now:HH:mm:ss}] {message}");
        while (ActivityList.Items.Count > 100)
            ActivityList.Items.RemoveAt(ActivityList.Items.Count - 1);
    }

    private void OpenWorkspace_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _paths.DataDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Could not open workspace", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void CreateStarterPlan_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = _planService.CreateStarterPlan(_paths.PlansDirectory);
            AddActivity($"Starter plan created: {Path.GetFileName(path)}");
            MessageBox.Show(this,
                $"Created starter plan:\n{path}\n\nThe server and network workload IDs are placeholders for later milestones.",
                "Starter plan created", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Could not create plan", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ValidatePlan_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select an MCBench YAML plan",
            InitialDirectory = _paths.PlansDirectory,
            Filter = "YAML plans (*.yaml;*.yml)|*.yaml;*.yml|All files (*.*)|*.*"
        };

        if (dialog.ShowDialog(this) != true)
            return;

        var result = _planService.LoadAndValidate(dialog.FileName);
        AddActivity(result.IsValid
            ? $"Plan valid: {Path.GetFileName(dialog.FileName)}"
            : $"Plan invalid: {Path.GetFileName(dialog.FileName)}");

        var lines = new List<string>
        {
            result.IsValid ? "Plan validation succeeded." : "Plan validation failed."
        };
        lines.AddRange(result.Errors.Select(x => $"ERROR: {x}"));
        lines.AddRange(result.Warnings.Select(x => $"NOTE: {x}"));

        MessageBox.Show(this, string.Join(Environment.NewLine, lines),
            "Plan validation", MessageBoxButton.OK,
            result.IsValid ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private void LocatePrism_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Locate PrismLauncher.exe",
            Filter = "Prism Launcher (PrismLauncher.exe)|PrismLauncher.exe|Executables (*.exe)|*.exe",
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) != true)
            return;

        PrismPathTextBox.Text = dialog.FileName;
        var settings = _settings.Load();
        settings.PrismExecutable = dialog.FileName;
        _settings.Save(settings);
        RefreshPrismStatus();
        AddActivity("Prism Launcher path saved.");
    }

    private void LaunchPrism_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var executable = PrismPathTextBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(executable))
            {
                MessageBox.Show(this, "Locate PrismLauncher.exe first.", "Prism Launcher",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var instanceId = string.IsNullOrWhiteSpace(InstanceIdTextBox.Text)
                ? null
                : InstanceIdTextBox.Text.Trim();

            _prismService.Launch(executable, instanceId);
            AddActivity(string.IsNullOrWhiteSpace(instanceId)
                ? "Prism Launcher started."
                : $"Prism requested to launch instance '{instanceId}'.");
        }
        catch (Exception ex)
        {
            AddActivity($"Prism launch failed: {ex.Message}");
            MessageBox.Show(this, ex.Message, "Could not launch Prism", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
