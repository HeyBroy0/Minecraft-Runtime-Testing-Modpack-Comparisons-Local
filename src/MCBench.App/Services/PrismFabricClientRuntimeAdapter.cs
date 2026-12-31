using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MCBench.Models;

namespace MCBench.Services;

/// <summary>
/// Reviewed host integration for the bundled MC 26.3 Fabric Control Bridge.
/// It owns Prism launch and communicates only with the run-scoped loopback bridge endpoint.
/// </summary>
public sealed class PrismFabricClientRuntimeAdapter : IBenchmarkRuntimeAdapter
{
    public const string HostIntegrationId = "mcbench.prism-fabric-client-control";
    public const string RuntimeTarget = "prism-fabric-client";
    private const string BridgeModId = "mcbench_control_bridge";
    public const string BridgeVersion = "0.2.0";
    private const string BridgeConfigRelativePath = "config/mcbench-control/bridge.json";
    private const string GameTickConfigRelativePath = "config/mcbench-control/game-ticks.json";
    private const string ManagedInstanceMarker = "mcbench-managed.json";
    private const string FixtureMarker = ".mcbench-fixture.json";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly PortablePaths _paths;
    private readonly PrismService _prism;
    private readonly InstalledAdapterPackage _package;
    private readonly string _bridgeJarPath;
    private readonly string _bridgeJarSha256;
    private readonly Dictionary<string, PreparedBridgeSession> _prepared = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public string Id => "prism-fabric-client-control";
    public string Version => BridgeVersion;
    public IReadOnlyCollection<string> RuntimeTargets { get; } = [RuntimeTarget];
    public IReadOnlyCollection<string> SupportedActions { get; } =
    [
        "wait-client-ready",
        "open-singleplayer-world",
        "wait-elapsed",
        "verify-world-fixture",
        "assert-block",
        "position-player-for-block",
        "interact-block"
    ];

