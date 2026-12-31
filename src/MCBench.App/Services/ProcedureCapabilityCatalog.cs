namespace MCBench.Services;

public sealed record ProcedureCapability(string Id, string Status, string Description);

/// <summary>
/// Describes host capabilities separately from imported procedure data. Importing a procedure
/// can select existing capabilities, but cannot add executable capability to MCBench.
/// </summary>
public static class ProcedureCapabilityCatalog
{
    private static readonly IReadOnlyDictionary<string, string> RuntimeCapabilities =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["prism-fabric-client"] = "runtime.prism-fabric-client",
            ["prism-fabric-server"] = "runtime.prism-fabric-server",
            ["horizon-client"] = "runtime.horizon-client",
            ["horizon-server"] = "runtime.horizon-server",
            ["calcite-server"] = "runtime.calcite-server"
        };

    private static readonly IReadOnlyDictionary<string, string> MeasurementProviderCapabilities =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["presentmon"] = "presentmon.capture",
            ["jfr"] = "jfr.capture",
            ["spark"] = "spark.collect",
            ["network-traffic"] = "network.packet.metrics"
        };

    private static readonly IReadOnlyDictionary<string, ProcedureCapability> Capabilities =
        new Dictionary<string, ProcedureCapability>(StringComparer.Ordinal)
        {
            ["runtime.prism-fabric-client"] = new("runtime.prism-fabric-client", "implemented", "Own the Prism/Fabric client lifecycle and expose typed in-game control actions."),
            ["runtime.prism-fabric-server"] = new("runtime.prism-fabric-server", "planned", "Own the Fabric dedicated-server lifecycle and expose typed workload control actions."),
            ["runtime.horizon-client"] = new("runtime.horizon-client", "planned", "Own the Horizon client lifecycle and benchmark control interface."),
            ["runtime.horizon-server"] = new("runtime.horizon-server", "planned", "Own the Horizon server lifecycle and benchmark control interface."),
            ["runtime.calcite-server"] = new("runtime.calcite-server", "planned", "Own the Calcite server lifecycle and benchmark control interface."),
            ["prism.instance.provision"] = new("prism.instance.provision", "implemented", "Provision and verify pinned Fabric instances through Prism."),
            ["minecraft.process.observe"] = new("minecraft.process.observe", "implemented", "Observe a Minecraft Java process and request a graceful close."),
            ["minecraft.client.lifecycle"] = new("minecraft.client.lifecycle", "implemented", "Start a selected client instance, detect world readiness, and close it gracefully."),
            ["minecraft.world.open"] = new("minecraft.world.open", "implemented", "Open a named single-player save through the Minecraft client world-opening flow."),
            ["minecraft.time.wait"] = new("minecraft.time.wait", "implemented", "Wait for a bounded elapsed real-time interval without converting it to game ticks."),
            ["minecraft.fixture.clone"] = new("minecraft.fixture.clone", "implemented", "Restore an immutable fixture into a fresh disposable world copy."),
            ["minecraft.fixture.verify"] = new("minecraft.fixture.verify", "implemented", "Verify fixture identity, initial state, and required loaded regions."),
            ["minecraft.fixture.restore"] = new("minecraft.fixture.restore", "planned", "Discard a working copy and restore the fixture baseline."),
            ["minecraft.block.interaction"] = new("minecraft.block.interaction", "implemented", "Perform a typed interaction with a verified block target."),
            ["minecraft.block.assert"] = new("minecraft.block.assert", "implemented", "Verify a block identity, state, or position."),
            ["minecraft.entity.assert"] = new("minecraft.entity.assert", "planned", "Verify an entity type and count."),
            ["minecraft.player.position"] = new("minecraft.player.position", "implemented", "Position the integrated-server player within verified normal block-interaction reach of a target."),
            ["minecraft.tick.control"] = new("minecraft.tick.control", "implemented", "Wait for a bounded number of integrated-server game ticks through the separately registered game-tick action adapter."),
            ["minecraft.camera.control"] = new("minecraft.camera.control", "planned", "Apply a named, reproducible camera preset or path."),
            ["minebench.suite"] = new("minebench.suite", "planned", "Run a pinned MineBench suite and import its structured results."),
            ["minebench.custom-suite"] = new("minebench.custom-suite", "planned", "Install and verify an approved custom MineBench suite companion."),
            ["presentmon.capture"] = new("presentmon.capture", "planned", "Capture and parse Windows frame-presentation telemetry."),
            ["jfr.capture"] = new("jfr.capture", "planned", "Manage a bounded Java Flight Recorder session."),
            ["spark.collect"] = new("spark.collect", "planned", "Collect compatible Spark tick-health and diagnostic results."),
            ["fabric.server.harness"] = new("fabric.server.harness", "planned", "Run a deterministic Fabric dedicated-server workload harness."),
            ["horizon.client.benchmark"] = new("horizon.client.benchmark", "planned", "Invoke Horizon's pinned client benchmark adapter."),
            ["horizon.server.benchmark"] = new("horizon.server.benchmark", "planned", "Invoke Horizon's pinned dedicated-server benchmark adapter."),
            ["calcite.server.benchmark"] = new("calcite.server.benchmark", "planned", "Invoke Calcite's pinned dedicated-server benchmark adapter."),
            ["network.packet.metrics"] = new("network.packet.metrics", "planned", "Measure packet counts, bytes by direction, throughput, and latency."),
            ["network.client.orchestration"] = new("network.client.orchestration", "planned", "Start and coordinate controlled Minecraft client sessions.")
        };

    private static readonly IReadOnlyDictionary<string, string> ActionCapabilities =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["wait-client-ready"] = "minecraft.client.lifecycle",
            ["open-singleplayer-world"] = "minecraft.world.open",
            ["wait-elapsed"] = "minecraft.time.wait",
            ["clone-world-fixture"] = "minecraft.fixture.clone",
            ["verify-world-fixture"] = "minecraft.fixture.verify",
            ["restore-world-fixture"] = "minecraft.fixture.restore",
            ["interact-block"] = "minecraft.block.interaction",
            ["assert-block"] = "minecraft.block.assert",
            ["position-player-for-block"] = "minecraft.player.position",
            ["assert-entity-count"] = "minecraft.entity.assert",
            ["wait-game-ticks"] = "minecraft.tick.control",
            ["set-camera-preset"] = "minecraft.camera.control",
            ["run-minebench-suite"] = "minebench.suite",
            ["run-minebench-custom-suite"] = "minebench.custom-suite",
            ["run-fabric-server-workload"] = "fabric.server.harness",
            ["run-horizon-client-benchmark"] = "horizon.client.benchmark",
            ["run-horizon-server-benchmark"] = "horizon.server.benchmark",
            ["run-calcite-server-benchmark"] = "calcite.server.benchmark",
            ["orchestrate-network-clients"] = "network.client.orchestration"
        };

    public static IReadOnlyCollection<ProcedureCapability> All => Capabilities.Values.ToArray();

    public static bool TryGet(string id, out ProcedureCapability capability) =>
        Capabilities.TryGetValue(id, out capability!);

    public static bool TryGetActionCapability(string action, out string capability) =>
        ActionCapabilities.TryGetValue(action, out capability!);

    public static string? RuntimeCapabilityFor(string runtime) =>
        RuntimeCapabilities.TryGetValue(runtime, out var capability) ? capability : null;

    public static bool TryGetMeasurementProviderCapability(string providerId, out string capability) =>
        MeasurementProviderCapabilities.TryGetValue(providerId, out capability!);

    public static IReadOnlyCollection<string> MeasurementProviderIds =>
        MeasurementProviderCapabilities.Keys.ToArray();

    public static IReadOnlyList<string> Missing(IEnumerable<string> required) =>
        required.Distinct(StringComparer.Ordinal)
            .Where(id => !Capabilities.TryGetValue(id, out var capability) ||
                         !string.Equals(capability.Status, "implemented", StringComparison.Ordinal))
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();
}
