using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MCBench.Models;
using MCBench.Services;
using Xunit;

namespace MCBench.Tests;

public sealed class ExperimentBundleTests
{
    [Fact]
    public void BundleImportsAdapterProcedureAndSingleCandidatePlanAsOneExperiment()
    {
        var root = Path.Combine(Path.GetTempPath(), "MCBench.Bundle.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var paths = new PortablePaths(Path.Combine(root, "App"));
        paths.SetPrismDataDirectory(Path.Combine(root, "Prism"));
        paths.Initialize();

        try
        {
            var fixturePath = Path.Combine(root, "fixture.zip");
            using (var fixture = ZipFile.Open(fixturePath, ZipArchiveMode.Create))
            {
                var entry = fixture.CreateEntry("level.dat");
                using var stream = entry.Open();
                stream.Write(Encoding.UTF8.GetBytes("test-world-fixture"));
            }
            var fixtureHash = HashFile(fixturePath);
            var adapterArtifactBytes = Encoding.UTF8.GetBytes("fake companion JAR used only by the importer test");
            var adapterArtifactHash = Convert.ToHexString(SHA256.HashData(adapterArtifactBytes)).ToLowerInvariant();

            const string bundleId = "bundle-test";
            const string version = "0.1.0";
            const string procedureId = bundleId + ".procedure";
            const string adapterId = bundleId + ".adapter";

            var adapter = new
            {
                schema = "mcbench-adapter/v1",
                id = adapterId,
                version,
                name = "Bundle Test adapter",
                publisher = "MCBench Tests",
                description = "Test adapter descriptor.",
                hostApiVersion = "mcbench-adapter-host/v1",
                hostIntegrationId = "mcbench.test-runtime-adapter",
                runtimeTargets = new[] { "prism-fabric-client" },
                capabilities = new[] { "runtime.prism-fabric-client", "minecraft.client.lifecycle" },
                artifact = new
                {
                    file = $"artifacts/{adapterId}.jar",
                    sha256 = adapterArtifactHash,
                    kind = "fabric-mod"
                }
            };
            var procedure = new
            {
                schema = "mcbench-procedure/v1",
                id = procedureId,
                version,
                name = "Bundle Test procedure",
                publisher = "MCBench Tests",
                description = "Test workload.",
                minecraftVersions = new[] { "26.3" },
                fixtures = new[]
                {
                    new
                    {
                        id = "test-world",
                        file = "fixtures/test-world.zip",
                        sha256 = fixtureHash,
                        minecraftVersion = "26.3",
                        dataVersion = (int?)5023,
                        worldFolderName = "Test world"
                    }
                },
                workloads = new[]
                {
                    new
                    {
                        id = "test-ready",
                        name = "Wait for the client",
                        domain = "smoke-test",
                        description = "Minimal validation workload.",
                        runtimeTargets = new[] { "prism-fabric-client" },
                        fixtureId = "test-world",
                        requiredCapabilities = new[]
                        {
                            "runtime.prism-fabric-client",
                            "minecraft.client.lifecycle",
                            "minecraft.fixture.clone",
                            "minecraft.fixture.verify",
                            "minecraft.world.open",
                            "minecraft.time.wait",
                            "minecraft.block.assert",
                            "minecraft.player.position",
                            "minecraft.block.interaction"
                        },
                        measurements = Array.Empty<object>(),
                        actions = new object[]
                        {
                            new { id = "ready", action = "wait-client-ready", timeoutSeconds = 60 },
                            new { id = "open-world", action = "open-singleplayer-world", worldName = "Test world" },
                            new { id = "verify-fixture", action = "verify-world-fixture", fixtureId = "test-world" },
                            new
                            {
                                id = "assert-off",
                                action = "assert-block",
                                fixtureId = "test-world",
                                x = 24,
                                y = -32,
                                z = 118,
                                expectedBlock = "minecraft:lever",
                                expectedState = "powered=false"
                            },
                            new { id = "wait", action = "wait-elapsed", durationSeconds = 20 },
                            new
                            {
                                id = "position",
                                action = "position-player-for-block",
                                x = 24,
                                y = -32,
                                z = 118,
                                expectedBlock = "minecraft:lever"
                            },
                            new
                            {
                                id = "toggle",
                                action = "interact-block",
                                fixtureId = "test-world",
                                x = 24,
                                y = -32,
                                z = 118,
                                expectedBlock = "minecraft:lever",
                                expectedState = "powered=false",
                                resultingState = "powered=true",
                                face = "up"
                            },
                            new
                            {
                                id = "assert-on",
                                action = "assert-block",
                                fixtureId = "test-world",
                                x = 24,
                                y = -32,
                                z = 118,
                                expectedBlock = "minecraft:lever",
                                expectedState = "powered=true"
                            }
                        }
                    }
                }
            };
            var plan = """
                schema: mcbench/import-plan/v1
                plan:
                  id: bundle-test
                  name: Bundle test single-candidate plan
                target:
                  minecraftVersion: "26.3"
                  javaMajor: 25
                  fabricLoaderVersion: "0.19.5"
                candidates:
                  - id: test-client
                    name: Test client
                    runtime: prism-fabric-client
                    mods: []
                steps:
                  - id: smoke
                    procedureId: bundle-test.procedure
                    procedureVersion: "0.1.0"
                    workloadId: test-ready
                    candidateIds: [test-client]
                    repetitions: 1
                    warmupRepetitions: 0
                    resetBeforeEachRepetition: true
                execution:
                  mode: sequential
                  order: candidate-major
                  randomSeed: 1
                  maximumDurationMinutes: 5
                  stopOnInvalidObservation: true
                results:
                  formats: [json, csv]
                  upload: false
                """;

            var bundle = new
            {
                schema = "mcbench/experiment-bundle/v1",
                id = bundleId,
                version,
                name = "Bundle Test",
                publisher = "MCBench Tests",
                description = "Bundle integration test.",
                adapterManifestPath = "adapter/adapter.json",
                procedureManifestPath = "procedure/procedure.json",
                importPlanPath = "plan/import-plan.yaml",
                fixturePaths = new[] { "fixtures/test-world.zip" }
            };

            var bundlePath = Path.Combine(root, "test.bundle.zip");
            using (var zip = ZipFile.Open(bundlePath, ZipArchiveMode.Create))
            {
                AddText(zip, "bundle.json", JsonSerializer.Serialize(bundle));
                AddText(zip, "adapter/adapter.json", JsonSerializer.Serialize(adapter));
                AddBytes(zip, $"adapter/artifacts/{adapterId}.jar", adapterArtifactBytes);
                AddText(zip, "procedure/procedure.json", JsonSerializer.Serialize(procedure));
                AddText(zip, "plan/import-plan.yaml", plan);
                AddFile(zip, fixturePath, "fixtures/test-world.zip");
            }

            var procedureRegistry = new ProcedureRegistry(paths);
            var adapterRegistry = new AdapterPackageRegistry(paths);
            var planService = new ImportPlanService(procedureRegistry);
            var bundleService = new ExperimentBundleService(paths, adapterRegistry, procedureRegistry, planService);

            // Reproduce the user's workflow: install both packages and the Procedure separately
            // before importing the bundle. The bundle must safely reuse exact matching components.
            var controlPackagePath = Path.Combine(root, "control-adapter.zip");
            using (var zip = ZipFile.Open(controlPackagePath, ZipArchiveMode.Create))
            {
                AddText(zip, "adapter.json", JsonSerializer.Serialize(controlAdapter));
                AddBytes(zip, $"artifacts/{controlAdapterId}.jar", controlJar);
            }
            adapterRegistry.ImportPackage(controlPackagePath);

            var tickPackagePath = Path.Combine(root, "tick-adapter.zip");
            using (var zip = ZipFile.Open(tickPackagePath, ZipArchiveMode.Create))
            {
                AddText(zip, "adapter.json", JsonSerializer.Serialize(tickAdapter));
                AddBytes(zip, $"artifacts/{tickAdapterId}.jar", tickJar);
            }
            adapterRegistry.ImportPackage(tickPackagePath);

            var procedurePackagePath = Path.Combine(root, "procedure.zip");
            using (var zip = ZipFile.Open(procedurePackagePath, ZipArchiveMode.Create))
                AddText(zip, "procedure.json", JsonSerializer.Serialize(procedure));
            procedureRegistry.ImportPackage(procedurePackagePath);

            var imported = bundleService.ImportBundle(bundlePath);

            Assert.Equal(bundleId, imported.Manifest.Id);
            Assert.Equal(adapterId, imported.Adapter.Manifest.Id);
            Assert.Equal(procedureId, imported.Procedure.Manifest.Id);
            Assert.True(File.Exists(imported.ImportPlanPath));
            Assert.Equal(1, imported.ScheduledExecutions);
            Assert.Empty(imported.MissingCapabilities);
            Assert.True(imported.Adapter.ArtifactVerified);
            var installedAdapterArtifact = Path.Combine(
                imported.Adapter.InstallDirectory, "artifacts", $"{adapterId}.jar");
            Assert.True(File.Exists(installedAdapterArtifact));
            Assert.Equal(adapterArtifactHash, HashFile(installedAdapterArtifact));
            Assert.Single(adapterRegistry.GetInstalledPackages());
            Assert.Single(procedureRegistry.GetInstalledProcedures());
            var installedBundle = Assert.Single(bundleService.GetInstalledBundles());
            Assert.True(installedBundle.PlanStructurallyValid);
            Assert.Contains("not executable", installedBundle.RuntimeStatus, StringComparison.OrdinalIgnoreCase);

            var provisionedPlan = planService.LoadAndValidate(imported.ImportPlanPath).Plan!;
            provisionedPlan.Candidates[0].PrismInstanceId = "mcbench-test-client";
            var snapshotPath = planService.SaveProvisionedPlan(provisionedPlan, paths.PlansDirectory);
            var snapshot = planService.LoadAndValidate(snapshotPath);
            Assert.True(snapshot.IsValid);
            Assert.Equal("mcbench-test-client", Assert.Single(snapshot.Plan!.Candidates).PrismInstanceId);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void BundleV2ImportsTwoIndependentAdaptersWithOneProcedureAndPlan()
    {
        var root = Path.Combine(Path.GetTempPath(), "MCBench.Bundle.V2.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var paths = new PortablePaths(Path.Combine(root, "App"));
        paths.SetPrismDataDirectory(Path.Combine(root, "Prism"));
        paths.Initialize();

        try
        {
            const string bundleId = "bundle-v2-test";
            const string procedureId = "piston-extender-cycle.procedure";
            const string procedureVersion = "0.3.0";
            const string controlAdapterId = "piston-extender-smoke.adapter";
            const string controlAdapterVersion = "0.2.0";
            const string tickAdapterId = "fabric-game-tick-wait";
            const string tickAdapterVersion = "0.1.0";

            var controlJar = Encoding.UTF8.GetBytes("control bridge test artifact");
            var tickJar = Encoding.UTF8.GetBytes("game tick test artifact");
            var controlHash = Convert.ToHexString(SHA256.HashData(controlJar)).ToLowerInvariant();
            var tickHash = Convert.ToHexString(SHA256.HashData(tickJar)).ToLowerInvariant();

            var controlAdapter = new
            {
                schema = "mcbench-adapter/v1",
                id = controlAdapterId,
                version = controlAdapterVersion,
                name = "Control Bridge",
                publisher = "MCBench Tests",
                description = "Primary Prism/Fabric runtime adapter.",
                hostApiVersion = "mcbench-adapter-host/v1",
                hostIntegrationId = "mcbench.prism-fabric-client-control",
                runtimeTargets = new[] { "prism-fabric-client" },
                capabilities = new[] { "runtime.prism-fabric-client", "minecraft.client.lifecycle" },
                artifact = new
                {
                    file = $"artifacts/{controlAdapterId}.jar",
                    sha256 = controlHash,
                    kind = "fabric-mod"
                }
            };
            var tickAdapter = new
            {
                schema = "mcbench-adapter/v1",
                id = tickAdapterId,
                version = tickAdapterVersion,
                name = "Game Tick Wait",
                publisher = "MCBench Tests",
                description = "Supplemental wait-game-ticks action adapter.",
                hostApiVersion = "mcbench-adapter-host/v1",
                hostIntegrationId = "mcbench.fabric-game-tick-wait",
                runtimeTargets = new[] { "prism-fabric-client" },
                capabilities = new[] { "minecraft.tick.control" },
                artifact = new
                {
                    file = $"artifacts/{tickAdapterId}.jar",
                    sha256 = tickHash,
                    kind = "fabric-mod"
                }
            };
            var procedure = new
            {
                schema = "mcbench-procedure/v1",
                id = procedureId,
                version = procedureVersion,
                name = "Piston Extender Cycle",
                publisher = "MCBench Tests",
                description = "Exercises the supplemental tick-wait action.",
                minecraftVersions = new[] { "26.3" },
                fixtures = Array.Empty<object>(),
                workloads = new[]
                {
                    new
                    {
                        id = "piston-extender-retract-to-start",
                        name = "Wait for game ticks",
                        domain = "control-smoke-test",
                        description = "One typed tick wait.",
                        runtimeTargets = new[] { "prism-fabric-client" },
                        requiredCapabilities = new[]
                        {
                            "runtime.prism-fabric-client",
                            "minecraft.tick.control"
                        },
                        measurements = Array.Empty<object>(),
                        actions = new[]
                        {
                            new { id = "wait-nine-ticks", action = "wait-game-ticks", ticks = 9 }
                        }
                    }
                }
            };
            var plan = """
                schema: mcbench/import-plan/v1
                plan:
                  id: bundle-v2-test
                  name: Multi-adapter bundle test
                target:
                  minecraftVersion: "26.3"
                  javaMajor: 25
                  fabricLoaderVersion: "0.19.5"
                candidates:
                  - id: test-client
                    name: Test client
                    runtime: prism-fabric-client
                    mods: []
                steps:
                  - id: modular-action-test
                    procedureId: piston-extender-cycle.procedure
                    procedureVersion: "0.3.0"
                    workloadId: piston-extender-retract-to-start
                    candidateIds: [test-client]
                    repetitions: 1
                    warmupRepetitions: 0
                    resetBeforeEachRepetition: false
                execution:
                  mode: sequential
                  order: candidate-major
                  randomSeed: 1
                  maximumDurationMinutes: 5
                  stopOnInvalidObservation: true
                results:
                  formats: [json, csv]
                  upload: false
                """;
            var bundle = new
            {
                schema = "mcbench/experiment-bundle/v2",
                id = bundleId,
                version = "0.3.0",
                name = "Multi-adapter bundle test",
                publisher = "MCBench Tests",
                description = "Two independently versioned Adapter Packages with one Procedure and Import Plan.",
                adapterManifestPaths = new[]
                {
                    "adapters/control-bridge/adapter.json",
                    "adapters/game-tick-wait/adapter.json"
                },
                procedureManifestPath = "procedure/procedure.json",
                importPlanPath = "plan/import-plan.yaml",
                fixturePaths = Array.Empty<string>()
            };

            var bundlePath = Path.Combine(root, "multi-adapter.mcbundle.zip");
            using (var zip = ZipFile.Open(bundlePath, ZipArchiveMode.Create))
            {
                AddText(zip, "bundle.json", JsonSerializer.Serialize(bundle));
                AddText(zip, "README.md", "Multi-adapter v2 integration test.");
                AddText(zip, "adapters/control-bridge/adapter.json", JsonSerializer.Serialize(controlAdapter));
                AddBytes(zip, $"adapters/control-bridge/artifacts/{controlAdapterId}.jar", controlJar);
                AddText(zip, "adapters/game-tick-wait/adapter.json", JsonSerializer.Serialize(tickAdapter));
                AddBytes(zip, $"adapters/game-tick-wait/artifacts/{tickAdapterId}.jar", tickJar);
                AddText(zip, "procedure/procedure.json", JsonSerializer.Serialize(procedure));
                AddText(zip, "plan/import-plan.yaml", plan);
            }

            var procedureRegistry = new ProcedureRegistry(paths);
            var adapterRegistry = new AdapterPackageRegistry(paths);
            var planService = new ImportPlanService(procedureRegistry);
            var bundleService = new ExperimentBundleService(paths, adapterRegistry, procedureRegistry, planService);

            var imported = bundleService.ImportBundle(bundlePath);

            Assert.Equal("mcbench/experiment-bundle/v2", imported.Manifest.Schema);
            Assert.Equal(2, imported.Adapters.Count);
            Assert.Equal(controlAdapterId, imported.Adapters[0].Manifest.Id);
            Assert.Equal(tickAdapterId, imported.Adapters[1].Manifest.Id);
            Assert.Equal(procedureId, imported.Procedure.Manifest.Id);
            Assert.Equal(procedureVersion, imported.Procedure.Manifest.Version);
            Assert.Equal(2, adapterRegistry.GetInstalledPackages().Count);
            Assert.Single(procedureRegistry.GetInstalledProcedures());
            Assert.True(imported.Adapters.All(adapter => adapter.ArtifactVerified && adapter.HostIntegrationAvailable));
            Assert.Equal(controlHash, HashFile(Path.Combine(
                imported.Adapters[0].InstallDirectory, imported.Adapters[0].Manifest.Artifact!.File)));
            Assert.Equal(tickHash, HashFile(Path.Combine(
                imported.Adapters[1].InstallDirectory, imported.Adapters[1].Manifest.Artifact!.File)));
            Assert.True(File.Exists(imported.ImportPlanPath));
            Assert.Equal(1, imported.ScheduledExecutions);
            Assert.Empty(imported.MissingCapabilities);

            var installedBundle = Assert.Single(bundleService.GetInstalledBundles());
            Assert.True(installedBundle.PlanStructurallyValid);
            Assert.Contains(controlAdapterId, installedBundle.AdapterId, StringComparison.Ordinal);
            Assert.Contains(tickAdapterId, installedBundle.AdapterId, StringComparison.Ordinal);
            Assert.Contains("all 2", installedBundle.RuntimeStatus, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private static void AddText(ZipArchive archive, string name, string text)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(text);
    }

    private static void AddBytes(ZipArchive archive, string name, byte[] bytes)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        stream.Write(bytes);
    }

    private static void AddFile(ZipArchive archive, string path, string name)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        using var input = File.OpenRead(path);
        using var output = entry.Open();
        input.CopyTo(output);
    }

    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}
