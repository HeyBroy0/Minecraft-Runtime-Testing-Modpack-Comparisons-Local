using MCBench.Models;
using MCBench.Services;
using Microsoft.Win32;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;

namespace MCBench;

public partial class MainWindow : Window
{
    private readonly PortablePaths _paths = new();
    private readonly SettingsStore _settings;
    private readonly ResultsStore _resultsStore;
    private readonly ModuleRegistry _modules;
    private readonly PlanService _planService;
    private readonly PrismService _prismService;
    private readonly BenchmarkRunner _benchmarkRunner;

    private string? _selectedPlanPath;
    private BenchmarkPlan? _selectedPlan;
    private CancellationTokenSource? _runCancellation;
    private bool _closeAfterRun;

    public MainWindow()
    {
        InitializeComponent();
        _paths.Initialize();
        _settings = new SettingsStore(_paths.SettingsPath);
        _resultsStore = new ResultsStore(_paths.DatabasePath);
        _modules = new ModuleRegistry(_paths);
        _planService = new PlanService(_modules);
        _prismService = new PrismService(_paths);
        _benchmarkRunner = new BenchmarkRunner(_paths, _prismService, _resultsStore, _modules);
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
            RefreshModuleStatus();
            AddActivity("Portable workspace initialised.");
            AddActivity("Local SQLite database ready.");
            AddActivity("Safe Minecraft process observation is available; FPS and server workloads are not yet implemented.");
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
        UpdateRunAvailability();
    }

    private void RefreshModuleStatus()
    {
        var modules = _modules.GetAvailableModules();
        ModuleStatusText.Text = $"Available data-only modules: {modules.Count} ({string.Join(", ", modules.Select(m => m.Id))})";
    }

    private void UpdateRunAvailability()
    {
        var prismConfigured = !string.IsNullOrWhiteSpace(PrismPathTextBox.Text) &&
                              File.Exists(PrismPathTextBox.Text);
        var supportedPlan = _selectedPlan is not null &&
                            _selectedPlan.Environment.ProcessObservation &&
                            !_selectedPlan.Environment.Client &&
                            !_selectedPlan.Environment.Server &&
                            !_selectedPlan.Environment.Network;
        RunBenchmarkButton.IsEnabled = _runCancellation is null && prismConfigured &&
                                       supportedPlan && !string.IsNullOrWhiteSpace(_selectedPlanPath);
    }

