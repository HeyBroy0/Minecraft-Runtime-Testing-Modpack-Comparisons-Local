using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using MCBench.Models;

namespace MCBench.Services;

/// <summary>
/// Supplemental action adapter for the integrated-server tick counter companion mod.
/// It deliberately does not own a runtime target or Minecraft process; it composes with
/// PrismFabricClientRuntimeAdapter through IRuntimeExtensionSession.
/// </summary>
public sealed class FabricGameTickWaitActionAdapter : IRuntimeActionAdapter
{
    public const string HostIntegrationId = AdapterPackageRegistry.PrismFabricGameTickHostIntegrationId;
    public const string ExtensionId = "game-ticks";
    public const string CompanionJarFileName = "fabric-game-tick-wait.jar";
    public const string ExtensionModId = "mcbench_game_tick_adapter";
    public const string ExtensionVersion = "0.1.0";

    public string Id => "fabric-game-tick-wait";
    public string Version { get; }
    public IReadOnlyCollection<string> RuntimeTargets { get; } = ["prism-fabric-client"];
    public IReadOnlyCollection<string> SupportedActions { get; } = ["wait-game-ticks"];

    public FabricGameTickWaitActionAdapter(InstalledAdapterPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        if (package.Manifest.Id != "fabric-game-tick-wait" ||
            package.Manifest.HostIntegrationId != HostIntegrationId ||
            package.Manifest.Version != ExtensionVersion ||
            package.Manifest.Artifact is null ||
            package.Manifest.Artifact.Kind != "fabric-mod" ||
            !package.ArtifactVerified ||
            !package.HostIntegrationAvailable)
        {
            throw new InvalidOperationException(
                "The installed Adapter Package is not the verified Fabric Game Tick Wait extension v0.1.0.");
        }

        Version = package.Manifest.Version;
    }

    public async Task<ProcedureActionResult> ExecuteAsync(
        ProcedureAction action,
        ProcedureActionExecutionContext context,
        IBenchmarkRuntimeSession runtimeSession,
        CancellationToken cancellationToken)
    {
        if (action.Action != "wait-game-ticks")
            throw new NotSupportedException($"The game-tick adapter cannot execute '{action.Action}'.");
        if (action.Ticks is not int requestedTicks || requestedTicks is < 1 or > 72000)
            throw new InvalidDataException("wait-game-ticks requires ticks between 1 and 72000.");
        if (runtimeSession is not IRuntimeExtensionSession extensionSession)
            throw new InvalidOperationException(
                "The selected runtime session does not expose authenticated extension channels.");

        var timeoutSeconds = action.TimeoutSeconds ??
            Math.Clamp((int)Math.Ceiling(requestedTicks / 20d * 10d), 30, 600);
        var timer = Stopwatch.StartNew();

        var initial = await ReadTickSnapshotAsync(extensionSession, cancellationToken);
        if (!initial.GetProperty("serverRunning").GetBoolean())
            throw new InvalidOperationException(
                "No integrated single-player server is running; open the target world before waiting for game ticks.");
        var initialTick = ReadTickCount(initial);
        var targetTick = checked(initialTick + requestedTicks);

        long observedTick = initialTick;
        while (timer.Elapsed < TimeSpan.FromSeconds(timeoutSeconds))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = await ReadTickSnapshotAsync(extensionSession, cancellationToken);
            if (!snapshot.GetProperty("serverRunning").GetBoolean())
                throw new InvalidOperationException(
                    "The integrated server stopped while waiting for game ticks.");
            var currentTick = ReadTickCount(snapshot);
            if (currentTick < observedTick || currentTick < initialTick)
                throw new InvalidDataException(
                    "The integrated-server tick counter moved backwards or reset during a wait action.");

            observedTick = currentTick;
            if (currentTick >= targetTick)
            {
                return new ProcedureActionResult(
                    action.Id,
                    true,
                    true,
                    "game-tick-wait-complete",
                    $"Waited for at least {requestedTicks} integrated-server game ticks.",
                    [
                        new AdapterMetric("game_ticks.requested", requestedTicks, "ticks"),
                        new AdapterMetric("game_ticks.start", initialTick, "ticks"),
                        new AdapterMetric("game_ticks.target", targetTick, "ticks"),
                        new AdapterMetric("game_ticks.end", currentTick, "ticks"),
                        new AdapterMetric("game_ticks.observed_delta", currentTick - initialTick, "ticks"),
                        new AdapterMetric("game_tick_wait.elapsed_ms", timer.Elapsed.TotalMilliseconds, "ms")
                    ],
                    []);
            }

            await Task.Delay(TimeSpan.FromMilliseconds(10), cancellationToken);
        }

        throw new TimeoutException(
            $"Integrated server advanced {observedTick - initialTick} of the requested {requestedTicks} game ticks within {timeoutSeconds} seconds.");
    }

    private static async Task<JsonElement> ReadTickSnapshotAsync(
        IRuntimeExtensionSession session,
        CancellationToken cancellationToken)
    {
        var snapshot = await session.SendExtensionRequestAsync(
            ExtensionId, HttpMethod.Get, "/v1/ticks", null, cancellationToken);

        if (!snapshot.TryGetProperty("serverRunning", out var running) ||
            running.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidDataException("The game-tick extension omitted serverRunning.");
        if (!snapshot.TryGetProperty("tickCount", out var count) || !count.TryGetInt64(out _))
            throw new InvalidDataException("The game-tick extension returned an invalid tickCount.");
        return snapshot;
    }

    private static long ReadTickCount(JsonElement snapshot) =>
        snapshot.GetProperty("tickCount").GetInt64();
}
