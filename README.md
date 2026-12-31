# MCBench

A portable, local-first Minecraft benchmarking workbench. Initial target: Windows 11 x64, Minecraft 26.3, Fabric, Java 25, and Prism Launcher.

## Current status

**The first executable Prism/Fabric client-control integration is implemented.** MCBench can install the verified Control Bridge Adapter Package, provision a managed Minecraft 26.3 / Fabric 0.19.5 Prism client with pinned Fabric API and bridge JAR, stage the hash-verified piston world before launch, and execute the first typed world-control Procedure through a run-scoped local bridge. The Windows workflow also compiles the Fabric companion mod.

MCBench can fetch a YAML benchmark plan from a public GitHub repository at a full commit SHA, resolve exact Modrinth versions and required pinned dependencies, generate a Modrinth modpack archive, and ask Prism Launcher to install Minecraft, Fabric, and the selected mods into isolated instances. MCBench then verifies Minecraft/Fabric component versions and every installed mod JAR's SHA-512 before saving the local runnable plan.

The legacy process-observer path remains available and measures Prism-launch-to-Minecraft-Java-process detection, process CPU time, and working-set memory during an early-start window. It does **not** measure FPS, frame time, 1% lows, GPU use, tick rate, server throughput, network performance, or steady-state gameplay. The new Import Plan path supports the first Prism/Fabric client runtime adapter and typed Control Bridge actions for client readiness, save opening, fixture verification, block inspection, safe player positioning, elapsed waits, normal block interaction, and graceful close. MineBench, PresentMon, dedicated-server workloads, Horizon/Calcite, and network measurement integrations are still outstanding.

The v0.2.0 piston bundle is a control smoke test, not yet a performance benchmark. It includes the adapter, Procedure, Import Plan, and original verified Minecraft 26.3 world. Provision the candidate first: MCBench creates a new managed Prism instance, installs Fabric API 0.166.2+26.3 and the bridge, verifies their hashes, and saves the assigned instance ID in a provisioned plan snapshot. The Procedure opens the world, checks the lever at (24, -32, 118), waits 20 real seconds, positions the player within reach, toggles through normal client interaction, and verifies the powered state. The full interactive Minecraft run still needs validation on the target Windows/Prism installation.

Java 25 must already be available and selected in Prism. This build does not install or select a JDK.

## Safety and execution model

- One benchmark operation at a time; one Minecraft client at a time during a comparison.
- The legacy process observer is limited to 4 variants, 3 repetitions, 120-second sampling windows, and a 30-minute run budget. Import Plans support up to 64 candidates and 50,000 expanded procedure executions, still run sequentially by default.
- Provisioning is bounded to 100 resolved Modrinth files, 256 MiB per file, 2 GiB total mod payload, dependency depth 8, 200 version nodes, and 30 minutes total.
- Require at least 2 GiB physical memory available before launch; request a graceful game close and stop the run if available memory falls below 1 GiB.
- Before Prism import, require the mod payload size plus a 3 GiB free-disk reserve for Minecraft and libraries.
- Repository YAML must be fetched from raw.githubusercontent.com at a full 40-character commit SHA. Plans cannot specify scripts, shell commands, executables, arbitrary URLs, or file overrides.
- Automatic provisioning currently supports Modrinth only. Every selected mod must use an exact immutable version ID. Required dependencies are followed only when Modrinth provides a pinned version ID; MCBench never selects floating/latest versions.
- Modrinth files must come from HTTPS cdn.modrinth.com and must have valid SHA-1/SHA-512 metadata. Installed files are checked against SHA-512.
- A zero-mod variant is valid and can be used as a clean Fabric baseline.
- Prism installs Minecraft, Fabric, and mod files. Java runtime provisioning is not implemented.
- MCBench never forcibly kills Prism or Minecraft, and never overwrites or deletes existing instances. Partial success is checkpointed for retry.
- The legacy module ZIP importer stores metadata-only profiles. The new Procedure importer accepts only its strict declarative format and verified fixture assets; it cannot install tools or executable adapters. Runtime/workload/measurement integrations must be reviewed host code or approved companion workers with a separate trust model. Arbitrary DLLs, JARs, scripts, executables, native libraries, symlinks, and unsupported paths are rejected.
- Results remain local; uploads are not implemented.

These guardrails reduce MCBench-induced resource contention but cannot guarantee that Minecraft, a third-party mod, a graphics driver, Java, or Windows cannot crash. Back up important worlds and use disposable test instances.

## Import Plans and Procedures

