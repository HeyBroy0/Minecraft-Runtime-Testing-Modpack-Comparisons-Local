using MCBench.Models;
using MCBench.Services;
using Microsoft.Win32;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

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
    private readonly GitHubPlanService _githubPlanService;
    private readonly PrismInstanceProvisioner _instanceProvisioner;
    private readonly ProcedureRegistry _procedures;
    private readonly AdapterPackageRegistry _adapterPackages;
    private readonly ExperimentBundleService _experimentBundles;
    private readonly ImportPlanService _importPlanService;
    private readonly ImportPlanCompiler _importPlanCompiler;
    private readonly BenchmarkAdapterRegistry _adapterRegistry;
    private readonly ProcedureExecutionCoordinator _procedureExecutionCoordinator;

    private string? _selectedPlanPath;
    private BenchmarkPlan? _selectedPlan;
    private string? _selectedImportPlanPath;
    private ImportPlan? _selectedImportPlan;
    private CancellationTokenSource? _runCancellation;
    private bool _closeAfterRun;
    private bool _prismProfileIsExplicit;
    private readonly DispatcherTimer _benchmarkUiTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private Stopwatch? _benchmarkStopwatch;
    private int _benchmarkTotalSteps;
    private int _benchmarkCompletedSteps;

    public MainWindow()
    {
        InitializeComponent();
        _settings = new SettingsStore(_paths.SettingsPath);
        var startupSettings = _settings.Load();
        if (!string.IsNullOrWhiteSpace(startupSettings.PrismDataDirectory))
        {
            _paths.SetPrismDataDirectory(startupSettings.PrismDataDirectory);
            _prismProfileIsExplicit = true;
        }
        else
        {
            // The standard Windows profile is the default. A portable executable may replace
            // it with its adjacent root when Locate Prism detects portable.txt.
            _prismProfileIsExplicit = false;
        }
        _paths.Initialize();
        _resultsStore = new ResultsStore(_paths.DatabasePath);
        _modules = new ModuleRegistry(_paths);
        _planService = new PlanService(_modules);
        _prismService = new PrismService(_paths);
        _benchmarkRunner = new BenchmarkRunner(_paths, _prismService, _resultsStore, _modules);
        _githubPlanService = new GitHubPlanService(_paths);
        _procedures = new ProcedureRegistry(_paths);
        _adapterPackages = new AdapterPackageRegistry(_paths);
        _instanceProvisioner = new PrismInstanceProvisioner(
            _prismService,
            new ModrinthPackBuilder(_paths),
            _adapterPackages);
        _importPlanService = new ImportPlanService(_procedures);
        _experimentBundles = new ExperimentBundleService(_paths, _adapterPackages, _procedures, _importPlanService);
        _importPlanCompiler = new ImportPlanCompiler(_procedures);
        _adapterRegistry = new BenchmarkAdapterRegistry();
        ActivatePrismFabricControlBridgeIfInstalled();
        ActivateFabricGameTickWaitAdapterIfInstalled();
        _procedureExecutionCoordinator = new ProcedureExecutionCoordinator(
            _importPlanService, _importPlanCompiler, _procedures, _adapterRegistry, _paths, _resultsStore);
        _benchmarkUiTimer.Tick += (_, _) => UpdateBenchmarkUi();
        Loaded += MainWindow_Loaded;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await _resultsStore.InitializeAsync();
            var interruptedRuns = await _resultsStore.MarkInterruptedImportPlanRunsAsync();
            if (interruptedRuns > 0)
                AddActivity($"Recovered {interruptedRuns} Import Plan run(s) left in progress by an earlier application exit; they are marked interrupted and their raw files were preserved.");
            await RefreshImportPlanHistoryAsync();
            WorkspacePathText.Text = _paths.DataDirectory;
            PrismPathTextBox.Text = _settings.Load().PrismExecutable ?? "";
            PrismDataPathText.Text = _paths.PrismDataDirectory;
            RefreshMachineStatus();
            RefreshPrismStatus();
            RefreshModuleStatus();
            RefreshProcedureStatus();
            RefreshAdapterPackages();
            ActivatePrismFabricControlBridgeIfInstalled();
            ActivateFabricGameTickWaitAdapterIfInstalled();
            RefreshProcedureStatus();
            RefreshExperimentBundles();
            AddActivity("Portable workspace initialised.");
            AddActivity("Local SQLite database ready.");

            var legacyPrismProfile = Path.GetFullPath(Path.Combine(_paths.DataDirectory, "PrismData"));
            if (!string.Equals(
                    Path.GetFullPath(_paths.PrismDataDirectory),
                    legacyPrismProfile,
                    StringComparison.OrdinalIgnoreCase) &&
                PortablePaths.LooksLikePrismProfile(legacyPrismProfile))
            {
                AddActivity(
                    $"Found the earlier MCBench Prism profile at '{legacyPrismProfile}'. " +
                    "It was not selected automatically. Use Choose data folder if you need its instances; no files were moved or deleted.");
            }
            AddActivity("Import Plans and declarative Procedure packages are available for validation and schedule compilation.");
            AddActivity("In-game rendering, server, fixture-control, and network adapters remain separate implementation work; imported definitions do not execute by themselves.");
            AddActivity("The legacy process observer remains available for startup/CPU/memory observations only.");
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
            ? $"{environment.PhysicalMemoryGiB:0.0} GiB total / {environment.AvailableMemoryGiB:0.0} GiB available"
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
        if (_selectedImportPlan is not null)
            RefreshSelectedImportPlanPreflight();
        UpdateRunAvailability();
    }

    private void RefreshModuleStatus()
    {
        var modules = _modules.GetAvailableModules();
        ModuleStatusText.Text = $"Available data-only modules: {modules.Count} ({string.Join(", ", modules.Select(m => m.Id))})";
    }


    private async Task RefreshImportPlanHistoryAsync()
    {
        var recent = await _resultsStore.GetRecentImportPlanRunsAsync(8);
        ImportPlanHistoryText.Text = recent.Count == 0
            ? "No Import Plan runs recorded yet."
            : "Recent runs:\n" + string.Join("\n", recent.Select(run =>
                $"{run.StartedUtc.LocalDateTime:g} — {run.PlanName}: {run.Status} ({run.RunId})"));
    }

    private void ActivatePrismFabricControlBridgeIfInstalled()
    {
        var package = _adapterPackages.GetInstalledPackages()
            .Where(item =>
                item.Manifest.HostIntegrationId == AdapterPackageRegistry.PrismFabricControlHostIntegrationId &&
                item.Manifest.Version == PrismFabricClientRuntimeAdapter.BridgeVersion &&
                item.HostIntegrationAvailable &&
                item.ArtifactVerified)
            .OrderByDescending(item => item.Manifest.Version, StringComparer.Ordinal)
            .FirstOrDefault();

        if (package is null)
            return;

        if (_adapterRegistry.TryGetRuntimeAdapter(PrismFabricClientRuntimeAdapter.RuntimeTarget, out var existing) &&
            existing is not null)
            return;

        _adapterRegistry.RegisterRuntimeAdapter(
            new PrismFabricClientRuntimeAdapter(_paths, _prismService, package));
        AddActivity($"Registered reviewed Prism/Fabric Control Bridge runtime adapter {package.Manifest.Id} v{package.Manifest.Version}.");
    }

    private void ActivateFabricGameTickWaitAdapterIfInstalled()
    {
        if (!_adapterRegistry.TryGetRuntimeAdapter(
                PrismFabricClientRuntimeAdapter.RuntimeTarget, out var runtime) || runtime is null)
            return;

        var package = _adapterPackages.GetInstalledPackages()
            .Where(item =>
                item.Manifest.HostIntegrationId == AdapterPackageRegistry.PrismFabricGameTickHostIntegrationId &&
                item.Manifest.Version == FabricGameTickWaitActionAdapter.ExtensionVersion &&
                item.HostIntegrationAvailable &&
                item.ArtifactVerified)
            .OrderByDescending(item => item.Manifest.Version, StringComparer.Ordinal)
            .FirstOrDefault();

        if (package is null ||
            _adapterRegistry.TryGetRuntimeActionAdapter(
                "wait-game-ticks", PrismFabricClientRuntimeAdapter.RuntimeTarget, out var existing) &&
            existing is not null)
            return;

        _adapterRegistry.RegisterActionAdapter(new FabricGameTickWaitActionAdapter(package));
        AddActivity($"Registered supplemental Fabric game-tick action adapter {package.Manifest.Id} v{package.Manifest.Version} alongside runtime '{runtime.Id}'.");
        RefreshSelectedImportPlanPreflight();
    }

    private void RefreshProcedureStatus()
    {
        var procedures = _procedures.GetInstalledProcedures();
        var runnable = procedures.Count(p => p.IsRunnable);
        ProcedureStatusText.Text = procedures.Count == 0
            ? "No Procedure packages installed. Import a Procedure ZIP or an Experiment Bundle."
            : $"Installed Procedure packages: {procedures.Count}; {runnable} have all declared Procedure capabilities implemented.";
        AdapterStatusText.Text = _adapterRegistry.Summary +
            " Reviewed Prism/Fabric runtime and supplemental action adapters are activated independently; imported artifacts are only installed as verified game mods, never loaded as app assemblies.";
    }

    private void RefreshAdapterPackages()
    {
        var packages = _adapterPackages.GetInstalledPackages();
        AdapterPackageStatusText.Text = packages.Count == 0
            ? "No Adapter Packages installed."
            : "Adapter Packages:\n" + string.Join("\n", packages.Select(p =>
                $"{p.Manifest.Name} v{p.Manifest.Version} — {p.Status}"));
    }

    private void RefreshExperimentBundles()
    {
        var bundles = _experimentBundles.GetInstalledBundles();
        ExperimentBundleStatusText.Text = bundles.Count == 0
            ? "No Experiment Bundles installed."
            : "Installed Experiment Bundles:\n" + string.Join("\n", bundles.Select(b =>
                $"{b.Manifest.Name} v{b.Manifest.Version} — {b.RuntimeStatus}\n  Adapter {b.AdapterId}; Procedure {b.ProcedureId}; Plan {Path.GetFileName(b.ImportPlanPath)}"));
    }

    private void SetSelectedImportPlan(string path, ImportPlanValidationResult result)
    {
        if (!result.IsValid || result.Plan is null)
        {
            _selectedImportPlanPath = null;
            _selectedImportPlan = null;
            ImportPlanSelectionText.Text = "No valid Import Plan selected.";
            ProvisionImportPlanButton.IsEnabled = false;
            PreviewImportPlanButton.IsEnabled = false;
            RunImportPlanButton.IsEnabled = false;
            return;
        }

        _selectedImportPlanPath = path;
        _selectedImportPlan = result.Plan;
        PreviewImportPlanButton.IsEnabled = true;
        var assigned = result.Plan.Candidates.Count(candidate => !string.IsNullOrWhiteSpace(candidate.PrismInstanceId));
        var canProvision = CanProvisionImportPlan(result.Plan);
        ProvisionImportPlanButton.IsEnabled = canProvision && _runCancellation is null;
        ProvisionImportPlanButton.Content = assigned == result.Plan.Candidates.Count
            ? "Verify assigned Prism candidates…"
            : "Provision / resume Prism candidates…";
        var preflight = _procedureExecutionCoordinator.Preflight(result.Plan);
        var candidatesReady = result.Plan.Candidates.All(candidate =>
            !string.IsNullOrWhiteSpace(candidate.PrismInstanceId) &&
            _prismService.TryGetInstanceDirectory(candidate.PrismInstanceId, out _));
        RunImportPlanButton.IsEnabled = preflight.IsRunnable && candidatesReady && _runCancellation is null;
        var provisionState = canProvision
            ? assigned == result.Plan.Candidates.Count
                ? $"Prism instances assigned: {assigned}/{result.Plan.Candidates.Count}; verification will reuse these instances and keep this plan."
                : $"Prism provisioning available: {assigned}/{result.Plan.Candidates.Count} candidates already assigned."
            : "Prism provisioning unavailable for this plan/runtime or current Prism configuration.";
        var runBlockers = new List<string>();
        runBlockers.AddRange(preflight.Validation.MissingCapabilities
            .Select(capability => $"Missing capability: {capability}"));
        runBlockers.AddRange(preflight.MissingAdapters
            .Select(adapter => $"Missing adapter/action registration: {adapter}"));
        foreach (var candidate in result.Plan.Candidates.Where(candidate =>
                     string.IsNullOrWhiteSpace(candidate.PrismInstanceId) ||
                     !_prismService.TryGetInstanceDirectory(candidate.PrismInstanceId, out _)))
        {
            runBlockers.Add(string.IsNullOrWhiteSpace(candidate.PrismInstanceId)
                ? $"Candidate '{candidate.Id}' has no assigned Prism instance ID."
                : $"Candidate '{candidate.Id}' instance '{candidate.PrismInstanceId}' is not present in the currently selected Prism data profile '{_paths.PrismDataDirectory}'.");
        }

        ImportPlanSelectionText.Text = (runBlockers.Count == 0 && preflight.IsRunnable
            ? $"Selected: {Path.GetFileName(path)} — {result.ScheduledExecutions:N0} scheduled executions; all required integrations and candidate instances are ready."
            : $"Selected: {Path.GetFileName(path)} — {result.ScheduledExecutions:N0} scheduled executions; Run is blocked by {runBlockers.Count} condition(s).") +
              Environment.NewLine + provisionState +
              (runBlockers.Count == 0 && preflight.IsRunnable
                  ? Environment.NewLine + "Run Import Plan is available."
                  : Environment.NewLine + string.Join(Environment.NewLine, runBlockers));
    }

    private void RefreshSelectedImportPlanPreflight()
    {
        if (_selectedImportPlanPath is null || !File.Exists(_selectedImportPlanPath))
            return;

        var validation = _importPlanService.LoadAndValidate(_selectedImportPlanPath);
        SetSelectedImportPlan(_selectedImportPlanPath, validation);
    }

    private string GetImportSourceDirectory()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var downloads = string.IsNullOrWhiteSpace(userProfile)
            ? ""
            : Path.Combine(userProfile, "Downloads");
        if (!string.IsNullOrWhiteSpace(downloads) && Directory.Exists(downloads))
            return downloads;

        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (!string.IsNullOrWhiteSpace(documents) && Directory.Exists(documents))
            return documents;

        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (!string.IsNullOrWhiteSpace(desktop) && Directory.Exists(desktop))
            return desktop;

        return _paths.ApplicationDirectory;
    }

    private bool CanProvisionImportPlan(ImportPlan plan)
    {
        return plan.Candidates.Count is >= 1 and <= 4 &&
               plan.Target.MinecraftVersion == "26.3" &&
               plan.Target.JavaMajor == 25 &&
               !string.IsNullOrWhiteSpace(plan.Target.FabricLoaderVersion) &&
               plan.Candidates.All(candidate => candidate.Runtime == "prism-fabric-client") &&
               File.Exists(PrismPathTextBox.Text.Trim());
    }

    private void SaveProvisionedImportPlanSnapshot(ImportPlan plan, string sourcePath)
    {
        if (!plan.Candidates.Any(candidate => !string.IsNullOrWhiteSpace(candidate.PrismInstanceId)))
            return;

        var snapshotPath = _importPlanService.SaveProvisionedPlan(plan, _paths.PlansDirectory);
        var validation = _importPlanService.LoadAndValidate(snapshotPath);
        if (!validation.IsValid || validation.Plan is null)
            throw new InvalidDataException(
                "Prism instance IDs were assigned, but the saved Import Plan snapshot did not validate: " +
                string.Join(" ", validation.Errors));

        SetSelectedImportPlan(snapshotPath, validation);
        AddActivity($"Saved provisioned Import Plan snapshot from '{Path.GetFileName(sourcePath)}': {Path.GetFileName(snapshotPath)}.");
    }

    private async void ProvisionImportPlan_Click(object sender, RoutedEventArgs e)
    {
        if (_runCancellation is not null || _selectedImportPlan is null || _selectedImportPlanPath is null)
            return;

        var sourcePath = _selectedImportPlanPath;
        var validation = _importPlanService.LoadAndValidate(sourcePath);
        SetSelectedImportPlan(sourcePath, validation);
        if (!validation.IsValid || validation.Plan is null ||
            !CanProvisionImportPlan(validation.Plan))
        {
            MessageBox.Show(this,
                "Select a valid Import Plan with 1-4 Prism/Fabric client candidates, a pinned Fabric Loader, Minecraft 26.3 / Java 25, and a configured PrismLauncher.exe.",
                "Cannot provision Import Plan candidates", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var plan = validation.Plan;
        var originalInstanceAssignments = plan.Candidates.ToDictionary(
            candidate => candidate.Id,
            candidate => candidate.PrismInstanceId,
            StringComparer.OrdinalIgnoreCase);
        var candidates = string.Join(Environment.NewLine, plan.Candidates.Select(candidate =>
        {
            var mods = candidate.Mods.Count == 0
                ? "clean Fabric (no third-party mods)"
                : string.Join(", ", candidate.Mods.Take(8).Select(mod => $"{mod.Project}@{mod.Version}")) +
                  (candidate.Mods.Count > 8 ? $", and {candidate.Mods.Count - 8} more" : "");
            return $"• {candidate.Name} [{candidate.Id}] — {mods}" +
                   (string.IsNullOrWhiteSpace(candidate.PrismInstanceId)
                       ? " — new instance"
                       : $" — verify/reuse Prism instance '{candidate.PrismInstanceId}'");
        }));

        var confirmation =
            $"MCBench will provision or verify {plan.Candidates.Count} Prism/Fabric client candidate(s).\n\n" +
            $"Minecraft: {plan.Target.MinecraftVersion}\nFabric Loader: {plan.Target.FabricLoaderVersion}\n" +
            $"Java major required: {plan.Target.JavaMajor}\nPrism data directory: {_paths.PrismDataDirectory}\n\n" +
            candidates + "\n\n" +
            "Prism will download Minecraft, Fabric, pinned Modrinth dependencies, and the verified MCBench Control Bridge companion JAR. Java 25 must already be available/configured in Prism. " +
            "Existing instances are never overwritten or deleted. A new MCBench-managed instance is created when a candidate has no instance ID; existing managed instances are verified before reuse. " +
            "This operation prepares the candidate and stages the Control Bridge, but does not open the world, toggle the lever, or run the Procedure. Continue?";
        if (MessageBox.Show(this, confirmation, "Provision Import Plan candidates",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _runCancellation = new CancellationTokenSource();
        ProvisionImportPlanButton.IsEnabled = false;
        PreviewImportPlanButton.IsEnabled = false;
        RunImportPlanButton.IsEnabled = false;
        ProvisionInstancesButton.IsEnabled = false;
        RunBenchmarkButton.IsEnabled = false;
        CancelBenchmarkButton.IsEnabled = true;
        AddActivity($"Provisioning {plan.Candidates.Count} Prism candidate(s) for Import Plan '{plan.Plan.Name}'.");

        try
        {
            var progress = new Progress<string>(AddActivity);
            var instances = await _instanceProvisioner.ProvisionAsync(
                plan, PrismPathTextBox.Text.Trim(), progress, _runCancellation.Token);

            // Candidate IDs can be populated before provisioning but still refer to a different
            // Prism data profile. The provisioner may replace those IDs after creating instances
            // in the currently selected profile. Snapshot decisions must therefore depend on
            // persisted snapshot provenance and the final assignments, not merely prefilled IDs.
            var createSnapshot = ImportPlanService.ShouldCreateProvisionedSnapshot(
                sourcePath, _paths.PlansDirectory, originalInstanceAssignments, plan);
            var selectedPlanPath = sourcePath;
            if (createSnapshot)
            {
                selectedPlanPath = _importPlanService.SaveProvisionedPlan(plan, _paths.PlansDirectory);
                var snapshotValidation = _importPlanService.LoadAndValidate(selectedPlanPath);
                if (!snapshotValidation.IsValid || snapshotValidation.Plan is null)
                    throw new InvalidDataException(
                        "Instances were provisioned, but the saved Import Plan snapshot failed validation: " +
                        string.Join(" ", snapshotValidation.Errors));

                SetSelectedImportPlan(selectedPlanPath, snapshotValidation);
                AddActivity($"Saved provisioned Import Plan snapshot: {selectedPlanPath}.");
            }
            else
            {
                var refreshed = _importPlanService.LoadAndValidate(sourcePath);
                SetSelectedImportPlan(sourcePath, refreshed);
                AddActivity("Re-verified the existing provisioned Import Plan snapshot; candidate instance assignments were unchanged.");
            }

            AddActivity($"Provisioned or verified {instances.Count} Prism candidate instance(s).");
            MessageBox.Show(this,
                $"Provisioned or verified {instances.Count} Prism candidate instance(s).\n\n" +
                string.Join(Environment.NewLine, instances.Select((instance, index) =>
                    $"{plan.Candidates[index].Name}: {instance.Id}")) +
                (createSnapshot
                    ? $"\n\nProvisioned Import Plan snapshot saved to:\n{selectedPlanPath}"
                    : $"\n\nExisting provisioned Import Plan snapshot retained:\n{selectedPlanPath}") +
                "\n\nMCBench has re-evaluated the selected plan. Check the Import Plan status line for any remaining Run blockers.",
                "Prism candidates ready", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException)
        {
            try { SaveProvisionedImportPlanSnapshot(plan, sourcePath); }
            catch (Exception saveError) { AddActivity($"Could not save partial Prism instance checkpoint: {saveError.Message}"); }
            AddActivity("Import Plan Prism provisioning cancelled. Any instances already created were left untouched.");
            MessageBox.Show(this,
                "Provisioning was cancelled. Any Prism instances already created were left untouched. " +
                "A local Import Plan snapshot was saved if Prism had assigned any candidate instance IDs.",
                "Provisioning cancelled", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            try { SaveProvisionedImportPlanSnapshot(plan, sourcePath); }
            catch (Exception saveError) { AddActivity($"Could not save partial Prism instance checkpoint: {saveError.Message}"); }
            AddActivity($"Import Plan Prism provisioning failed: {ex.Message}");
            MessageBox.Show(this,
                ex.Message + "\n\nAny Prism instances already created were left untouched. " +
                "Review the selected Prism profile before retrying.",
                "Prism provisioning failed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _runCancellation.Dispose();
            _runCancellation = null;
            CancelBenchmarkButton.IsEnabled = false;
            if (_selectedImportPlanPath is not null && File.Exists(_selectedImportPlanPath))
            {
                var refreshed = _importPlanService.LoadAndValidate(_selectedImportPlanPath);
                SetSelectedImportPlan(_selectedImportPlanPath, refreshed);
            }
            else
            {
                ProvisionImportPlanButton.IsEnabled = false;
                PreviewImportPlanButton.IsEnabled = false;
                RunImportPlanButton.IsEnabled = false;
            }
            UpdateRunAvailability();
        }
    }

    private void ValidateImportPlan_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select an MCBench Import Plan",
            InitialDirectory = _paths.PlansDirectory,
            Filter = "Import Plans (*.yaml;*.yml)|*.yaml;*.yml|All files (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true)
            return;

        var result = _importPlanService.LoadAndValidate(dialog.FileName);
        SetSelectedImportPlan(dialog.FileName, result);
        AddActivity(result.IsValid
            ? $"Import Plan validated: {Path.GetFileName(dialog.FileName)} ({result.ScheduledExecutions:N0} scheduled executions)."
            : $"Import Plan rejected: {Path.GetFileName(dialog.FileName)}");

        var lines = new List<string>
        {
            result.IsValid ? "Import Plan structure validated." : "Import Plan validation failed."
        };
        ImportPlanExecutionPreflightResult? preflight = null;
        if (result.Plan is not null)
        {
            preflight = _procedureExecutionCoordinator.Preflight(result.Plan);
            var missingCandidates = result.Plan.Candidates
                .Where(candidate =>
                    string.IsNullOrWhiteSpace(candidate.PrismInstanceId) ||
                    !_prismService.TryGetInstanceDirectory(candidate.PrismInstanceId, out _))
                .Select(candidate => string.IsNullOrWhiteSpace(candidate.PrismInstanceId)
                    ? $"Candidate '{candidate.Id}' has no Prism instance ID assigned."
                    : $"Candidate '{candidate.Id}' instance '{candidate.PrismInstanceId}' is not present in the currently selected Prism data profile '{_paths.PrismDataDirectory}'.")
                .ToArray();

            lines.Add($"Plan: {result.Plan.Plan.Name}");
            lines.Add($"Candidates: {result.Plan.Candidates.Count}");
            lines.Add($"Procedure steps: {result.Plan.Steps.Count}");
            lines.Add($"Scheduled executions including warm-ups: {result.ScheduledExecutions:N0}");
            lines.Add(preflight!.IsRunnable
                ? "All required capabilities and adapter routes are available."
                : "This plan is not executable in this app build. Importing a Procedure adds data and fixtures, not runtime adapters, workload engines, or measurement providers.");
            lines.AddRange(preflight.MissingAdapters.Select(item => $"MISSING INTEGRATION: {item}"));
            lines.AddRange(missingCandidates.Select(item => $"MISSING PRISM CANDIDATE: {item}"));

            var runReady = preflight.IsRunnable && missingCandidates.Length == 0 && _runCancellation is null;
            lines.Add(runReady
                ? "RUN STATUS: Ready. The Run Import Plan button should be enabled."
                : "RUN STATUS: Blocked. At least one integration, Prism candidate, or operation-state requirement is not satisfied.");
        }
        lines.AddRange(result.Errors.Select(error => $"ERROR: {error}"));
        lines.AddRange(result.Warnings.Select(warning => $"NOTE: {warning}"));
        MessageBox.Show(this, string.Join(Environment.NewLine, lines),
            "Import Plan validation", MessageBoxButton.OK,
            preflight?.IsRunnable == true ? MessageBoxImage.Information :
            result.IsValid ? MessageBoxImage.Warning : MessageBoxImage.Error);
    }

    private void ImportExperimentBundle_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import a complete MCBench Experiment Bundle",
            InitialDirectory = GetImportSourceDirectory(),
            Filter = "MCBench Experiment Bundles (*.mcbundle.zip;*.zip)|*.mcbundle.zip;*.zip",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            var imported = _experimentBundles.ImportBundle(dialog.FileName);
            ActivatePrismFabricControlBridgeIfInstalled();
            ActivateFabricGameTickWaitAdapterIfInstalled();
            RefreshProcedureStatus();
            RefreshAdapterPackages();
            RefreshExperimentBundles();
            var validation = _importPlanService.LoadAndValidate(imported.ImportPlanPath);
            SetSelectedImportPlan(imported.ImportPlanPath, validation);
            AddActivity($"Imported Experiment Bundle '{imported.Manifest.Id}' v{imported.Manifest.Version}; SHA-256 {imported.PackageSha256}.");
            var adapterSummary = string.Join(Environment.NewLine, imported.Adapters.Select(adapter =>
                $"{adapter.Manifest.Id} v{adapter.Manifest.Version} — {adapter.Status}"));
            var message =
                $"Bundle: {imported.Manifest.Name} ({imported.Manifest.Id} v{imported.Manifest.Version})\\n" +
                $"Adapter Packages ({imported.Adapters.Count}):\\n{adapterSummary}\\n" +
                $"Procedure: {imported.Procedure.Manifest.Id} v{imported.Procedure.Manifest.Version}\\n" +
                $"Import Plan: {Path.GetFileName(imported.ImportPlanPath)}\\n" +
                $"Scheduled executions: {imported.ScheduledExecutions}\\n\\n" +
                $"Plan missing capabilities: {string.Join(", ", imported.MissingCapabilities)}\\n\\n" +
                "All declared bundle components were imported and validated. Run eligibility still depends on registered host integrations and assigned Prism candidates.";
            MessageBox.Show(this, message, "Experiment Bundle imported",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AddActivity($"Experiment Bundle import rejected: {ex.Message}");
            MessageBox.Show(this, ex.Message, "Experiment Bundle rejected",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ImportAdapterPackage_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import a separately versioned MCBench Adapter Package",
            InitialDirectory = GetImportSourceDirectory(),
            Filter = "MCBench Adapter Packages (*.zip)|*.zip",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            var imported = _adapterPackages.ImportPackage(dialog.FileName);
            ActivatePrismFabricControlBridgeIfInstalled();
            ActivateFabricGameTickWaitAdapterIfInstalled();
            RefreshAdapterPackages();
            RefreshProcedureStatus();
            RefreshSelectedImportPlanPreflight();
            AddActivity($"Imported Adapter Package '{imported.Manifest.Id}' v{imported.Manifest.Version}; SHA-256 {imported.PackageSha256}.");
            MessageBox.Show(this,
                $"Imported {imported.Manifest.Name} ({imported.Manifest.Id} v{imported.Manifest.Version}).\n\n" +
                $"Artifact verified: {imported.ArtifactVerified}\n{imported.Status}",
                "Adapter Package imported", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AddActivity($"Adapter Package import rejected: {ex.Message}");
            MessageBox.Show(this, ex.Message, "Adapter Package rejected",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ImportProcedure_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import a declarative MCBench Procedure package",
            InitialDirectory = GetImportSourceDirectory(),
            Filter = "MCBench Procedure packages (*.zip)|*.zip",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            var imported = _procedures.ImportPackage(dialog.FileName);
            RefreshProcedureStatus();
            AddActivity($"Imported Procedure '{imported.Manifest.Id}' v{imported.Manifest.Version}; SHA-256 {imported.PackageSha256}.");

            var message = $"Imported {imported.Manifest.Name} ({imported.Manifest.Id} v{imported.Manifest.Version}).\n" +
                          $"Workloads: {string.Join(", ", imported.Manifest.Workloads.Select(w => w.Id))}\n" +
                          $"Package SHA-256: {imported.PackageSha256}\n\n" +
                          "The package added declarative actions and verified fixture files only. It did not install executable adapters, Minecraft mods, external tools, or arbitrary commands.";
            if (_selectedImportPlanPath is not null)
            {
                var validation = _importPlanService.LoadAndValidate(_selectedImportPlanPath);
                SetSelectedImportPlan(_selectedImportPlanPath, validation);
            }
            MessageBox.Show(this, message, "Procedure imported",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AddActivity($"Procedure package rejected: {ex.Message}");
            MessageBox.Show(this, ex.Message, "Procedure package rejected",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void LoadImportPlanFromGitHub_Click(object sender, RoutedEventArgs e)
    {
        if (_runCancellation is not null)
            return;

        var rawUrl = PromptForText(
            "Load Import Plan from GitHub",
            "Paste a raw.githubusercontent.com URL to an Import Plan pinned to a full 40-character commit SHA. Branch names and tags are not accepted.");
        if (string.IsNullOrWhiteSpace(rawUrl))
            return;

        _runCancellation = new CancellationTokenSource();
        CancelBenchmarkButton.IsEnabled = true;
        PreviewImportPlanButton.IsEnabled = false;
        RunImportPlanButton.IsEnabled = false;
        try
        {
            AddActivity("Fetching commit-pinned Import Plan.");
            var fetched = await _githubPlanService.FetchPinnedPlanAsync(rawUrl, _runCancellation.Token);
            var validation = _importPlanService.LoadAndValidate(fetched.LocalPath);
            SetSelectedImportPlan(fetched.LocalPath, validation);
            AddActivity($"Import Plan fetched from commit {fetched.CommitSha}; SHA-256 {fetched.Sha256}.");

            var message = validation.IsValid
                ? $"Loaded Import Plan from commit {fetched.CommitSha}.\nScheduled executions: {validation.ScheduledExecutions:N0}.\nLocal copy: {fetched.LocalPath}"
                : "The fetched file is not a valid Import Plan.\n" + string.Join("\n", validation.Errors);
            if (validation.Warnings.Count > 0)
                message += "\n\nNotes:\n" + string.Join("\n", validation.Warnings);
            MessageBox.Show(this, message, "Import Plan from GitHub",
                MessageBoxButton.OK, validation.IsValid ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (OperationCanceledException)
        {
            AddActivity("Import Plan fetch cancelled.");
        }
        catch (Exception ex)
        {
            AddActivity($"Import Plan fetch failed: {ex.Message}");
            MessageBox.Show(this, ex.Message, "Could not load Import Plan",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _runCancellation.Dispose();
            _runCancellation = null;
            CancelBenchmarkButton.IsEnabled = false;
            if (_selectedImportPlanPath is not null && File.Exists(_selectedImportPlanPath))
            {
                var refreshed = _importPlanService.LoadAndValidate(_selectedImportPlanPath);
                SetSelectedImportPlan(_selectedImportPlanPath, refreshed);
            }
            else
            {
                PreviewImportPlanButton.IsEnabled = _selectedImportPlan is not null;
                RunImportPlanButton.IsEnabled = false;
            }
        }
    }

    private async void RunImportPlan_Click(object sender, RoutedEventArgs e)
    {
        if (_runCancellation is not null || _selectedImportPlanPath is null)
            return;

        var validation = _importPlanService.LoadAndValidate(_selectedImportPlanPath);
        SetSelectedImportPlan(_selectedImportPlanPath, validation);
        if (!validation.IsValid || validation.Plan is null)
        {
            MessageBox.Show(this, "The selected Import Plan is no longer valid. Validate it again after fixing the reported errors.",
                "Cannot run Import Plan", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var preflight = _procedureExecutionCoordinator.Preflight(validation.Plan);
        var candidatesReady = validation.Plan.Candidates.All(candidate =>
            !string.IsNullOrWhiteSpace(candidate.PrismInstanceId) &&
            _prismService.TryGetInstanceDirectory(candidate.PrismInstanceId, out _));
        if (!preflight.IsRunnable || !candidatesReady)
        {
            var missing = preflight.Validation.MissingCapabilities
                .Concat(preflight.MissingAdapters)
                .Distinct(StringComparer.Ordinal);
            MessageBox.Show(this,
                "This Import Plan cannot run yet. No actions were started.\n\n" +
                string.Join(Environment.NewLine, missing) +
                (candidatesReady ? "" : Environment.NewLine + "Provision the selected Prism candidate before running."),
                "Required integrations are missing", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var warmups = validation.Plan.Steps.Sum(step =>
            (step.CandidateIds.Count == 0 ? validation.Plan.Candidates.Count : step.CandidateIds.Count) *
            step.WarmupRepetitions);
        var measured = validation.ScheduledExecutions - warmups;
        var confirmation = MessageBox.Show(this,
            $"Run '{validation.Plan.Plan.Name}'?\n\n" +
            $"Scheduled executions: {validation.ScheduledExecutions:N0}\n" +
            $"Warm-ups: {warmups:N0}; measured: {measured:N0}\n" +
            $"Execution order: {validation.Plan.Execution.Order}\n" +
            $"Maximum duration: {validation.Plan.Execution.MaximumDurationMinutes} minutes\n\n" +
            "This will launch the selected runtime adapters sequentially and write results under Data/Results.",
            "Confirm Import Plan run", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (confirmation != MessageBoxResult.OK)
            return;

        _runCancellation = new CancellationTokenSource();
        RunImportPlanButton.IsEnabled = false;
        PreviewImportPlanButton.IsEnabled = false;
        CancelBenchmarkButton.IsEnabled = true;
        AddActivity($"Import Plan '{validation.Plan.Plan.Name}' started; {validation.ScheduledExecutions:N0} scheduled executions.");

        try
        {
            var progress = new Progress<string>(AddActivity);
            var report = await _procedureExecutionCoordinator.RunAsync(
                validation.Plan,
                progress,
                _runCancellation.Token);

            var summary =
                $"Status: {report.Status}\n" +
                $"Execution records: {report.Executions.Count}\n" +
                $"Results: {report.ResultsDirectory}";
            if (report.Warnings.Count > 0)
                summary += "\n\nWarnings:\n" + string.Join("\n", report.Warnings);

            AddActivity($"Import Plan {report.Status}; {report.Executions.Count} execution records saved.");
            await RefreshImportPlanHistoryAsync();
            MessageBox.Show(this, summary, "Import Plan finished",
                MessageBoxButton.OK,
                report.Status == "completed" ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            AddActivity($"Import Plan execution failed before result creation: {ex.Message}");
            MessageBox.Show(this, ex.Message, "Import Plan failed",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _runCancellation.Dispose();
            _runCancellation = null;
            CancelBenchmarkButton.IsEnabled = false;

            if (_selectedImportPlanPath is not null && File.Exists(_selectedImportPlanPath))
            {
                var refreshed = _importPlanService.LoadAndValidate(_selectedImportPlanPath);
                SetSelectedImportPlan(_selectedImportPlanPath, refreshed);
            }
            else
            {
                RunImportPlanButton.IsEnabled = false;
            }

            UpdateRunAvailability();
            if (_closeAfterRun)
            {
                _closeAfterRun = false;
                Close();
            }
        }
    }

    private void PreviewImportPlan_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedImportPlanPath is null)
            return;

        var validation = _importPlanService.LoadAndValidate(_selectedImportPlanPath);
        SetSelectedImportPlan(_selectedImportPlanPath, validation);
        if (!validation.IsValid || validation.Plan is null)
        {
            MessageBox.Show(this, string.Join(Environment.NewLine, validation.Errors),
                "Import Plan is invalid", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            var compiled = _importPlanCompiler.Compile(validation.Plan);
            var warmups = compiled.Executions.Count(item => item.IsWarmup);
            var measured = compiled.Executions.Count - warmups;
            var summary = compiled.Executions
                .GroupBy(item => $"{item.ProcedureId} / {item.WorkloadId}")
                .Select(group => $"{group.Key}: {group.Count()} executions")
                .ToList();
            var sample = compiled.Executions.Take(24).Select(item =>
                $"#{item.Ordinal} {(item.IsWarmup ? "WARM-UP" : "MEASURE")} | {item.StepId} | {item.CandidateId} | repetition {item.Repetition}");
            var message = $"Compiled schedule: {compiled.Executions.Count:N0} total executions\n" +
                          $"Warm-ups: {warmups:N0}; measured: {measured:N0}\n" +
                          $"Order: {validation.Plan.Execution.Order}; seed: {validation.Plan.Execution.RandomSeed}\n\n" +
                          string.Join(Environment.NewLine, summary) +
                          "\n\nFirst scheduled executions:\n" + string.Join(Environment.NewLine, sample);
            var preflight = _procedureExecutionCoordinator.Preflight(validation.Plan);
            if (!preflight.IsRunnable)
            {
                message += "\n\nNOT RUNNABLE: no benchmark was started.";
                var missing = validation.MissingCapabilities
                    .Concat(preflight.MissingAdapters)
                    .Distinct(StringComparer.Ordinal);
                message += "\n" + string.Join("\n", missing);
            }
            MessageBox.Show(this, message, "Import Plan schedule preview",
                MessageBoxButton.OK, preflight.IsRunnable ? MessageBoxImage.Information : MessageBoxImage.Warning);
            AddActivity($"Compiled Import Plan schedule preview: {compiled.Executions.Count:N0} executions; no Minecraft process was started.");
        }
        catch (Exception ex)
        {
            AddActivity($"Import Plan compilation failed: {ex.Message}");
            MessageBox.Show(this, ex.Message, "Could not compile Import Plan",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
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
        var instancesReady = supportedPlan && _selectedPlan!.Variants.All(v =>
            !string.IsNullOrWhiteSpace(v.PrismInstanceId) &&
            _prismService.TryGetInstanceDirectory(v.PrismInstanceId, out _));
        RunBenchmarkButton.IsEnabled = _runCancellation is null && prismConfigured &&
                                       instancesReady && !string.IsNullOrWhiteSpace(_selectedPlanPath);
        ProvisionInstancesButton.IsEnabled = _runCancellation is null && prismConfigured &&
                                             supportedPlan && _selectedPlan is not null;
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
        var instancesReady = processOnly && result.Plan.Variants.All(v =>
            !string.IsNullOrWhiteSpace(v.PrismInstanceId) &&
            _prismService.TryGetInstanceDirectory(v.PrismInstanceId, out _));
        PlanSelectionText.Text = !processOnly
            ? $"Selected: {Path.GetFileName(path)} — valid YAML, but this build only runs processObservation plans. FPS/server/network targets are not run."
            : instancesReady
                ? $"Selected: {Path.GetFileName(path)} — process observation ready."
                : $"Selected: {Path.GetFileName(path)} — valid; provision Prism instances before running.";
        UpdateRunAvailability();
    }

    private string? PromptForText(string title, string prompt, string initialValue = "")
    {
        var dialog = new Window
        {
            Title = title,
            Owner = this,
            Width = 760,
            Height = 210,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock
        {
            Text = prompt,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        });
        var input = new TextBox
        {
            Text = initialValue,
            MinWidth = 700,
            Margin = new Thickness(0, 0, 0, 14)
        };
        panel.Children.Add(input);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var ok = new Button { Content = "Load", MinWidth = 90, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", MinWidth = 90, IsCancel = true };
        ok.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        dialog.Content = panel;

        return dialog.ShowDialog() == true ? input.Text.Trim() : null;
    }

    private void SaveProvisioningCheckpoint(BenchmarkPlan plan, string? sourcePlanPath)
    {
        if (!plan.Variants.Any(v =>
                !string.IsNullOrWhiteSpace(v.PrismInstanceId) &&
                _prismService.TryGetInstanceDirectory(v.PrismInstanceId, out _)))
            return;

        try
        {
            var checkpointPath = _planService.SaveGeneratedPlan(plan, _paths.PlansDirectory);
            if (!string.IsNullOrWhiteSpace(sourcePlanPath) &&
                File.Exists(sourcePlanPath + ".source.json"))
            {
                File.Copy(sourcePlanPath + ".source.json", checkpointPath + ".source.json", true);
            }

            var validation = _planService.LoadAndValidate(checkpointPath);
            SetSelectedPlan(checkpointPath, validation);
            AddActivity($"Provisioning checkpoint saved for retry: {Path.GetFileName(checkpointPath)}");
        }
        catch (Exception ex)
        {
            AddActivity($"Could not save provisioning checkpoint: {ex.Message}");
        }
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
                $"Created starter plan:\n{path}\n\nThis plan pins Minecraft 26.3 and Fabric Loader 0.20.1 and starts with two clean Fabric variants. To compare a modpack, add exact Modrinth project IDs and immutable version IDs to the candidate mods list. Choose Load from GitHub for a commit-pinned repository plan, or Validate / select plan to use this local file. Then choose Provision Prism instances; MCBench installs Minecraft, Fabric, and pinned mods into its portable Prism profile. Java 25 must be configured in Prism. The current adapter measures process startup and early-start CPU/memory, not FPS.",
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

    private async void LoadFromGitHub_Click(object sender, RoutedEventArgs e)
    {
        if (_runCancellation is not null)
            return;

        var rawUrl = PromptForText(
            "Load benchmark plan from GitHub",
            "Paste a raw.githubusercontent.com URL to a YAML plan pinned to a full 40-character commit SHA. Branch names and tags are not accepted.");
        if (string.IsNullOrWhiteSpace(rawUrl))
            return;

        _runCancellation = new CancellationTokenSource();
        RunBenchmarkButton.IsEnabled = false;
        ProvisionInstancesButton.IsEnabled = false;
        CancelBenchmarkButton.IsEnabled = true;
        try
        {
            AddActivity("Fetching repository benchmark instructions from the pinned commit.");
            var fetched = await _githubPlanService.FetchPinnedPlanAsync(rawUrl, _runCancellation.Token);
            var validation = _planService.LoadAndValidate(fetched.LocalPath);
            SetSelectedPlan(fetched.LocalPath, validation);
            AddActivity($"Repository plan fetched from commit {fetched.CommitSha}; SHA-256 {fetched.Sha256}.");

            if (!validation.IsValid)
            {
                var errors = string.Join(Environment.NewLine, validation.Errors);
                MessageBox.Show(this, errors, "Repository plan is invalid", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else
            {
                var message = $"Loaded and validated plan from commit {fetched.CommitSha}.\nLocal copy: {fetched.LocalPath}";
                if (validation.Warnings.Count > 0)
                    message += "\n\nNotes:\n" + string.Join("\n", validation.Warnings);
                MessageBox.Show(this, message, "Repository plan loaded", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (OperationCanceledException)
        {
            AddActivity("Repository plan fetch cancelled.");
        }
        catch (Exception ex)
        {
            AddActivity($"Repository plan load failed: {ex.Message}");
            MessageBox.Show(this, ex.Message, "Could not load repository plan", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _benchmarkUiTimer.Stop();
            _benchmarkStopwatch?.Stop();
            UpdateBenchmarkUi("Finished");
            BenchmarkProgressPanel.Visibility = Visibility.Visible;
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

    private async void ProvisionInstances_Click(object sender, RoutedEventArgs e)
    {
        if (_runCancellation is not null || _selectedPlan is null || _selectedPlanPath is null)
            return;

        var validation = _planService.LoadAndValidate(_selectedPlanPath);
        SetSelectedPlan(_selectedPlanPath, validation);
        if (!validation.IsValid || validation.Plan is null)
        {
            MessageBox.Show(this, "Select a valid repository benchmark plan first.",
                "Cannot provision instances", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!validation.Plan.Environment.ProcessObservation ||
            validation.Plan.Environment.Client || validation.Plan.Environment.Server || validation.Plan.Environment.Network)
        {
            MessageBox.Show(this,
                "This build provisions the Fabric process-observation benchmark profile. Client FPS, dedicated-server, and network execution targets are not implemented yet.",
                "Unsupported benchmark target", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var prismExecutable = PrismPathTextBox.Text.Trim();
        if (!File.Exists(prismExecutable))
        {
            MessageBox.Show(this, "Locate PrismLauncher.exe before provisioning.",
                "Prism Launcher required", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var plan = validation.Plan;
        var modCount = plan.Variants.Sum(v => v.Mods.Count);
        var details = string.Join(Environment.NewLine, plan.Variants.Select(v =>
        {
            var modList = v.Mods.Count == 0
                ? "no third-party mods (clean Fabric)"
                : string.Join(", ", v.Mods.Take(10).Select(m => $"{m.Source}:{m.Project}@{m.Version}")) +
                  (v.Mods.Count > 10 ? $", and {v.Mods.Count - 10} more" : "");
            return $"• {v.Name}: {modList}";
        }));
        var confirmation =
            $"MCBench will create new Prism instances for variants without a verified managed-profile instance, and verify any existing IDs before reuse. Existing instances will not be changed or deleted.\n\n" +
            $"Minecraft: {plan.Benchmark.MinecraftVersion}\nFabric Loader: {plan.Benchmark.FabricLoaderVersion ?? "(not pinned)"}\n" +
            $"Java major required by plan: {plan.Benchmark.JavaMajor}\nTotal direct mod references: {modCount}\n\n{details}\n\n" +
            "Prism will download Minecraft, Fabric and the mod files from pinned Modrinth versions and its trusted CDN. Java 25 must be available/configured in Prism. Review the project/version list above before approving. Continue?";
        if (MessageBox.Show(this, confirmation, "Provision benchmark instances",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _runCancellation = new CancellationTokenSource();
        RunBenchmarkButton.IsEnabled = false;
        ProvisionInstancesButton.IsEnabled = false;
        CancelBenchmarkButton.IsEnabled = true;
        AddActivity("Provisioning started. This creates new isolated Prism instances; no existing instances are modified.");

        try
        {
            var progress = new Progress<string>(message =>
            {
                AddActivity(message);
                if (message.StartsWith("Run ", StringComparison.Ordinal) &&
                    message.Contains("/", StringComparison.Ordinal))
                {
                    var colon = message.IndexOf(':');
                    var slash = message.IndexOf('/');
                    if (colon > 0 && slash > 4 &&
                        int.TryParse(message.AsSpan(4, slash - 4), out var ordinal))
                    {
                        _benchmarkCompletedSteps = Math.Clamp(ordinal - 1, 0, _benchmarkTotalSteps);
                        UpdateBenchmarkUi(message[..colon]);
                    }
                }
                else if (message.StartsWith("Completed variant ", StringComparison.Ordinal))
                {
                    _benchmarkCompletedSteps = Math.Min(_benchmarkTotalSteps, _benchmarkCompletedSteps + 1);
                    UpdateBenchmarkUi(message);
                }
            });
            var instances = await _instanceProvisioner.ProvisionAsync(
                plan, prismExecutable, progress, _runCancellation.Token);

            for (var i = 0; i < plan.Variants.Count; i++)
                plan.Variants[i].PrismInstanceId = instances[i].Id;

            var sourceSidecar = _selectedPlanPath + ".source.json";
            var generatedPath = _planService.SaveGeneratedPlan(plan, _paths.PlansDirectory);
            if (File.Exists(sourceSidecar))
                File.Copy(sourceSidecar, generatedPath + ".source.json", true);
            var generatedValidation = _planService.LoadAndValidate(generatedPath);
            SetSelectedPlan(generatedPath, generatedValidation);
            AddActivity($"All {instances.Count} Prism instances provisioned and verified. Generated plan: {Path.GetFileName(generatedPath)}");

            MessageBox.Show(this,
                $"Provisioned and verified {instances.Count} instances.\n\n" +
                string.Join(Environment.NewLine, instances.Select(x => $"{x.Name}: {x.Id}")) +
                $"\n\nGenerated plan: {generatedPath}\n\nNext: configure Java 25 in Prism if it is not already selected, then run the process-observation benchmark. This first runner still does not measure FPS.",
                "Instances ready", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException)
        {
            SaveProvisioningCheckpoint(plan, _selectedPlanPath);
            AddActivity("Instance provisioning cancelled. Any instances Prism had already created were left untouched.");
            MessageBox.Show(this,
                "Provisioning was cancelled. Any Prism instances already imported were preserved and were not deleted. " +
                "A local checkpoint was saved when an instance ID had already been assigned, so provisioning can be resumed.",
                "Provisioning cancelled", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            SaveProvisioningCheckpoint(plan, _selectedPlanPath);
            AddActivity($"Instance provisioning failed: {ex.Message}");
            MessageBox.Show(this,
                ex.Message + "\n\nAny Prism instances already created were left untouched. Review the Data/PrismData profile before retrying. " +
                "A local checkpoint was saved when an instance ID had already been assigned.",
                "Provisioning failed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _benchmarkUiTimer.Stop();
            _benchmarkStopwatch?.Stop();
            UpdateBenchmarkUi("Finished");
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

    private void ChoosePrismDataDirectory_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose the Prism Launcher data folder",
            InitialDirectory = _paths.PrismDataDirectory,
            Multiselect = false
        };

        if (dialog.ShowDialog(this) != true)
            return;

        var selectedDirectory = dialog.FolderName;
        var confirmation = MessageBox.Show(
            this,
            $"MCBench will tell Prism to use this data root for imports and launches:\n\n{selectedDirectory}\n\n" +
            "No files will be copied, merged, or deleted. If this is a new/empty folder, Prism may show its first-run setup. " +
            "Choose the existing Prism Launcher root if you want its accounts and instances to remain visible. Continue?",
            "Change Prism data folder",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirmation != MessageBoxResult.Yes)
            return;

        try
        {
            _paths.SetPrismDataDirectory(selectedDirectory);
            Directory.CreateDirectory(_paths.PrismDataDirectory);
            _prismProfileIsExplicit = true;
            var settings = _settings.Load();
            settings.PrismDataDirectory = _paths.PrismDataDirectory;
            _settings.Save(settings);
            PrismDataPathText.Text = _paths.PrismDataDirectory;

            AddActivity($"Prism data folder set to '{_paths.PrismDataDirectory}'. Existing files were not changed.");
            if (_selectedPlanPath is not null)
            {
                var validation = _planService.LoadAndValidate(_selectedPlanPath);
                SetSelectedPlan(_selectedPlanPath, validation);
            }
            RefreshPrismStatus();
        }
        catch (Exception ex)
        {
            AddActivity($"Could not change Prism data folder: {ex.Message}");
            MessageBox.Show(this, ex.Message, "Prism data folder error",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ImportModule_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import a data-only MCBench module package",
            InitialDirectory = GetImportSourceDirectory(),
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
        _benchmarkStopwatch = Stopwatch.StartNew();
        _benchmarkTotalSteps = validation.Plan.Variants.Count * validation.Plan.ProcessObservation!.Repetitions;
        _benchmarkCompletedSteps = 0;
        BenchmarkProgressBar.Minimum = 0;
        BenchmarkProgressBar.Maximum = Math.Max(1, _benchmarkTotalSteps);
        BenchmarkProgressBar.Value = 0;
        BenchmarkProgressBar.IsIndeterminate = false;
        BenchmarkProgressText.Text = $"Starting 0/{_benchmarkTotalSteps}";
        BenchmarkElapsedText.Text = "Elapsed 00:00";
        BenchmarkProgressPanel.Visibility = Visibility.Visible;
        _benchmarkUiTimer.Start();
        RunBenchmarkButton.IsEnabled = false;
        CancelBenchmarkButton.IsEnabled = true;
        AddActivity("Benchmark started. Variants will run sequentially; no forced process termination is used.");

        try
        {
            var progress = new Progress<string>(message =>
            {
                AddActivity(message);
                if (message.StartsWith("Run ", StringComparison.Ordinal))
                {
                    var slash = message.IndexOf('/');
                    var colon = message.IndexOf(':');
                    if (slash > 4 && colon > slash &&
                        int.TryParse(message.AsSpan(4, slash - 4), out var ordinal))
                    {
                        _benchmarkCompletedSteps = Math.Clamp(ordinal - 1, 0, _benchmarkTotalSteps);
                        UpdateBenchmarkUi(message[..colon]);
                    }
                }
                else if (message.StartsWith("Completed variant ", StringComparison.Ordinal))
                {
                    _benchmarkCompletedSteps = Math.Min(_benchmarkTotalSteps, _benchmarkCompletedSteps + 1);
                    UpdateBenchmarkUi(message);
                }
            });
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
            _benchmarkUiTimer.Stop();
            _benchmarkStopwatch?.Stop();
            UpdateBenchmarkUi("Finished");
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

    private void UpdateBenchmarkUi(string? status = null)
    {
        if (_benchmarkStopwatch is not null)
        {
            var elapsed = _benchmarkStopwatch.Elapsed;
            BenchmarkElapsedText.Text = $"Elapsed {elapsed:hh\\:mm\\:ss}";
        }

        if (_benchmarkTotalSteps > 0)
        {
            BenchmarkProgressBar.Maximum = _benchmarkTotalSteps;
            BenchmarkProgressBar.Value = Math.Clamp(_benchmarkCompletedSteps, 0, _benchmarkTotalSteps);
            BenchmarkProgressText.Text = status ?? $"Variants {_benchmarkCompletedSteps}/{_benchmarkTotalSteps}";
        }
        else if (status is not null)
        {
            BenchmarkProgressText.Text = status;
        }
    }

    private void CancelBenchmark_Click(object sender, RoutedEventArgs e)
    {
        if (_runCancellation is null)
            return;

        CancelBenchmarkButton.IsEnabled = false;
        AddActivity("Cancellation requested. Any instance Prism has already created will be preserved; MCBench will not force-terminate Prism or Minecraft.");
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

        // Prism's portable package stores its profile beside PrismLauncher.exe.
        // Only auto-switch when the user has not explicitly selected a data folder.
        var launcherDirectory = Path.GetDirectoryName(dialog.FileName);
        if (!_prismProfileIsExplicit &&
            !string.IsNullOrWhiteSpace(launcherDirectory) &&
            File.Exists(Path.Combine(launcherDirectory, "portable.txt")))
        {
            _paths.SetPrismDataDirectory(launcherDirectory);
            settings.PrismDataDirectory = _paths.PrismDataDirectory;
            _prismProfileIsExplicit = true;
            PrismDataPathText.Text = _paths.PrismDataDirectory;
            AddActivity($"Detected Prism portable mode; using its adjacent profile '{_paths.PrismDataDirectory}'.");
        }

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
                ? $"Prism Launcher started with managed data root '{_paths.PrismDataDirectory}' (process {launcherProcess.Id})."
                : $"Prism launch requested for instance '{instanceId}' (process {launcherProcess.Id}).");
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
        AddActivity("Application close requested. Waiting for the active operation to reach a safe stopping point; Prism and Minecraft will not be force-terminated.");
    }
}