    private void SetSelectedPlan(string path, PlanValidationResult result)
    {
        if (!result.IsValid || result.Plan is null)
        {
            _selectedPlanPath = null;
            _selectedPlan = null;
            PlanSelectionText.Text = "No valid plan selected.";
            UpdateRunAvailability();
            return;
        }

        _selectedPlanPath = path;
        _selectedPlan = result.Plan;
        var processOnly = result.Plan.Environment.ProcessObservation &&
                          !result.Plan.Environment.Client &&
                          !result.Plan.Environment.Server &&
                          !result.Plan.Environment.Network;
        PlanSelectionText.Text = processOnly
            ? $"Selected: {Path.GetFileName(path)} — process observation ready."
            : $"Selected: {Path.GetFileName(path)} — valid YAML, but this build only runs processObservation plans. FPS/server/network targets are not run.";
        UpdateRunAvailability();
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
            var result = _planService.LoadAndValidate(path);
            SetSelectedPlan(path, result);
            AddActivity($"Starter plan created and selected: {Path.GetFileName(path)}");
            MessageBox.Show(this,
                $"Created starter plan:\n{path}\n\nLaunch Prism through MCBench first so it uses the portable Data/PrismData profile, then create two separate Fabric 26.3 instances named 'baseline' and 'candidate' inside that profile (or edit the prismInstanceId fields). This first runner measures Java process startup and early-start resource use, not FPS.",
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
        SetSelectedPlan(dialog.FileName, result);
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

    private void ImportModule_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import a data-only MCBench module package",
            InitialDirectory = _paths.ModulesDirectory,
            Filter = "MCBench module packages (*.zip)|*.zip",
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            var imported = _modules.ImportPackage(dialog.FileName);
            RefreshModuleStatus();
            AddActivity($"Imported module '{imported.Manifest.Id}' v{imported.Manifest.Version}; SHA-256 {imported.PackageSha256}.");
            if (_selectedPlanPath is not null)
            {
                var validation = _planService.LoadAndValidate(_selectedPlanPath);
                SetSelectedPlan(_selectedPlanPath, validation);
            }

            MessageBox.Show(this,
                $"Imported {imported.Manifest.Name} ({imported.Manifest.Id} v{imported.Manifest.Version}).\n\nPackage SHA-256:\n{imported.PackageSha256}\n\nOnly text metadata was installed. The ZIP could not install or execute code.",
                "Module imported", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AddActivity($"Module import rejected: {ex.Message}");
            MessageBox.Show(this, ex.Message, "Module package rejected", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void RunBenchmark_Click(object sender, RoutedEventArgs e)
    {
        if (_runCancellation is not null || _selectedPlanPath is null)
            return;

        var validation = _planService.LoadAndValidate(_selectedPlanPath);
        SetSelectedPlan(_selectedPlanPath, validation);
        if (!validation.IsValid || validation.Plan is null)
        {
            MessageBox.Show(this, "The selected plan is no longer valid. Validate it again after fixing the reported errors.",
                "Cannot run benchmark", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!validation.Plan.Environment.ProcessObservation ||
            validation.Plan.Environment.Client || validation.Plan.Environment.Server || validation.Plan.Environment.Network)
        {
            MessageBox.Show(this,
                "This build only runs processObservation plans. Client FPS, server, and network targets are not implemented and will not be silently skipped.",
                "Unsupported benchmark target", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var prismExecutable = PrismPathTextBox.Text.Trim();
        if (!File.Exists(prismExecutable))
        {
            MessageBox.Show(this, "Locate PrismLauncher.exe before running a benchmark.",
                "Prism Launcher required", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _runCancellation = new CancellationTokenSource();
        RunBenchmarkButton.IsEnabled = false;
        CancelBenchmarkButton.IsEnabled = true;
        AddActivity("Benchmark started. Variants will run sequentially; no forced process termination is used.");

        try
        {
            var progress = new Progress<string>(AddActivity);
            var report = await _benchmarkRunner.RunAsync(
                _selectedPlanPath,
                validation.Plan,
                prismExecutable,
                progress,
                _runCancellation.Token);

            AddActivity($"Benchmark {report.Status}; {report.Observations.Count} observations saved.");
            var message = $"Status: {report.Status}\nObservations: {report.Observations.Count}\nResults: {report.ResultsDirectory}";
            if (report.Warnings.Count > 0)
                message += "\n\nWarnings:\n" + string.Join("\n", report.Warnings);
            MessageBox.Show(this, message, "Benchmark finished",
                MessageBoxButton.OK,
                report.Status == "completed" ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            AddActivity($"Benchmark failed before result creation: {ex.Message}");
            MessageBox.Show(this, ex.Message, "Benchmark failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _runCancellation.Dispose();
            _runCancellation = null;
            CancelBenchmarkButton.IsEnabled = false;
            UpdateRunAvailability();
            if (_closeAfterRun)
            {
                _closeAfterRun = false;
                Close();
            }
        }
    }

    private void CancelBenchmark_Click(object sender, RoutedEventArgs e)
    {
        if (_runCancellation is null)
            return;

        CancelBenchmarkButton.IsEnabled = false;
        AddActivity("Cancellation requested. MCBench will ask the current Minecraft window to close normally; it will not force-kill it.");
        _runCancellation.Cancel();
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

            using var launcherProcess = _prismService.Launch(executable, instanceId);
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

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_runCancellation is null)
            return;

        e.Cancel = true;
        _closeAfterRun = true;
        _runCancellation.Cancel();
        AddActivity("Application close requested. Waiting for benchmark cancellation and graceful game cleanup.");
    }
}
