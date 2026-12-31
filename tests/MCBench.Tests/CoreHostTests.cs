using MCBench.Models;
using Microsoft.Data.Sqlite;
using MCBench.Services;
using Xunit;

namespace MCBench.Tests;

public sealed class ResultsStoreTests
{
    [Fact]
    public async Task ImportPlanRunHistoryTracksCompletionAndInterruptedRuns()
    {
        var root = Path.Combine(Path.GetTempPath(), "MCBench.Tests", Guid.NewGuid().ToString("N"));
        var store = new ResultsStore(Path.Combine(root, "mcbench.sqlite"));
        try
        {
            await store.InitializeAsync();
            var started = DateTimeOffset.UtcNow;
            var plan = new ImportPlan
            {
                Plan = new ImportPlanMetadata { Id = "test-plan", Name = "History test" }
            };

            await store.StartImportPlanRunAsync("completed-run", plan, started, Path.Combine(root, "completed"));
            var running = Assert.Single(await store.GetRecentImportPlanRunsAsync());
            Assert.Equal("running", running.Status);

            var report = new ImportPlanRunReport(
                "completed-run", "test-plan", "History test", "completed",
                started, started.AddSeconds(2), Path.Combine(root, "completed"), [], []);
            await store.CompleteImportPlanRunAsync(report);

            var secondStart = started.AddMinutes(1);
            await store.StartImportPlanRunAsync("interrupted-run", plan, secondStart, Path.Combine(root, "interrupted"));
            var marked = await store.MarkInterruptedImportPlanRunsAsync();
            Assert.Equal(1, marked);

            var recent = await store.GetRecentImportPlanRunsAsync();
            Assert.Equal(2, recent.Count);
            Assert.Equal("interrupted", recent[0].Status);
            Assert.Equal("completed", recent[1].Status);
            Assert.NotNull(recent[1].CompletedUtc);
        }
        finally
        {
            // Microsoft.Data.Sqlite pools native connections; clear the test pool before
            // deleting its temporary database directory on Windows.
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}

public sealed class BenchmarkAdapterRegistryTests
{
    [Fact]
    public void RegistryRoutesRuntimeAndRejectsDuplicateRuntimeOwners()
    {
        var adapter = new TestRuntimeAdapter();
        var registry = new BenchmarkAdapterRegistry(runtimeAdapters: [adapter]);

        Assert.True(registry.TryGetRuntimeAdapter("prism-fabric-client", out var selected));
        Assert.Same(adapter, selected);
        Assert.True(registry.SupportsAction("wait-client-ready", "prism-fabric-client"));
        Assert.False(registry.SupportsAction("run-minebench-suite", "prism-fabric-client"));

        Assert.Throws<InvalidOperationException>(() =>
            new BenchmarkAdapterRegistry(runtimeAdapters: [adapter, new TestRuntimeAdapter()]));
    }

    [Fact]
    public void SupplementalActionAdapterComposesWithExistingRuntimeWithoutReplacingIt()
    {
        var runtime = new TestRuntimeAdapter();
        var actionAdapter = new TestRuntimeActionAdapter();
        var registry = new BenchmarkAdapterRegistry(runtimeAdapters: [runtime]);

        registry.RegisterActionAdapter(actionAdapter);

        Assert.True(registry.TryGetRuntimeAdapter("prism-fabric-client", out var selectedRuntime));
        Assert.Same(runtime, selectedRuntime);
        Assert.True(registry.TryGetRuntimeActionAdapter(
            "wait-game-ticks", "prism-fabric-client", out var selectedActionAdapter));
        Assert.Same(actionAdapter, selectedActionAdapter);
        Assert.True(registry.SupportsAction("wait-game-ticks", "prism-fabric-client"));
        Assert.Equal(1, registry.RuntimeAdapterCount);
        Assert.Equal(1, registry.RuntimeActionAdapterCount);
    }

    private sealed class TestRuntimeActionAdapter : IRuntimeActionAdapter
    {
        public string Id => "test-game-tick-extension";
        public string Version => "0.1.0";
        public IReadOnlyCollection<string> RuntimeTargets => ["prism-fabric-client"];
        public IReadOnlyCollection<string> SupportedActions => ["wait-game-ticks"];

        public Task<ProcedureActionResult> ExecuteAsync(
            ProcedureAction action,
            ProcedureActionExecutionContext context,
            IBenchmarkRuntimeSession runtimeSession,
            CancellationToken cancellationToken) =>
            Task.FromResult(new ProcedureActionResult(
                action.Id, true, true, "test-action-complete", null, [], []));
    }

    private sealed class TestRuntimeAdapter : IBenchmarkRuntimeAdapter
    {
        public string Id => "test-runtime";
        public string Version => "1.0.0";
        public IReadOnlyCollection<string> RuntimeTargets => ["prism-fabric-client"];
        public IReadOnlyCollection<string> SupportedActions => ["wait-client-ready"];

        public Task PrepareAsync(
            RuntimeAdapterStartContext context,
            CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<IBenchmarkRuntimeSession> StartAsync(
            RuntimeAdapterStartContext context,
            CancellationToken cancellationToken) =>
            throw new NotImplementedException();
    }
}