    public PrismFabricClientRuntimeAdapter(
        PortablePaths paths,
        PrismService prism,
        InstalledAdapterPackage package)
    {
        _paths = paths;
        _prism = prism;
        _package = package;

        var artifact = package.Manifest.Artifact
            ?? throw new InvalidOperationException("The installed Control Bridge Adapter Package does not declare a Fabric JAR.");
        if (package.Manifest.HostIntegrationId != HostIntegrationId ||
            package.Manifest.HostApiVersion != "mcbench-adapter-host/v1" ||
            !package.ArtifactVerified ||
            artifact.Kind != "fabric-mod")
            throw new InvalidOperationException("The installed Adapter Package does not match the reviewed Prism/Fabric Control Bridge integration.");
        if (package.Manifest.Version != BridgeVersion)
            throw new InvalidOperationException($"The Control Bridge adapter package version '{package.Manifest.Version}' is not compatible with this app's required bridge version '{BridgeVersion}'.");

        _bridgeJarPath = Path.GetFullPath(Path.Combine(
            package.InstallDirectory,
            artifact.File.Replace('/', Path.DirectorySeparatorChar)));
        if (!File.Exists(_bridgeJarPath))
            throw new FileNotFoundException("The installed Control Bridge JAR is missing.", _bridgeJarPath);
        _bridgeJarSha256 = HashFile(_bridgeJarPath);
        if (!string.Equals(_bridgeJarSha256, artifact.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The installed Control Bridge JAR failed its SHA-256 integrity check.");
    }

    public Task PrepareAsync(
        RuntimeAdapterStartContext context,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var execution = context.Execution;
        if (!string.Equals(execution.Candidate.Runtime, RuntimeTarget, StringComparison.Ordinal))
            throw new NotSupportedException($"Runtime '{execution.Candidate.Runtime}' is not supported by {Id}.");
        if (execution.Plan.Target.MinecraftVersion != "26.3" || execution.Plan.Target.JavaMajor != 25)
            throw new InvalidOperationException("The Control Bridge currently requires Minecraft 26.3 and Java 25.");
        if (string.IsNullOrWhiteSpace(execution.Candidate.PrismInstanceId) ||
            !_prism.TryGetInstanceDirectory(execution.Candidate.PrismInstanceId, out var instanceDirectory))
            throw new DirectoryNotFoundException($"Candidate '{execution.Candidate.Id}' does not have a valid Prism instance ID.");

        var instanceRoot = instanceDirectory!;
        VerifyManagedInstance(instanceRoot, execution.Candidate.PrismInstanceId);
        ProcedureFixtureExecutionSource? fixture = null;
        var fixtureId = execution.Workload.FixtureId;
        if (!string.IsNullOrWhiteSpace(fixtureId) &&
            !execution.Fixtures.TryGetValue(fixtureId, out fixture))
            throw new InvalidDataException($"Fixture '{fixtureId}' was not resolved from the installed Procedure.");

        if (fixture is not null)
            VerifyFixtureArchive(fixture);

        var worldName = fixture?.WorldFolderName ??
            execution.Workload.Actions.FirstOrDefault(action => action.Action == "open-singleplayer-world")?.WorldName;
        if (!IsSafeWorldName(worldName ?? ""))
            throw new InvalidDataException("The workload must declare a safe worldName or a fixture with worldFolderName.");

        var minecraftDirectory = Path.Combine(instanceRoot, "minecraft");
        var modsDirectory = Path.Combine(minecraftDirectory, "mods");
        var savesDirectory = Path.Combine(minecraftDirectory, "saves");
        Directory.CreateDirectory(modsDirectory);
        Directory.CreateDirectory(savesDirectory);

        VerifyBridgeJarInstalled(modsDirectory);
        if (execution.Workload.Actions.Any(action => action.Action == "wait-game-ticks"))
        {
            var tickAdapterJar = Path.Combine(
                modsDirectory, FabricGameTickWaitActionAdapter.CompanionJarFileName);
            if (!File.Exists(tickAdapterJar) || new FileInfo(tickAdapterJar).Length <= 0)
                throw new InvalidOperationException(
                    $"Procedure '{execution.Workload.Id}' requires the supplemental Fabric Game Tick Wait adapter. " +
                    "Use Verify assigned Prism candidates to install and verify its JAR before running this plan.");
        }

        if (fixture is not null)
        {
            RestoreManagedWorldFixture(fixture, savesDirectory, worldName!);
        }
        else
        {
            // A Procedure may extend an already provisioned world without duplicating its fixture ZIP.
            // In this mode the named save must already exist in this MCBench-managed instance.
            var existingSave = Path.Combine(savesDirectory, worldName!);
            if (!Directory.Exists(existingSave) || !File.Exists(Path.Combine(existingSave, "level.dat")))
                throw new DirectoryNotFoundException(
                    $"Procedure '{execution.Workload.Id}' references existing save '{worldName}', but it is not present in the selected managed Prism instance.");
        }

        var bridgeConfigPath = Path.Combine(minecraftDirectory, BridgeConfigRelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(bridgeConfigPath)!);
        CheckPreviousBridgeSession(bridgeConfigPath);

        var sessionId = $"{Sanitize(execution.RunId)}-{execution.Schedule.Ordinal:D5}-{Guid.NewGuid():N}";
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var sessionDirectory = Path.Combine(_paths.CacheDirectory, "BridgeSessions", sessionId);
        Directory.CreateDirectory(sessionDirectory);
        var stateFile = Path.Combine(sessionDirectory, "bridge-state.json");
        var tickConfigPath = Path.Combine(minecraftDirectory, GameTickConfigRelativePath);
        var tickStateFile = Path.Combine(sessionDirectory, "game-ticks-state.json");
        var config = new BridgeConfig(sessionId, token, stateFile);
        var tickConfig = new BridgeConfig(sessionId, token, tickStateFile);
        WriteJsonAtomically(bridgeConfigPath, config);
        // The optional game-tick companion stays inert if its JAR is not installed.
        WriteJsonAtomically(tickConfigPath, tickConfig);

        var key = ExecutionKey(execution);
        lock (_gate)
        {
            _prepared[key] = new PreparedBridgeSession(
                execution.Candidate.PrismInstanceId,
                instanceRoot,
                minecraftDirectory,
                bridgeConfigPath,
                stateFile,
                tickConfigPath,
                tickStateFile,
                sessionDirectory,
                sessionId,
                token,
                worldName!,
                fixture?.Id ?? "",
                fixture?.Sha256 ?? "");
        }

        execution.Progress?.Report(fixture is null
            ? $"Prepared managed Prism instance '{execution.Candidate.PrismInstanceId}' and reused existing save '{worldName}'."
            : $"Prepared managed Prism instance '{execution.Candidate.PrismInstanceId}', verified fixture '{fixture.Id}', and staged the Control Bridge session.");
        return Task.CompletedTask;
    }

    public async Task<IBenchmarkRuntimeSession> StartAsync(
        RuntimeAdapterStartContext context,
        CancellationToken cancellationToken)
    {
        var execution = context.Execution;
        PreparedBridgeSession prepared;
        var key = ExecutionKey(execution);
        lock (_gate)
        {
            if (!_prepared.TryGetValue(key, out prepared!))
                throw new InvalidOperationException("The Prism/Fabric runtime was not prepared before launch.");
        }

        // The selected launcher path is persisted in app settings by the Locate Prism control.
        var settings = new SettingsStore(_paths.SettingsPath).Load();
        if (string.IsNullOrWhiteSpace(settings.PrismExecutable) || !File.Exists(settings.PrismExecutable))
            throw new FileNotFoundException("Configure a valid PrismLauncher.exe before running this Import Plan.", settings.PrismExecutable);

        Process? prismProcess = null;
        Process? gameProcess = null;
        HttpClient? http = null;
        try
        {
            prismProcess = _prism.Launch(settings.PrismExecutable, prepared.InstanceId);
            var state = await WaitForBridgeStateAsync(prepared.StateFile, prepared.SessionId, cancellationToken);
            gameProcess = Process.GetProcessById(state.ProcessId);
            http = CreateBridgeClient(state.Port, prepared.Token);

            var readyTimeout = execution.Workload.Actions
                .FirstOrDefault(action => action.Action == "wait-client-ready")?.TimeoutSeconds ?? 120;
            await WaitForBridgeReadyAsync(http, prepared.SessionId, TimeSpan.FromSeconds(readyTimeout), cancellationToken);

            execution.Progress?.Report($"Prism launched instance '{prepared.InstanceId}'; Control Bridge attached to Minecraft PID {state.ProcessId}.");
            return new PrismFabricClientRuntimeSession(
                this, execution, prepared, prismProcess, gameProcess, http);
        }
        catch
        {
            if (http is not null)
                http.Dispose();
            if (gameProcess is not null)
            {
                try { gameProcess.Dispose(); } catch { }
            }
            if (prismProcess is not null)
            {
                // Prism is left running; it is never force-terminated by MCBench.
                try { prismProcess.Dispose(); } catch { }
            }
            throw;
        }
    }

    private async Task<ProcedureActionResult> ExecuteActionAsync(
        ProcedureAction action,
        ProcedureActionExecutionContext context,
        PreparedBridgeSession prepared,
        HttpClient http,
        CancellationToken cancellationToken)
    {
        var timer = Stopwatch.StartNew();
        switch (action.Action)
        {
            case "wait-client-ready":
            {
                var status = await GetStatusAsync(http, cancellationToken);
                if (!status.GetProperty("clientStarted").GetBoolean())
                    throw new InvalidOperationException("Minecraft client has not reached its started lifecycle state.");
                return Completed(action, "client-ready", timer.Elapsed, [
                    new AdapterMetric("bridge.protocol", 1, "mcbench-control/v1")
                ]);
            }
            case "open-singleplayer-world":
            {
                var worldName = action.WorldName ?? prepared.WorldName;
                await PostJsonAsync(http, "/v1/open-world", new { worldName }, cancellationToken);
                await WaitForWorldAsync(http, prepared.SessionId, worldName,
                    TimeSpan.FromSeconds(action.TimeoutSeconds ?? 120), cancellationToken);
                return Completed(action, "world-opened", timer.Elapsed, []);
            }
            case "verify-world-fixture":
            {
                var fixtureId = action.FixtureId ?? context.Workload.FixtureId
                    ?? throw new InvalidDataException("verify-world-fixture requires fixtureId.");
                var fixture = context.Fixtures[fixtureId];
                var worldDirectory = Path.Combine(
                    prepared.MinecraftDirectory, "saves", fixture.WorldFolderName ?? prepared.WorldName);
                var markerPath = Path.Combine(worldDirectory, FixtureMarker);
                if (!File.Exists(markerPath))
                    throw new InvalidDataException("The staged world does not contain its MCBench fixture marker.");
                var marker = JsonDocument.Parse(await File.ReadAllTextAsync(markerPath, cancellationToken));
                using (marker)
                {
                    if (marker.RootElement.GetProperty("fixtureId").GetString() != fixture.Id ||
                        !string.Equals(marker.RootElement.GetProperty("sha256").GetString(), fixture.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("The active world fixture marker does not match the selected Procedure fixture.");
                }
                var status = await GetStatusAsync(http, cancellationToken);
                if (!status.GetProperty("inWorld").GetBoolean() ||
                    !string.Equals(status.GetProperty("worldName").GetString(), prepared.WorldName, StringComparison.Ordinal))
                    throw new InvalidOperationException("Minecraft reports a different active single-player world than the selected fixture.");
                return Completed(action, "fixture-verified", timer.Elapsed, []);
            }
            case "wait-elapsed":
            {
                var duration = action.DurationSeconds
                    ?? throw new InvalidDataException("wait-elapsed requires durationSeconds.");
                await Task.Delay(TimeSpan.FromSeconds(duration), cancellationToken);
                return Completed(action, "elapsed-wait-complete", timer.Elapsed, [
                    new AdapterMetric("elapsed_wait_seconds", timer.Elapsed.TotalSeconds, "s")
                ]);
            }
            case "assert-block":
            {
                if (action.TimeoutSeconds is int timeoutSeconds)
                {
                    await WaitForBlockStateAsync(
                        http,
                        action,
                        action.ExpectedState ?? "",
                        TimeSpan.FromSeconds(timeoutSeconds),
                        cancellationToken);
                }
                else
                {
                    var state = await ReadBlockAsync(http, action, cancellationToken);
                    VerifyBlockState(state, action.ExpectedBlock, action.ExpectedState);
                }
                return Completed(action, "block-state-verified", timer.Elapsed, []);
            }
            case "position-player-for-block":
            {
                var result = await PostJsonAsync(http, "/v1/player/position-for-block",
                    new { x = action.X, y = action.Y, z = action.Z, expectedBlock = action.ExpectedBlock }, cancellationToken);
                if (!result.TryGetProperty("positioned", out var positioned) || !positioned.GetBoolean())
                    throw new InvalidOperationException("Control Bridge could not position the player within normal interaction reach.");
                return Completed(action, "player-positioned", timer.Elapsed, [
                    new AdapterMetric("player_block_distance", result.GetProperty("distance").GetDouble(), "blocks")
                ]);
            }
            case "interact-block":
            {
                var result = await PostJsonAsync(http, "/v1/block/interact", new
                {
                    x = action.X, y = action.Y, z = action.Z,
                    expectedBlock = action.ExpectedBlock,
                    expectedState = action.ExpectedState,
                    face = action.Face ?? "up"
                }, cancellationToken);
                if (!result.TryGetProperty("accepted", out var accepted) || !accepted.GetBoolean())
                    throw new InvalidOperationException("Minecraft did not accept the normal client block-interaction request.");
                if (!string.IsNullOrWhiteSpace(action.ResultingState))
                    await WaitForBlockStateAsync(http, action, action.ResultingState, TimeSpan.FromSeconds(5), cancellationToken);
                return Completed(action, "block-interaction-and-result-verified", timer.Elapsed, [
                    new AdapterMetric("interaction.accepted", 1, "bool")
                ]);
            }
            default:
                throw new NotSupportedException($"The Prism/Fabric Control Bridge does not implement action '{action.Action}'.");
        }
    }

    private async Task<AdapterStopResult> StopSessionAsync(
        HttpClient http,
        Process gameProcess,
        PreparedBridgeSession prepared,
        CancellationToken cancellationToken)
    {
        string? message = null;
        try
        {
            await PostJsonAsync(http, "/v1/close", new { }, cancellationToken);
        }
        catch (Exception ex)
        {
            message = $"Control Bridge graceful-close request failed: {ex.Message}";
        }

        var timeout = Stopwatch.StartNew();
        while (timeout.Elapsed < TimeSpan.FromSeconds(15))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                gameProcess.Refresh();
                if (gameProcess.HasExited)
                {
                    TryDeleteFile(prepared.BridgeConfigPath);
                    TryDeleteFile(prepared.StateFile);
                    TryDeleteFile(prepared.TickConfigPath);
                    TryDeleteFile(prepared.TickStateFile);
                    return new AdapterStopResult(true, message);
                }
            }
            catch (InvalidOperationException)
            {
                TryDeleteFile(prepared.BridgeConfigPath);
                TryDeleteFile(prepared.StateFile);
                TryDeleteFile(prepared.TickConfigPath);
                TryDeleteFile(prepared.TickStateFile);
                return new AdapterStopResult(true, message);
            }
            await Task.Delay(250, cancellationToken);
        }

        return new AdapterStopResult(false,
            message ?? "Minecraft did not exit within 15 seconds after the normal client close request. No force-termination was attempted.");
    }

    private static async Task WaitForBridgeReadyAsync(
        HttpClient http,
        string sessionId,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var timer = Stopwatch.StartNew();
        Exception? lastError = null;
        while (timer.Elapsed < timeout)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var status = await GetStatusAsync(http, cancellationToken);
                if (status.GetProperty("sessionId").GetString() != sessionId)
                    throw new InvalidDataException("A different Control Bridge session responded on the configured port.");
                if (status.GetProperty("clientStarted").GetBoolean())
                    return;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                lastError = ex;
            }
            await Task.Delay(250, cancellationToken);
        }
        throw new TimeoutException("MCBench Control Bridge did not report readiness before the configured client startup timeout." +
            (lastError is null ? "" : $" Last bridge error: {lastError.Message}"));
    }

