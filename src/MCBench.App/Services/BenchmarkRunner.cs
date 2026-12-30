using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MCBench.Models;

namespace MCBench.Services;

/// <summary>
/// Runs a bounded, sequential Minecraft process observation. It never kills a process.
/// The supported measurement is process startup / CPU / working-set observation, not FPS or TPS.
/// </summary>
public sealed class BenchmarkRunner(
    PortablePaths paths,
    PrismService prism,
    ResultsStore resultsStore,
    ModuleRegistry modules)
{
    private static readonly TimeSpan MaximumRunDuration = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan GracefulCloseTimeout = TimeSpan.FromSeconds(12);
    private const double MinimumAvailableMemoryBeforeLaunchGiB = 2.0;
    private const double LowMemoryStopThresholdGiB = 1.0;
    private readonly SemaphoreSlim _runGate = new(1, 1);

    public async Task<BenchmarkRunReport> RunAsync(
        string planPath,
        BenchmarkPlan plan,
        string prismExecutablePath,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!await _runGate.WaitAsync(0, cancellationToken))
            throw new InvalidOperationException("A benchmark is already running. Concurrent benchmark runs are disabled.");

        try
        {
            ValidateExecutablePlan(plan, modules, prism, prismExecutablePath);
            using var runBudget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            runBudget.CancelAfter(MaximumRunDuration);
            var token = runBudget.Token;

            var started = DateTimeOffset.UtcNow;
            var definition = plan.ProcessObservation!;
            var planBytes = await File.ReadAllBytesAsync(planPath, token);
            var runId = $"{started:yyyyMMddTHHmmssfffZ}-{Guid.NewGuid():N}";
            var runDirectory = Path.Combine(paths.ResultsDirectory, runId);
            Directory.CreateDirectory(runDirectory);
            modules.TryGetModule(definition.Module, out var moduleManifest);

            var report = new BenchmarkRunReport
            {
                RunId = runId,
                BenchmarkId = plan.Benchmark.Id,
                ModuleId = definition.Module,
                ModuleVersion = moduleManifest?.Version ?? "unknown",
                PlanName = plan.Benchmark.Name,
                PlanPath = Path.GetFullPath(planPath),
                PlanSha256 = Convert.ToHexString(SHA256.HashData(planBytes)).ToLowerInvariant(),
                StartedUtc = started,
                Environment = EnvironmentProbe.Read(),
                ResultsDirectory = runDirectory
            };

            var planSnapshotPath = Path.Combine(runDirectory, "plan.yaml");
            await File.WriteAllBytesAsync(planSnapshotPath, planBytes, CancellationToken.None);
            try
            {
                var total = plan.Variants.Count * definition.Repetitions;
                var ordinal = 0;
                foreach (var variant in plan.Variants)
                {
                    for (var repetition = 1; repetition <= definition.Repetitions; repetition++)
                    {
                        token.ThrowIfCancellationRequested();
                        ordinal++;
                        progress?.Report(
                            $"Run {ordinal}/{total}: launching '{variant.Name}' (instance '{variant.PrismInstanceId}'), repetition {repetition}.");

                        var observation = await ObserveMinecraftAsync(
                            variant.Id,
                            variant.Name,
                            variant.PrismInstanceId,
                            repetition,
                            definition.WaitTimeoutSeconds,
                            definition.SampleSeconds,
                            prismExecutablePath,
                            progress,
                            token);

                        report.Observations.Add(observation);
                        progress?.Report($"Completed variant {ordinal}/{total}: '{variant.Name}' (startup {observation.StartupSeconds:0.0}s, sampled {observation.ActualSampleSeconds:0.0}s).");
                        if (!observation.GracefulShutdownConfirmed)
                        {
                            report.Warnings.Add(
                                $"Minecraft process {observation.JavaProcessId} did not confirm graceful shutdown. No next variant was launched; close the game manually if it is still open.");
                            throw new InvalidOperationException(
                                "The game did not close gracefully after observation. The run stopped to avoid overlapping resource-intensive instances.");
                        }

                        if (observation.GameExitedDuringSample)
                            report.Warnings.Add(
                                $"{variant.Name}, repetition {repetition}: Minecraft exited before the requested sampling window completed.");

                        if (observation.LowMemoryDetected)
                        {
                            throw new BenchmarkSafetyStopException(
                                $"System available physical memory fell below {LowMemoryStopThresholdGiB:0.0} GiB during '{variant.Name}'. MCBench requested a normal game close and stopped before launching another variant.");
                        }
                    }
                }

                report.Status = report.Warnings.Count > 0 ? "completed_with_warnings" : "completed";
            }
            catch (BenchmarkSafetyStopException ex)
            {
                report.Status = "stopped_safety";
                report.Warnings.Add(ex.Message);
            }
            catch (OperationCanceledException)
            {
                report.Status = "cancelled";
                report.Warnings.Add("Run was cancelled or reached the 30-minute safety limit. Any open Minecraft process was only asked to close gracefully.");
            }
            catch (Exception ex)
            {
                report.Status = "failed";
                report.Warnings.Add(ex.Message);
            }
            finally
            {
                report.CompletedUtc = DateTimeOffset.UtcNow;
            }

            var jsonPath = Path.Combine(runDirectory, "result.json");
            var csvPath = Path.Combine(runDirectory, "observations.csv");
            await File.WriteAllTextAsync(
                jsonPath,
                JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }),
                new UTF8Encoding(false),
                CancellationToken.None);
            await File.WriteAllTextAsync(csvPath, BuildCsv(report), new UTF8Encoding(false), CancellationToken.None);
            await resultsStore.SaveRunAsync(report, jsonPath, csvPath, planSnapshotPath, CancellationToken.None);
            progress?.Report($"Run {report.Status}. Results saved to {runDirectory}.");
            return report;
        }
        finally
        {
            _runGate.Release();
        }
    }

    private static void ValidateExecutablePlan(
        BenchmarkPlan plan,
        ModuleRegistry modules,
        PrismService prism,
        string prismExecutablePath)
    {
        if (!plan.Environment.ProcessObservation || plan.ProcessObservation is null)
            throw new InvalidOperationException("The plan must enable environment.processObservation and include its processObservation settings.");
        if (plan.Environment.Client || plan.Environment.Server || plan.Environment.Network)
            throw new NotSupportedException(
                "This runner currently executes process observation only. Disable client, server, and network targets; their in-game benchmark adapters are not implemented yet.");
        if (!modules.SupportsAdapter(plan.ProcessObservation.Module, "minecraft-process-observer"))
            throw new InvalidOperationException(
                $"Module '{plan.ProcessObservation.Module}' is not installed or does not use a supported built-in adapter.");
        if (string.IsNullOrWhiteSpace(plan.ProcessObservation.Module))
            throw new InvalidOperationException("A process observation module must be selected.");
        if (string.IsNullOrWhiteSpace(prismExecutablePath) || !File.Exists(prismExecutablePath))
            throw new InvalidOperationException("Locate a valid PrismLauncher.exe before running the benchmark.");
        if (plan.Variants.Count is < 2 or > 4)
            throw new InvalidOperationException("Process observation requires between 2 and 4 variants.");
        if (plan.ProcessObservation.Repetitions is < 1 or > 3 ||
            plan.ProcessObservation.WaitTimeoutSeconds is < 15 or > 180 ||
            plan.ProcessObservation.SampleSeconds is < 10 or > 120)
            throw new InvalidOperationException("Process observation limits are outside the supported safe ranges.");
        var instanceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var variant in plan.Variants)
        {
            if (string.IsNullOrWhiteSpace(variant.PrismInstanceId) ||
                !System.Text.RegularExpressions.Regex.IsMatch(variant.PrismInstanceId, @"^[A-Za-z0-9._-]{1,100}$"))
                throw new InvalidOperationException($"Variant '{variant.Id}' must specify a valid Prism instance ID.");
            if (!instanceIds.Add(variant.PrismInstanceId))
                throw new InvalidOperationException($"Prism instance ID '{variant.PrismInstanceId}' is assigned to more than one variant.");
            if (!prism.TryGetInstanceDirectory(variant.PrismInstanceId, out _))
                throw new DirectoryNotFoundException(
                    $"Prism instance '{variant.PrismInstanceId}' does not exist in the selected Prism data profile at '{prism.InstancesDirectory}'. " +
                    "Use Launch Prism to open the selected profile, or use Provision instances to create it from the selected repository plan.");
        }
    }

    private static string BuildCsv(BenchmarkRunReport report)
    {
        var builder = new StringBuilder();
        builder.AppendLine("variant_id,variant_name,prism_instance_id,repetition,java_process_id,startup_seconds,requested_sample_seconds,actual_sample_seconds,average_cpu_percent,average_working_set_mib,peak_working_set_mib,game_exited_during_sample,low_memory_detected,graceful_shutdown_confirmed");
        foreach (var item in report.Observations)
        {
            builder.Append(Csv(item.VariantId)).Append(',')
                .Append(Csv(item.VariantName)).Append(',')
                .Append(Csv(item.PrismInstanceId)).Append(',')
                .Append(item.Repetition.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(item.JavaProcessId.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(item.StartupSeconds.ToString("F3", CultureInfo.InvariantCulture)).Append(',')
                .Append(item.RequestedSampleSeconds.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(item.ActualSampleSeconds.ToString("F3", CultureInfo.InvariantCulture)).Append(',')
                .Append(item.AverageCpuPercent.ToString("F2", CultureInfo.InvariantCulture)).Append(',')
                .Append(item.AverageWorkingSetMiB.ToString("F2", CultureInfo.InvariantCulture)).Append(',')
                .Append(item.PeakWorkingSetMiB.ToString("F2", CultureInfo.InvariantCulture)).Append(',')
                .Append(item.GameExitedDuringSample).Append(',')
                .Append(item.LowMemoryDetected).Append(',')
                .Append(item.GracefulShutdownConfirmed).AppendLine();
        }

        return builder.ToString();
    }

    private static string Csv(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";

    private async Task<BenchmarkObservation> ObserveMinecraftAsync(
        string variantId,
        string variantName,
        string instanceId,
        int repetition,
        int waitTimeoutSeconds,
        int sampleSeconds,
        string prismExecutablePath,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        if (!prism.TryGetInstanceDirectory(instanceId, out var instanceDirectory))
            throw new DirectoryNotFoundException(
                $"Prism instance '{instanceId}' was not found under '{prism.InstancesDirectory}'. Use the selected Prism data profile.");
        progress?.Report($"Using Prism instance folder: {instanceDirectory}");

        var preLaunchEnvironment = EnvironmentProbe.Read();
        if (preLaunchEnvironment.AvailableMemoryGiB > 0 &&
            preLaunchEnvironment.AvailableMemoryGiB < MinimumAvailableMemoryBeforeLaunchGiB)
        {
            throw new InvalidOperationException(
                $"Only {preLaunchEnvironment.AvailableMemoryGiB:0.0} GiB of physical memory is available. " +
                $"MCBench requires at least {MinimumAvailableMemoryBeforeLaunchGiB:0.0} GiB free before launching Minecraft.");
        }

        HashSet<int> beforeLaunchJavaProcessIds;
        HashSet<int> existingMinecraftProcessIds;
        try
        {
            var javaProcesses = await Task.Run(GetJavaProcessSnapshot, cancellationToken);
            beforeLaunchJavaProcessIds = javaProcesses.Select(process => process.ProcessId).ToHashSet();
            existingMinecraftProcessIds = javaProcesses
                .Where(process => IsKnownMinecraftProcess(process, prism.JavaDirectory))
                .Select(process => process.ProcessId)
                .ToHashSet();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"MCBench could not inspect existing Minecraft Java processes through Windows Management Instrumentation: {ex.Message}. " +
                "Close Prism and Minecraft, then retry. MCBench will not launch another client when it cannot check for an existing one.", ex);
        }

        if (existingMinecraftProcessIds.Count > 0)
            throw new InvalidOperationException(
                $"A Minecraft Java process is already running (PID(s): {string.Join(", ", existingMinecraftProcessIds)}). Close all Minecraft clients before starting a comparison so variants never overlap.");

        var latestLogPath = Path.Combine(instanceDirectory!, "minecraft", "logs", "latest.log");
        var logWriteBeforeLaunchUtc = GetLastWriteTimeUtcOrMin(latestLogPath);
        var launchStarted = DateTimeOffset.UtcNow;
        Process? prismProcess = null;
        Process? gameProcess = null;
        var gracefulCloseAttempted = false;
        var launchTimedOut = false;
        try
        {
            prismProcess = prism.Launch(prismExecutablePath, instanceId);
            progress?.Report($"Prism launch request sent for '{instanceId}' (launcher process {prismProcess.Id}). Waiting for its Minecraft Java process.");

            try
            {
                gameProcess = await WaitForMinecraftProcessAsync(
                    beforeLaunchJavaProcessIds,
                    instanceDirectory!,
                    prism.JavaDirectory,
                    launchStarted,
                    logWriteBeforeLaunchUtc,
                    TimeSpan.FromSeconds(waitTimeoutSeconds),
                    progress,
                    cancellationToken);
            }
            catch (TimeoutException ex)
            {
                launchTimedOut = true;
                var logTail = TryReadLogTail(latestLogPath, 30);
                var javaDiagnostics = TryGetJavaProcessDiagnostics(instanceDirectory!, prism.JavaDirectory);
                var prismState = prismProcess.HasExited
                    ? $"Prism CLI process exited with code {SafeExitCode(prismProcess)}."
                    : "Prism CLI process is still running or forwarded the request to an existing Prism window.";
                throw new TimeoutException(
                    $"{ex.Message} {prismState} Confirm the Prism account is authenticated, Java is configured in Prism, and the instance opens manually. " +
                    (logTail.Length > 0 ? $"Latest game log tail ({latestLogPath}):{Environment.NewLine}{logTail}" : $"No latest.log was found at '{latestLogPath}'.") +
                    (javaDiagnostics.Length > 0 ? $"{Environment.NewLine}Java process diagnostics:{Environment.NewLine}{javaDiagnostics}" : ""),
                    ex);
            }

            var detectedAt = DateTimeOffset.UtcNow;
            progress?.Report($"Minecraft Java process detected (PID {gameProcess.Id}); sampling for {sampleSeconds} seconds.");

            var startupSeconds = Math.Max(0, (detectedAt - launchStarted).TotalSeconds);
            var initialCpu = gameProcess.TotalProcessorTime;
            var wallClock = Stopwatch.StartNew();
            long peakWorkingSet = 0;
            double workingSetSum = 0;
            var samples = 0;
            var gameExited = false;
            var lowMemoryDetected = false;

            for (var i = 0; i < sampleSeconds; i++)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
                try
                {
                    gameProcess.Refresh();
                    if (gameProcess.HasExited)
                    {
                        gameExited = true;
                        break;
                    }

                    var availableMemoryGiB = EnvironmentProbe.Read().AvailableMemoryGiB;
                    if (availableMemoryGiB > 0 && availableMemoryGiB < LowMemoryStopThresholdGiB)
                    {
                        lowMemoryDetected = true;
                        progress?.Report(
                            $"Available physical memory fell to {availableMemoryGiB:0.0} GiB. Requesting graceful Minecraft shutdown.");
                        break;
                    }

                    var workingSet = gameProcess.WorkingSet64;
                    peakWorkingSet = Math.Max(peakWorkingSet, workingSet);
                    workingSetSum += workingSet;
                    samples++;
                }
                catch (InvalidOperationException)
                {
                    gameExited = true;
                    break;
                }
            }

            wallClock.Stop();
            gameProcess.Refresh();
            var cpuSeconds = Math.Max(0, (gameProcess.HasExited
                ? TimeSpan.Zero
                : gameProcess.TotalProcessorTime - initialCpu).TotalSeconds);
            var averageCpu = wallClock.Elapsed.TotalSeconds <= 0
                ? 0
                : cpuSeconds / wallClock.Elapsed.TotalSeconds / Math.Max(1, Environment.ProcessorCount) * 100d;

            gracefulCloseAttempted = true;
            var graceful = await RequestGracefulCloseAsync(gameProcess);
            return new BenchmarkObservation
            {
                VariantId = variantId,
                VariantName = variantName,
                PrismInstanceId = instanceId,
                Repetition = repetition,
                JavaProcessId = gameProcess.Id,
                StartupSeconds = startupSeconds,
                RequestedSampleSeconds = sampleSeconds,
                ActualSampleSeconds = wallClock.Elapsed.TotalSeconds,
                AverageCpuPercent = Math.Clamp(averageCpu, 0, 100),
                AverageWorkingSetMiB = samples == 0 ? 0 : workingSetSum / samples / 1024d / 1024d,
                PeakWorkingSetMiB = peakWorkingSet / 1024d / 1024d,
                GameExitedDuringSample = gameExited,
                LowMemoryDetected = lowMemoryDetected,
                GracefulShutdownConfirmed = graceful,
                ProcessDetectedUtc = detectedAt
            };
        }
        finally
        {
            // If cancellation occurs while Prism is starting, continue bounded discovery for the
            // configured launch timeout so a late-starting client can still receive a graceful
            // close request. No Process.Kill/TerminateProcess fallback is ever used.
            if (gameProcess is null && prismProcess is not null && !launchTimedOut)
            {
                try
                {
                    // Only cancellation may take this late-start discovery path. A real timeout
                    // already consumed the configured wait budget; repeating it caused a hidden
                    // second timeout and doubled the visible failure delay.
                    gameProcess = await WaitForMinecraftProcessAsync(
                        beforeLaunchJavaProcessIds,
                        instanceDirectory!,
                        prism.JavaDirectory,
                        launchStarted,
                        logWriteBeforeLaunchUtc,
                        TimeSpan.FromSeconds(waitTimeoutSeconds),
                        progress,
                        CancellationToken.None);
                }
                catch
                {
                    // The game may not have started; leave Prism open for the user.
                }
            }

            if (gameProcess is not null)
            {
                try
                {
                    if (!gameProcess.HasExited && !gracefulCloseAttempted)
                        await RequestGracefulCloseAsync(gameProcess);
                }
                catch
                {
                    // Never force-terminate a process if status inspection fails.
                }
                gameProcess.Dispose();
            }

            prismProcess?.Dispose();
        }
    }

    private static async Task<Process> WaitForMinecraftProcessAsync(
        HashSet<int> previousJavaProcessIds,
        string instanceDirectory,
        string managedJavaDirectory,
        DateTimeOffset launchStartedUtc,
        DateTime logWriteBeforeLaunchUtc,
        TimeSpan timeout,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        var timer = Stopwatch.StartNew();
        var lastProgress = TimeSpan.Zero;
        var latestLogPath = Path.Combine(instanceDirectory, "minecraft", "logs", "latest.log");

        while (timer.Elapsed < timeout)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var javaProcesses = await Task.Run(GetJavaProcessSnapshot, cancellationToken);
            var newJavaProcesses = javaProcesses
                .Where(process => !previousJavaProcessIds.Contains(process.ProcessId))
                .ToArray();

            var directMatches = newJavaProcesses
                .Where(process =>
                    IsMinecraftCommandLine(process.CommandLine) ||
                    IsTargetInstanceCommandLine(process.CommandLine, instanceDirectory))
                .ToArray();

            JavaProcessDetails? selected = directMatches.Length == 1 ? directMatches[0] : null;

            // Recent Minecraft versions / Prism launch configurations do not always expose
            // --gameDir or a recognizable main class in WMI's command line. When the target
            // instance's latest.log is demonstrably rewritten after this launch request, a
            // unique new Java process is a safe fallback. Prefer Java installed inside this
            // selected Prism profile when several Java applications start concurrently.
            if (selected is null && directMatches.Length == 0 &&
                IsGameLogUpdated(latestLogPath, logWriteBeforeLaunchUtc, launchStartedUtc))
            {
                var managedCandidates = newJavaProcesses
                    .Where(process => IsPathWithinDirectory(process.ExecutablePath, managedJavaDirectory))
                    .ToArray();

                if (managedCandidates.Length == 1)
                    selected = managedCandidates[0];
                else if (managedCandidates.Length == 0 && newJavaProcesses.Length == 1)
                    selected = newJavaProcesses[0];
            }

            if (selected is not null)
            {
                try
                {
                    return Process.GetProcessById(selected.ProcessId);
                }
                catch (ArgumentException)
                {
                    // The process ended between the WMI query and PID lookup.
                }
            }

            if (timer.Elapsed - lastProgress >= TimeSpan.FromSeconds(5))
            {
                progress?.Report(
                    $"Waiting for Minecraft Java process: {timer.Elapsed.TotalSeconds:0}s / {timeout.TotalSeconds:0}s. " +
                    "Prism may have forwarded the launch request to its existing window.");
                lastProgress = timer.Elapsed;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(750), cancellationToken);
        }

        throw new TimeoutException(
            $"Minecraft did not start within {timeout.TotalSeconds:0} seconds. Check the Prism instance, Java runtime, and game log.");
    }

    private sealed record JavaProcessDetails(
        int ProcessId,
        string Name,
        string CommandLine,
        string ExecutablePath);

    private static List<JavaProcessDetails> GetJavaProcessSnapshot()
    {
        var result = new List<JavaProcessDetails>();
        var query = new ObjectQuery(
            "SELECT ProcessId, Name, CommandLine, ExecutablePath FROM Win32_Process WHERE Name='java.exe' OR Name='javaw.exe'");
        var options = new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(5) };
        using var searcher = new ManagementObjectSearcher(
            new ManagementScope(@"\\.\root\cimv2"), query, options);
        using var processes = searcher.Get();

        foreach (ManagementObject item in processes)
        {
            using (item)
            {
                if (!uint.TryParse(
                    Convert.ToString(item["ProcessId"], CultureInfo.InvariantCulture),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var processId))
                    continue;

                result.Add(new JavaProcessDetails(
                    (int)processId,
                    item["Name"] as string ?? "",
                    item["CommandLine"] as string ?? "",
                    item["ExecutablePath"] as string ?? ""));
            }
        }

        return result;
    }

    private static bool IsKnownMinecraftProcess(JavaProcessDetails process, string managedJavaDirectory) =>
        IsMinecraftCommandLine(process.CommandLine) ||
        IsPathWithinDirectory(process.ExecutablePath, managedJavaDirectory);

    private static bool IsTargetInstanceCommandLine(string commandLine, string instanceDirectory)
    {
        var normalizedCommandLine = commandLine.Replace('/', (char)92);
        var normalizedInstancePath = Path.GetFullPath(instanceDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return normalizedCommandLine.Contains(normalizedInstancePath, StringComparison.OrdinalIgnoreCase) &&
               normalizedCommandLine.Contains("--gameDir", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPathWithinDirectory(string candidatePath, string directory)
    {
        if (string.IsNullOrWhiteSpace(candidatePath) || string.IsNullOrWhiteSpace(directory))
            return false;

        try
        {
            var fullCandidate = Path.GetFullPath(candidatePath);
            var fullDirectory = Path.GetFullPath(directory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                Path.DirectorySeparatorChar;
            return fullCandidate.StartsWith(fullDirectory, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static DateTime GetLastWriteTimeUtcOrMin(string path)
    {
        try
        {
            return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
        }
        catch
        {
            return DateTime.MinValue;
        }
    }

    private static bool IsGameLogUpdated(
        string latestLogPath,
        DateTime logWriteBeforeLaunchUtc,
        DateTimeOffset launchStartedUtc)
    {
        var lastWriteUtc = GetLastWriteTimeUtcOrMin(latestLogPath);
        return lastWriteUtc > logWriteBeforeLaunchUtc &&
               lastWriteUtc >= launchStartedUtc.UtcDateTime.AddSeconds(-3);
    }

    private static string SafeExitCode(Process process)
    {
        try { return process.ExitCode.ToString(CultureInfo.InvariantCulture); }
        catch { return "unavailable"; }
    }

    private static string TryReadLogTail(string path, int lineCount)
    {
        try
        {
            if (!File.Exists(path))
                return "";
            // Minecraft keeps latest.log open while running. Allow concurrent writers so diagnostics
            // can inspect a live log without treating the normal file lock as a benchmark failure.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var lines = reader.ReadToEnd().Split(new[] { Environment.NewLine, "\n" },
                StringSplitOptions.RemoveEmptyEntries);
            return string.Join(Environment.NewLine, lines.TakeLast(lineCount));
        }
        catch (Exception ex)
        {
            return $"Could not read game log: {ex.Message}";
        }
    }

    private static string TryGetJavaProcessDiagnostics(
        string targetInstanceDirectory,
        string managedJavaDirectory)
    {
        try
        {
            var lines = GetJavaProcessSnapshot().Select(process =>
            {
                var summary = process.CommandLine.Length > 900
                    ? process.CommandLine[..900] + "…"
                    : process.CommandLine;
                return $"PID {process.ProcessId} ({process.Name}): " +
                       $"minecraftArgs={IsMinecraftCommandLine(process.CommandLine)}, " +
                       $"targetInstanceArgs={IsTargetInstanceCommandLine(process.CommandLine, targetInstanceDirectory)}, " +
                       $"managedJava={IsPathWithinDirectory(process.ExecutablePath, managedJavaDirectory)}; " +
                       $"exe={process.ExecutablePath}; cmd={summary}";
            }).Take(8).ToArray();

            return lines.Length == 0
                ? "No java.exe/javaw.exe processes were visible to WMI."
                : string.Join(Environment.NewLine, lines);
        }
        catch (Exception ex)
        {
            return $"WMI diagnostic query failed: {ex.Message}";
        }
    }

    private static HashSet<int> GetMinecraftProcessIds(string managedJavaDirectory) =>
        GetJavaProcessSnapshot()
            .Where(process => IsKnownMinecraftProcess(process, managedJavaDirectory))
            .Select(process => process.ProcessId)
            .ToHashSet();

    private static bool IsMinecraftCommandLine(string commandLine)
    {
        // Do not require --gameDir: Prism and newer game versions may pass the game directory
        // through their working directory or a launcher-specific argument arrangement.
        return
            commandLine.Contains("net.minecraft.client.main.Main", StringComparison.OrdinalIgnoreCase) ||
            commandLine.Contains("net.fabricmc.loader.impl.launch.knot.KnotClient", StringComparison.OrdinalIgnoreCase) ||
            commandLine.Contains("KnotClient", StringComparison.OrdinalIgnoreCase) ||
            commandLine.Contains("org.quiltmc.loader.impl.launch.knot.KnotClient", StringComparison.OrdinalIgnoreCase) ||
            commandLine.Contains("org.multimc.EntryPoint", StringComparison.OrdinalIgnoreCase) ||
            commandLine.Contains("net.minecraftforge.bootstrap.BootstrapLauncher", StringComparison.OrdinalIgnoreCase) ||
            commandLine.Contains("cpw.mods.bootstraplauncher.BootstrapLauncher", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class BenchmarkSafetyStopException : Exception
    {
        public BenchmarkSafetyStopException(string message) : base(message) { }
    }

    private static async Task<bool> RequestGracefulCloseAsync(Process process)
    {
        try
        {
            process.Refresh();
            if (process.HasExited)
                return true;

            _ = process.CloseMainWindow();
            var timer = Stopwatch.StartNew();
            while (timer.Elapsed < GracefulCloseTimeout)
            {
                await Task.Delay(300);
                process.Refresh();
                if (process.HasExited)
                    return true;
            }

            return false;
        }
        catch
        {
            return false;
        }
    }
}