The new experiment model separates orchestration from workload behavior:

- **Import Plans** (`mcbench/import-plan/v1`) select candidate runtimes and their pinned mod lists, then chain selected Procedure workloads with candidate subsets, warm-ups, measured repetitions, deterministic ordering, and result formats.
- **Procedures** (`mcbench-procedure/v1`) are versioned packages containing typed workload actions and optional hashed world fixtures. They can be imported without reinstalling MCBench.
- **Benchmark Runtime** will execute compiled schedules through reviewed host adapters. Importing a Procedure adds definitions and data; it does not add arbitrary executable code or make a missing adapter appear.

The current UI can validate an Import Plan, import a Procedure ZIP, report missing capabilities/adapter routes, compile a schedule preview, and expose a guarded Run Import Plan button that activates only after integration preflight succeeds. The host-side coordinator is implemented, but no runtime adapters, workload engines, or measurement providers are registered yet. The new path does not yet provision all runtime types, execute MineBench/server/network actions, or collect benchmark measurements.

Start with [Import Plan authoring](docs/IMPORT_PLANS.md), [Procedure package authoring](docs/PROCEDURES.md), the [adapter development contract](docs/ADAPTER_DEVELOPMENT.md), and the [requested workload matrix](docs/WORKLOAD_MATRIX.md). The example [Import Plan](plans/import-plan-rendering-example.yaml) requires its referenced Procedure package to be installed before it validates.

## Repository-driven workflow

1. Install Prism Launcher separately. Start MCBench, select Locate launcher, and choose PrismLauncher.exe. MCBench uses `%APPDATA%\\PrismLauncher` as the default Windows Prism data root (creating it if Prism has not been set up yet). When the selected Prism executable has `portable.txt` beside it, MCBench switches to the portable data root beside that executable unless a data folder has already been explicitly selected. Check the displayed Prism data folder. Use **Choose data folder…** to select another existing Prism root. MCBench does not merge, copy, or delete profile contents.
2. Create a YAML plan in your public GitHub repository following docs/REPOSITORY_INSTRUCTIONS.md. Pin Minecraft, exact Fabric Loader version, Java major, Modrinth project IDs/slugs, and exact Modrinth version IDs. A zero-mod baseline is allowed.
3. Copy the raw GitHub URL to the YAML file using the full 40-character commit SHA. Branch and tag URLs are rejected.
4. In MCBench choose Load from GitHub and paste the pinned raw URL. MCBench saves a local plan copy and a provenance sidecar containing source URL, commit, and SHA-256.
5. Choose Provision Prism instances. MCBench resolves exact Modrinth versions and required pinned dependencies, creates one temporary .mrpack per variant, and invokes Prism's native importer. Prism downloads Minecraft, Fabric, and the selected mod files into isolated instances.
6. MCBench verifies exact Minecraft/Fabric component versions, expected mod files and SHA-512 hashes. If a plan already names an instance in the selected Prism profile, MCBench reuses it only after a full verification. Existing instances are never overwritten or deleted.
7. If provisioning fails or is cancelled partway through, already-created instances are preserved and a local checkpoint plan is saved when an instance ID has been assigned. Retry using that checkpoint plan.
8. Configure Java 25 in Prism if it is not already selected.
9. Keep all Minecraft clients closed. MCBench refuses to start if it detects an already-running Minecraft Java process.
10. Choose Run benchmark. Each instance launches sequentially, is sampled, and receives a normal window-close request before the next one starts.
11. Find result.json, observations.csv, and the frozen plan snapshot under Data/Results/<run-id>/. SQLite metadata is stored in Data/Database/mcbench.sqlite.

Prism imports and launches use the selected data root shown in the Prism Launcher panel. The standard Windows data-root path is used on first run so initial Prism setup takes place in the same profile normal Prism launches use. If the selected Prism executable is portable (a `portable.txt` marker is beside it), MCBench uses the folder containing that marker unless you explicitly selected a different root. An older MCBench profile at `Data/PrismData` is left untouched and reported in the activity log; use **Choose data folder…** to select it when you need those earlier instances. MCBench checks requested instance folders under the selected root. Changing the selected root does not move or erase instances in the previous root. If Minecraft still does not appear, the run report includes Prism process status and the latest game-log tail.

## Workload fixture documentation

Worlds that require operator inputs, machine activation, reset steps, or camera setup must have a dedicated runbook and descriptive YAML manifest under [workloads/](workloads/README.md). The documentation standard requires exact controls/coordinates, preconditions, expected transitions, tick timing, reset validation, camera pose/path, and the measurement domains that the fixture is intended to exercise.