    private static async Task WaitForWorldAsync(
        HttpClient http,
        string sessionId,
        string worldName,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < timeout)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var status = await GetStatusAsync(http, cancellationToken);
            if (status.GetProperty("sessionId").GetString() != sessionId)
                throw new InvalidDataException("Control Bridge session ID changed while opening the world.");
            if (status.TryGetProperty("openFailure", out var error) && error.ValueKind == JsonValueKind.String)
                throw new InvalidOperationException(error.GetString());
            if (status.GetProperty("inWorld").GetBoolean() &&
                string.Equals(status.GetProperty("worldName").GetString(), worldName, StringComparison.Ordinal))
                return;
            await Task.Delay(250, cancellationToken);
        }
        throw new TimeoutException($"Minecraft did not finish opening single-player save '{worldName}' within {timeout.TotalSeconds:0} seconds.");
    }

    private static async Task<JsonElement> GetStatusAsync(HttpClient client, CancellationToken token) =>
        await SendJsonAsync(client, HttpMethod.Get, "/v1/status", null, token);

    private static async Task<JsonElement> ReadBlockAsync(HttpClient client, ProcedureAction action, CancellationToken token)
    {
        var query = $"?x={action.X}&y={action.Y}&z={action.Z}";
        return await SendJsonAsync(client, HttpMethod.Get, "/v1/block" + query, null, token);
    }

    private static async Task<JsonElement> PostJsonAsync(
        HttpClient client, string path, object body, CancellationToken token) =>
        await SendJsonAsync(client, HttpMethod.Post, path, JsonSerializer.Serialize(body, JsonOptions), token);

    private static async Task<JsonElement> SendJsonAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        string? json,
        CancellationToken token)
    {
        using var request = new HttpRequestMessage(method, path);
        if (json is not null)
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, token);
        var text = await response.Content.ReadAsStringAsync(token);
        JsonDocument document;
        try { document = JsonDocument.Parse(text); }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Control Bridge returned invalid JSON ({(int)response.StatusCode}).", ex);
        }
        using (document)
        {
            if (!response.IsSuccessStatusCode)
            {
                var error = document.RootElement.TryGetProperty("error", out var value)
                    ? value.GetString()
                    : $"HTTP {(int)response.StatusCode}";
                throw new InvalidOperationException($"Control Bridge rejected '{path}': {error}");
            }
            return document.RootElement.Clone();
        }
    }

    private static async Task WaitForBlockStateAsync(
        HttpClient client,
        ProcedureAction action,
        string expectedState,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var timer = Stopwatch.StartNew();
        Exception? lastMismatch = null;
        while (timer.Elapsed < timeout)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var state = await ReadBlockAsync(client, action, cancellationToken);
                VerifyBlockState(state, action.ExpectedBlock, expectedState);
                return;
            }
            catch (InvalidOperationException exception)
            {
                lastMismatch = exception;
            }
            await Task.Delay(100, cancellationToken);
        }

        throw new TimeoutException(
            $"Minecraft did not report expected block '{action.ExpectedBlock}' with state '{expectedState}' within {timeout.TotalSeconds:0.#} seconds." +
            (lastMismatch is null ? "" : $" Last observation: {lastMismatch.Message}"));
    }

    private static void VerifyBlockState(JsonElement actual, string? expectedBlock, string? expectedState)
    {
        if (string.IsNullOrWhiteSpace(expectedBlock) ||
            !actual.TryGetProperty("block", out var block) ||
            !string.Equals(block.GetString(), expectedBlock, StringComparison.Ordinal))
            throw new InvalidOperationException($"Expected block '{expectedBlock}', found '{(actual.TryGetProperty("block", out block) ? block.GetString() : "unknown")}'.");
        if (string.IsNullOrWhiteSpace(expectedState))
            return;
        if (!actual.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Control Bridge omitted block properties.");
        foreach (var part in expectedState.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pair = part.Split('=', 2);
            if (pair.Length != 2 || !properties.TryGetProperty(pair[0], out var value) ||
                !string.Equals(value.GetString(), pair[1], StringComparison.Ordinal))
                throw new InvalidOperationException($"Block at ({actual.GetProperty("x")},{actual.GetProperty("y")},{actual.GetProperty("z")}) does not satisfy state '{part}'.");
        }
    }

    private static HttpClient CreateBridgeClient(int port, string token)
    {
        var client = new HttpClient
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}/"),
            Timeout = TimeSpan.FromSeconds(20)
        };
        client.DefaultRequestHeaders.Add("X-MCBench-Token", token);
        return client;
    }

    private static async Task<BridgeReadyState> WaitForBridgeStateAsync(
        string stateFile,
        string sessionId,
        CancellationToken cancellationToken)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(180))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(stateFile))
            {
                try
                {
                    using var document = JsonDocument.Parse(await File.ReadAllTextAsync(stateFile, cancellationToken));
                    var root = document.RootElement;
                    if (root.GetProperty("sessionId").GetString() != sessionId)
                        throw new InvalidDataException("Bridge state file has a stale session ID.");
                    if (root.GetProperty("bridgeId").GetString() != "mcbench_control_bridge" ||
                        root.GetProperty("bridgeVersion").GetString() != BridgeVersion)
                        throw new InvalidDataException("Installed in-game Control Bridge has an incompatible identity or version.");
                    var port = root.GetProperty("port").GetInt32();
                    var processId = root.GetProperty("processId").GetInt32();
                    if (port is < 1 or > 65535 || processId <= 0)
                        throw new InvalidDataException("Control Bridge state file contains invalid port/process values.");
                    return new BridgeReadyState(port, processId);
                }
                catch (JsonException)
                {
                    // State file may be in the middle of an atomic replace on unusual filesystems.
                }
            }
            await Task.Delay(250, cancellationToken);
        }
        throw new TimeoutException("Minecraft started through Prism, but the in-game Control Bridge did not publish its run-scoped ready file within 180 seconds.");
    }

    private static async Task<BridgeReadyState> WaitForGameTickBridgeStateAsync(
        string stateFile,
        string sessionId,
        CancellationToken cancellationToken)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(180))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(stateFile))
            {
                try
                {
                    using var document = JsonDocument.Parse(await File.ReadAllTextAsync(stateFile, cancellationToken));
                    var root = document.RootElement;
                    if (root.GetProperty("sessionId").GetString() != sessionId)
                        throw new InvalidDataException("Game-tick extension state has a stale session ID.");
                    if (root.GetProperty("adapterId").GetString() != FabricGameTickWaitActionAdapter.ExtensionModId ||
                        root.GetProperty("adapterVersion").GetString() != FabricGameTickWaitActionAdapter.ExtensionVersion)
                        throw new InvalidDataException("The installed game-tick companion has an incompatible identity or version.");
                    var port = root.GetProperty("port").GetInt32();
                    var processId = root.GetProperty("processId").GetInt32();
                    if (port is < 1 or > 65535 || processId <= 0)
                        throw new InvalidDataException("Game-tick extension state contains invalid port/process values.");
                    return new BridgeReadyState(port, processId);
                }
                catch (JsonException)
                {
                    // State file can be observed during its initial atomic write.
                }
            }
            await Task.Delay(100, cancellationToken);
        }

        throw new TimeoutException(
            "The separately installed game-tick companion did not publish its run-scoped endpoint within 180 seconds. Verify that the add-on adapter JAR was installed during Prism provisioning.");
    }

    private static void VerifyManagedInstance(string instanceRoot, string instanceId)
    {
        var markerPath = Path.Combine(instanceRoot, ManagedInstanceMarker);
        if (!File.Exists(markerPath))
            throw new InvalidOperationException(
                $"Prism instance '{instanceId}' is not marked as an MCBench-managed instance. Provision a fresh candidate through MCBench before allowing it to install the Control Bridge.");
        using var marker = JsonDocument.Parse(File.ReadAllText(markerPath));
        if (!marker.RootElement.TryGetProperty("instanceId", out var id) ||
            !string.Equals(id.GetString(), instanceId, StringComparison.Ordinal))
            throw new InvalidDataException($"The MCBench ownership marker for Prism instance '{instanceId}' is invalid.");
    }

    private static void VerifyFixtureArchive(ProcedureFixtureExecutionSource fixture)
    {
        if (!File.Exists(fixture.FilePath))
            throw new FileNotFoundException($"Installed fixture '{fixture.Id}' is missing.", fixture.FilePath);
        if (!string.Equals(HashFile(fixture.FilePath), fixture.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Fixture '{fixture.Id}' failed SHA-256 verification before launch.");
    }

    private void VerifyBridgeJarInstalled(string modsDirectory)
    {
        var declaredFileName = Path.GetFileName(_package.Manifest.Artifact!.File);
        var bridgePath = Path.Combine(modsDirectory, declaredFileName);
        if (!File.Exists(bridgePath))
            throw new FileNotFoundException("The selected Prism instance does not contain the declared Control Bridge JAR.", bridgePath);
        if (!string.Equals(HashFile(bridgePath), _bridgeJarSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The Control Bridge JAR in the Prism instance does not match the verified Adapter Package artifact.");
    }

    private static void RestoreManagedWorldFixture(
        ProcedureFixtureExecutionSource fixture,
        string savesDirectory,
        string worldName)
    {
        var destination = Path.Combine(savesDirectory, worldName);
        var root = Path.GetFullPath(savesDirectory) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(destination).StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Fixture world path escaped the candidate saves directory.");

        if (Directory.Exists(destination))
        {
            var marker = Path.Combine(destination, FixtureMarker);
            if (!File.Exists(marker))
                throw new IOException($"A world named '{worldName}' already exists in the candidate instance and is not marked as an MCBench fixture copy. It will not be overwritten.");
            using var doc = JsonDocument.Parse(File.ReadAllText(marker));
            if (doc.RootElement.GetProperty("fixtureId").GetString() != fixture.Id ||
                !string.Equals(doc.RootElement.GetProperty("sha256").GetString(), fixture.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"The existing '{worldName}' world folder is not the same managed fixture and will not be replaced.");
            Directory.Delete(destination, recursive: true);
        }
        else if (File.Exists(destination))
        {
            throw new IOException($"A non-directory item already exists at the fixture save path '{destination}'.");
        }

        var staging = Path.Combine(savesDirectory, $".mcbench-staging-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            using var archive = ZipFile.OpenRead(fixture.FilePath);
            if (archive.Entries.Count is < 1 or > 10000)
                throw new InvalidDataException("Fixture archive has an invalid number of entries.");
            long expanded = 0;
            foreach (var entry in archive.Entries)
            {
                var name = entry.FullName;
                var isDirectory = name.EndsWith("/", StringComparison.Ordinal);
                var normalizedName = isDirectory ? name[..^1] : name;
                if (string.IsNullOrWhiteSpace(normalizedName) || normalizedName.Contains('\\') ||
                    normalizedName.StartsWith("/", StringComparison.Ordinal) ||
                    normalizedName.Split('/').Any(part => part is "" or "." or "..") ||
                    (((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000))
                    throw new InvalidDataException($"Fixture contains an unsafe archive entry '{name}'.");
                expanded = checked(expanded + entry.Length);
                if (expanded > 1024L * 1024 * 1024)
                    throw new InvalidDataException("Fixture expands beyond the 1 GiB safety limit.");

                var target = Path.GetFullPath(Path.Combine(staging, normalizedName.Replace('/', Path.DirectorySeparatorChar)));
                var stagingRoot = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
                if (!target.StartsWith(stagingRoot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Fixture archive entry '{name}' escaped its staging folder.");

                if (isDirectory)
                {
                    Directory.CreateDirectory(target);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var input = entry.Open();
                using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                input.CopyTo(output);
            }

            var stagedWorld = Path.Combine(staging, worldName);
            if (!Directory.Exists(stagedWorld) || !File.Exists(Path.Combine(stagedWorld, "level.dat")))
                throw new InvalidDataException($"Fixture ZIP must contain exactly the declared world folder '{worldName}' with level.dat.");
            if (Directory.EnumerateFileSystemEntries(staging).Count() != 1)
                throw new InvalidDataException("Fixture ZIP must contain only its declared top-level world folder.");

            Directory.Move(stagedWorld, destination);
            var markerData = new { fixtureId = fixture.Id, sha256 = fixture.Sha256, owner = "MCBench" };
            WriteJsonAtomically(Path.Combine(destination, FixtureMarker), markerData);
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); } catch { }
        }
    }

    private static void CheckPreviousBridgeSession(string configPath)
    {
        if (!File.Exists(configPath))
            return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(configPath));
            if (doc.RootElement.TryGetProperty("stateFile", out var stateElement))
            {
                var stateFile = stateElement.GetString();
                if (!string.IsNullOrWhiteSpace(stateFile) && File.Exists(stateFile))
                {
                    using var state = JsonDocument.Parse(File.ReadAllText(stateFile));
                    if (state.RootElement.TryGetProperty("processId", out var pidElement) &&
                        pidElement.TryGetInt32(out var pid))
                    {
                        try
                        {
                            using var process = Process.GetProcessById(pid);
                            if (!process.HasExited)
                                throw new InvalidOperationException($"A previous MCBench-controlled Minecraft process (PID {pid}) is still running. Close it normally before retrying.");
                        }
                        catch (ArgumentException)
                        {
                            // Process already exited.
                        }
                    }
                }
            }
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch
        {
            // A stale or unreadable config file is replaced below; it never authenticates a new run.
        }
    }

    private static bool IsSafeWorldName(string value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length <= 100 &&
        value is not "." and not ".." &&
        !value.Contains('/') &&
        !value.Contains('\\');

    private static string Sanitize(string value) =>
        new string(value.Select(character =>
            char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.' ? character : '-').ToArray());

    private static string ExecutionKey(ProcedureActionExecutionContext context) =>
        $"{context.RunId}/{context.Schedule.Ordinal}/{context.Candidate.Id}";

    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static void WriteJsonAtomically(string path, object value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(value, JsonOptions), new UTF8Encoding(false));
        File.Move(temporary, path, overwrite: true);
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static ProcedureActionResult Completed(
        ProcedureAction action,
        string status,
        TimeSpan elapsed,
        IReadOnlyList<AdapterMetric> metrics) =>
        new(action.Id, true, true, status, null,
            metrics.Concat([new AdapterMetric("action.elapsed_ms", elapsed.TotalMilliseconds, "ms")]).ToArray(), []);

    private sealed record BridgeConfig(string SessionId, string Token, string StateFile);
    private sealed record BridgeReadyState(int Port, int ProcessId);

    private sealed record PreparedBridgeSession(
        string InstanceId,
        string InstanceRoot,
        string MinecraftDirectory,
        string BridgeConfigPath,
        string StateFile,
        string TickConfigPath,
        string TickStateFile,
        string SessionDirectory,
        string SessionId,
        string Token,
        string WorldName,
        string FixtureId,
        string FixtureSha256);

    private sealed class PrismFabricClientRuntimeSession(
        PrismFabricClientRuntimeAdapter owner,
        ProcedureActionExecutionContext execution,
        PreparedBridgeSession prepared,
        Process prismProcess,
        Process gameProcess,
        HttpClient http) : IBenchmarkRuntimeSession, IRuntimeExtensionSession
    {
        private bool _stopped;
        private HttpClient? _gameTickHttp;
        private readonly SemaphoreSlim _extensionGate = new(1, 1);
        public int? ProcessId => gameProcess.Id;

        public Task ResetBeforeExecutionAsync(
            ProcedureWorkload workload,
            ScheduledProcedureExecution schedule,
            ProcedureActionExecutionContext context,
            CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<ProcedureActionResult> ExecuteActionAsync(
            ProcedureAction action,
            ProcedureActionExecutionContext context,
            CancellationToken cancellationToken) =>
            owner.ExecuteActionAsync(action, context, prepared, http, cancellationToken);

        public async Task<JsonElement> SendExtensionRequestAsync(
            string extensionId,
            HttpMethod method,
            string relativePath,
            object? body,
            CancellationToken cancellationToken)
        {
            if (extensionId != FabricGameTickWaitActionAdapter.ExtensionId ||
                method != HttpMethod.Get ||
                relativePath != "/v1/ticks" ||
                body is not null)
            {
                throw new NotSupportedException(
                    $"Runtime session does not expose extension route '{extensionId}:{method}:{relativePath}'.");
            }

            if (_gameTickHttp is null)
            {
                await _extensionGate.WaitAsync(cancellationToken);
                try
                {
                    if (_gameTickHttp is null)
                    {
                        var state = await WaitForGameTickBridgeStateAsync(
                            prepared.TickStateFile, prepared.SessionId, cancellationToken);
                        if (state.ProcessId != gameProcess.Id)
                            throw new InvalidDataException(
                                "The game-tick companion endpoint belongs to a different Minecraft process than the active runtime session.");
                        _gameTickHttp = CreateBridgeClient(state.Port, prepared.Token);
                    }
                }
                finally
                {
                    _extensionGate.Release();
                }
            }

            return await SendJsonAsync(
                _gameTickHttp, method, relativePath, null, cancellationToken);
        }

        public async Task<AdapterStopResult> StopAsync(CancellationToken cancellationToken)
        {
            if (_stopped)
                return new AdapterStopResult(true, null);
            var result = await owner.StopSessionAsync(http, gameProcess, prepared, cancellationToken);
            _stopped = result.Graceful;
            return result;
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (!_stopped)
                    await StopAsync(new CancellationTokenSource(TimeSpan.FromSeconds(35)).Token);
            }
            catch { }
            http.Dispose();
            _gameTickHttp?.Dispose();
            _extensionGate.Dispose();
            gameProcess.Dispose();
            prismProcess.Dispose();
            lock (owner._gate)
            {
                owner._prepared.Remove(ExecutionKey(execution));
            }
        }
    }
}
