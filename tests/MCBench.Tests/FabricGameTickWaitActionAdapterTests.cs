using System.Net.Http;
using System.Text.Json;
using MCBench.Models;
using MCBench.Services;
using Xunit;

namespace MCBench.Tests;

public sealed class FabricGameTickWaitActionAdapterTests
{
    [Fact]
    public async Task WaitGameTicksUsesTheCompanionTickCounterAndReportsObservedDelta()
    {
        var manifest = new AdapterManifest
        {
            Schema = "mcbench-adapter/v1",
            Id = "fabric-game-tick-wait",
            Version = FabricGameTickWaitActionAdapter.ExtensionVersion,
            Name = "Fabric Game Tick Wait",
            Publisher = "MCBench Tests",
            HostApiVersion = "mcbench-adapter-host/v1",
            HostIntegrationId = FabricGameTickWaitActionAdapter.HostIntegrationId,
            RuntimeTargets = ["prism-fabric-client"],
            Capabilities = ["minecraft.tick.control"],
            Artifact = new AdapterArtifactManifest
            {
                File = "artifacts/fabric-game-tick-wait.jar",
                Sha256 = new string('a', 64),
                Kind = "fabric-mod"
            }
        };
        var package = new InstalledAdapterPackage(
            manifest, new string('b', 64), Path.GetTempPath(), true, true, "verified");
        var adapter = new FabricGameTickWaitActionAdapter(package);
        var session = new FakeTickSession(120, 129);
        var context = new ProcedureActionExecutionContext(
            "run", "run-dir", "execution-dir",
            null!, null!, null!, null!,
            new Dictionary<string, ProcedureFixtureExecutionSource>(),
            null);
        var action = new ProcedureAction
        {
            Id = "wait-nine-ticks",
            Action = "wait-game-ticks",
            Ticks = 9,
            TimeoutSeconds = 3
        };

        var result = await adapter.ExecuteAsync(
            action, context, session, CancellationToken.None);

        Assert.True(result.Completed);
        Assert.True(result.Valid);
        Assert.Equal("game-tick-wait-complete", result.Status);
        Assert.Equal(2, session.RequestCount);
        Assert.Contains(result.Metrics, metric =>
            metric.Name == "game_ticks.requested" && metric.Value == 9);
        Assert.Contains(result.Metrics, metric =>
            metric.Name == "game_ticks.observed_delta" && metric.Value == 9);
    }

    private sealed class FakeTickSession(params long[] ticks) :
        IBenchmarkRuntimeSession, IRuntimeExtensionSession
    {
        private int _index;
        public int? ProcessId => 42;
        public int RequestCount { get; private set; }

        public Task<JsonElement> SendExtensionRequestAsync(
            string extensionId,
            HttpMethod method,
            string relativePath,
            object? body,
            CancellationToken cancellationToken)
        {
            Assert.Equal("game-ticks", extensionId);
            Assert.Equal(HttpMethod.Get, method);
            Assert.Equal("/v1/ticks", relativePath);
            Assert.Null(body);
            cancellationToken.ThrowIfCancellationRequested();

            RequestCount++;
            var tick = ticks[Math.Min(_index, ticks.Length - 1)];
            _index++;
            using var document = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                serverRunning = true,
                tickCount = tick
            }));
            return Task.FromResult(document.RootElement.Clone());
        }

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
            throw new NotSupportedException();

        public Task<AdapterStopResult> StopAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new AdapterStopResult(true, null));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