The [Fastest piston extender fixture](workloads/redstone/fastest-piston-extender.md) records the supplied lever at (24, -32, 118), the diamond block travel from (24, -30, 16) to (24, -30, 116), one-tick extension, 6–8 tick hold, and 300-tick retraction. Its active archive is confirmed by `level.dat` as Minecraft 26.3 / data version 5023, SHA-256 `7b5a55339aa69f4a3c1d4bb69ab1d79c80447de87589515db117d76fcbe77c4a`. The original 1.19.4 archive is retained separately as provenance. You confirmed the same block positions and timings in 26.3; the exact camera pose and a formal repeatable reset check remain outstanding.

Fixture manifests and runbooks currently document workload procedures; they are not yet executed by the MCBench app. The desktop runner does not yet automate lever interaction, camera motion, MineBench lifecycle, or structured in-game result import.

## Integrations, workloads, and tools

The legacy **Import metadata profile** feature is a metadata-profile importer only. It accepts `module.json`, optional README and license text, and can select only a built-in adapter (currently the process observer). It cannot import or install a benchmark engine, harness, measurement provider, command, Minecraft mod JAR, or executable.

The current design separates Import Plans, Procedure definitions, world fixtures, Adapter Packages, runtime adapters, workload engines, measurement providers, and campaign execution. The app accepts a unified Experiment Bundle or each component separately. Bundle import validates and installs the matched adapter descriptor, Procedure/fixtures, and Import Plan; the included plan is then selected for preview. Adapter package installation never executes imported code. See [Experiment Bundles](docs/EXPERIMENT_BUNDLES.md), [adapter development](docs/ADAPTER_DEVELOPMENT.md), [Modular Action Adapters](docs/MODULAR_ACTION_ADAPTERS.md), [Import Plans](docs/IMPORT_PLANS.md), [Procedures](docs/PROCEDURES.md), and [the workload matrix](docs/WORKLOAD_MATRIX.md). See [the integration model](docs/INTEGRATION_MODEL.md) for exact responsibilities and trust boundaries.

The old metadata importer may be deprecated once the plan schema selects built-in adapters directly. Do not treat a module ZIP as a way to add executable capabilities. Minecraft mod JARs are separate pinned game dependencies installed by Prism; external tools require explicit version/hash-pinned integrations and a reviewed adapter.

## Build

The desktop app requires the .NET 10 SDK and Windows. Building the Fabric Control Bridge also requires Java 25 and Gradle 9.7.1.

    dotnet restore ./src/MCBench.App/MCBench.App.csproj
    dotnet build ./src/MCBench.App/MCBench.App.csproj -c Release
    gradle --no-daemon -p ./integrations/fabric-control-bridge clean build
    ./scripts/publish-portable.ps1

The publish script creates a self-contained Windows x64 build in artifacts/portable/ and writes `SHA256SUMS.txt` for the MCBench executable. The current executable is not Authenticode-signed; Chrome or Windows reputation-based warnings may still appear for a new unsigned app. The SHA-256 file helps detect a changed or corrupted executable after extraction, but it does not establish publisher identity or replace malware scanning. The build does not bundle third-party launcher or Java binaries.

## Remaining milestones

1. Validate the v0.2 piston control smoke test on a real Windows/Prism/Minecraft 26.3 installation; resolve any world-opening, reach, interaction, or shutdown issues from its raw action records.
2. Implement and register the MineBench workload engine and PresentMon provider for static rendering, terrain flight, and controlled entity rendering.
2. Extend Import Plan candidate provisioning beyond Prism/Fabric clients and add repeatable server-world snapshots. The first 1-4 Prism/Fabric client path is implemented.
3. Implement MineBench lifecycle/result import and PresentMon parsing for static, terrain, and custom entity-rendering suites.
4. Implement first-party Fabric server workloads with direct work counters for chunk generation, entity AI, block entities, and redstone.
5. Implement Horizon and Calcite runtime adapters and controlled multiplayer/chunk-delivery clients.
6. Implement network packet/byte/latency measurement and PulseNet candidate comparisons.
7. Add validation tests, cross-run statistics, result comparison UI, and report export.
8. Add pinned Java/runtime provisioning and broader mod-source support.

## Licensing

No license has been added for original MCBench code. Third-party projects retain their own licenses; see docs/THIRD_PARTY_AND_LICENSES.md. Do not bundle Prism, Java, Minecraft assets, mods, or telemetry binaries without reviewing the exact redistribution terms.
