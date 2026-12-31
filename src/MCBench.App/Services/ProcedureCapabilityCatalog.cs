namespace MCBench.Services;

public sealed record ProcedureCapability(string Id, string Status, string Description);

/// <summary>
/// Describes host capabilities separately from imported procedure data. Importing a procedure
/// can select existing capabilities, but cannot add executable capability to MCBench.
/// </summary>
public static class ProcedureCapabilityCatalog
{
    private static readonly IReadOnlyDictionary<string, ProcedureCapability> Capabilities =
        new Dictionary<string, ProcedureCapability>(StringComparer.Ordinal)
        {
            ["prism.instance.provision"] = new("prism.instance.provision", "implemented", "Provision and verify pinned Fabric instances through Prism."),
            ["minecraft.process.observe"] = new("minecraft.process.observe", "implemented", "Observe a Minecraft Java process and request a graceful close."),
            ["minecraft.client.lifecycle"] = new("minecraft.client.lifecycle", "planned", "Start a selected client instance, detect world readiness, and close it gracefully."),
            ["minecraft.fixture.clone"] = new("minecraft.fixture.clone", "planned", "Restore an immutable fixture into a fresh disposable world copy."),
            ["minecraft.fixture.verify"] = new("minecraft.fixture.verify", "planned", "Verify fixture identity, initial state, and required loaded regions."),
            ["minecraft.fixture.restore"] = new("minecraft.fixture.restore", "planned", "Discard a working copy and restore the fixture baseline."),
            ["minecraft.block.interaction"] = new("minecraft.block.interaction", "planned", "Perform a typed interaction with a verified block target."),
            ["minecraft.block.assert"] = new("minecraft.block.assert", "planned", "Verify a block identity, state, or position."),
            ["minecraft.entity.assert"] = new("minecraft.entity.assert", "planned", "Verify an entity type and count."),
            ["minecraft.tick.control"] = new("minecraft.tick.control", "planned", "Wait for a bounded number of game ticks and confirm tick progress."),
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
            ["clone-world-fixture"] = "minecraft.fixture.clone",
            ["verify-world-fixture"] = "minecraft.fixture.verify",
            ["restore-world-fixture"] = "minecraft.fixture.restore",
            ["interact-block"] = "minecraft.block.interaction",
            ["assert-block"] = "minecraft.block.assert",
            ["assert-entity-count"] = "minecraft.entity.assert",
            ["wait-game-ticks"] = "minecraft.tick.control",
            ["set-camera-preset"] = "minecraft.camera.control",
            ["run-minebench-suite"] = "minebench.suite",
            ["run-minebench-custom-suite"] = "minebench.custom-suite",
            ["capture-presentmon"] = "presentmon.capture",
            ["capture-jfr"] = "jfr.capture",
            ["collect-spark"] = "spark.collect",
            ["run-fabric-server-workload"] = "fabric.server.harness",
            ["run-horizon-client-benchmark"] = "horizon.client.benchmark",
            ["run-horizon-server-benchmark"] = "horizon.server.benchmark",
            ["run-calcite-server-benchmark"] = "calcite.server.benchmark",
            ["measure-network-traffic"] = "network.packet.metrics",
            ["orchestrate-network-clients"] = "network.client.orchestration"
        };

    public static IReadOnlyCollection<ProcedureCapability> All => Capabilities.Values.ToArray();

    public static bool TryGet(string id, out ProcedureCapability capability) =>
        Capabilities.TryGetValue(id, out capability!);

    public static bool TryGetActionCapability(string action, out string capability) =>
        ActionCapabilities.TryGetValue(action, out capability!);

    public static IReadOnlyList<string> Missing(IEnumerable<string> required) =>
        required.Distinct(StringComparer.Ordinal)
            .Where(id => !Capabilities.TryGetValue(id, out var capability) ||
                         !string.Equals(capability.Status, "implemented", StringComparison.Ordinal))
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();
}
