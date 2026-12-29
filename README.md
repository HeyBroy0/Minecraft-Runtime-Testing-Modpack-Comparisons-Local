# MCBench

A portable, local-first Minecraft benchmarking workbench. The first target is Windows 11 x64, Minecraft 26.3, Fabric, and Java 25.

## Current status

**Milestone 2 — safe process-observation runner implemented; in-game benchmark engines remain in progress.**

This build can run a sequential comparison using manually prepared Prism Launcher instances. It measures the time from the Prism launch request to detection of the Minecraft Java process, then samples that process's CPU time and working-set memory for a bounded window. It writes JSON and CSV observations and persists run metadata and artifact hashes in SQLite.

This is **not an FPS, frame-time, tick-rate, server-throughput, or network benchmark**. It does not yet execute MineBench, PresentMon, spark, Carpet, Chunky, JFR, or custom Fabric workloads. Process measurements describe launch and early-start behavior, not steady-state gameplay. The application does not provision instances, install mods, or modify Minecraft worlds.

## Safety and execution model

- Runs one Minecraft instance at a time. The runner refuses to start while another Minecraft Java process is detected.
- Maximum 4 variants, 3 repetitions, 120-second sampling windows, and a 30-minute total run budget.
- Minecraft process discovery has a bounded timeout. If the game does not start, the run fails rather than waiting indefinitely.
- Cancellation and normal completion request a standard window close. MCBench never calls Process.Kill, taskkill, or TerminateProcess. If the game does not close, the run stops before launching the next variant and asks you to close it manually.
- Module ZIPs are data-only: root-level module.json, optional README.md, and optional LICENSE text files. Executables, JARs, DLLs, scripts, native libraries, nested paths, and symlinks are rejected.
- Module manifests can select only adapters compiled into the app. Imported packages cannot add executable adapters or run code in the desktop process.
- Results are local. Upload remains opt-in and is not implemented in this build.

These guardrails reduce MCBench's contribution to resource contention; they cannot guarantee that Minecraft, a third-party mod, a graphics driver, or Windows itself will never crash. Back up important worlds and use disposable test instances.

## First runnable workflow

1. Install the .NET 10 SDK if building from source. On Windows, build with the commands below.
2. Start MCBench, choose Locate launcher, and select your existing PrismLauncher.exe.
3. Choose Launch Prism from MCBench. This opens the MCBench-managed portable Prism data root under Data/PrismData. Create two independent Minecraft 26.3 / Fabric / Java 25 instances inside that profile. Give them short IDs such as baseline and candidate; do not create them in a separate Prism profile. The IDs must match the prismInstanceId values in the plan.
4. Choose Create starter plan. Edit Data/Plans/fabric-26.3-starter.yaml if your instance IDs differ. Prepare the modpack variants manually in their separate Prism instances.
5. Keep all Minecraft clients closed. MCBench refuses to start if it detects an already-running Minecraft Java process.
6. Choose Validate / select plan, then Run benchmark. Each variant is launched sequentially, sampled, and asked to close normally before the next one starts.
7. Find result.json and observations.csv under Data/Results/<run-id>/. SQLite metadata is stored in Data/Database/mcbench.sqlite.

The process observer detects supported Minecraft Java command lines through Windows Management Instrumentation (WMI). If WMI cannot enumerate process command lines, MCBench fails before launching a benchmark. It does not request administrator elevation.

## Add modules

The importer accepts ZIP files containing only root-level text metadata. An example manifest is at modules/examples/process-observer/module.json. Create a ZIP with the manifest and optional documentation:

    Compress-Archive -Path .\modules\examples\process-observer\module.json, .\modules\examples\process-observer\README.md -DestinationPath .\community-process-observer.zip

Import the ZIP in the app. The module must target Minecraft 26.3 / Fabric and reference a built-in adapter. To use the imported profile, set processObservation.module in your YAML plan to its manifest ID.

This is deliberately a metadata extension point, not arbitrary plug-in execution. Adding a new workload implementation requires a reviewed MCBench code change and a new built-in adapter. Minecraft mod JARs are separate third-party software; install them into Prism instances manually and review their origins and licenses.

## Build

Requires the .NET 10 SDK and Windows.

    dotnet restore ./src/MCBench.App/MCBench.App.csproj
    dotnet build ./src/MCBench.App/MCBench.App.csproj -c Release
    ./scripts/publish-portable.ps1

The publish script creates a self-contained Windows x64 build in artifacts/portable/. It does not bundle third-party launcher or Java binaries.

## Repository layout

- src/MCBench.App/ — WPF application, plan models, runner, module registry, and storage
- plans/ — example benchmark plans
- schemas/ — machine-readable benchmark-plan and module-manifest schemas
- modules/ — module catalog and data-only package examples
- docs/ARCHITECTURE.md — runtime boundaries and safety model
- docs/INTEGRATIONS.md — future third-party integration candidates
- docs/PROJECT_CHECKPOINT.md — implementation status and remaining work
- .github/workflows/ — Windows build and portable packaging

## Remaining benchmark milestones

1. MineBench client workload launch/configuration, structured in-game result import, and PresentMon parsing for FPS/frame-time results.
2. Isolated Prism instance provisioning and exact mod/version resolution from official project APIs.
3. Server workload harness with tick health versus fixed-work throughput reported separately.
4. Network workload module with explicit loopback versus physical LAN labeling.
5. Telemetry quality checks, repeatability analysis, medians/dispersion, comparisons, and report export.
6. Reviewed module adapter additions and optional GitHub plan synchronization. No credentials or results should be uploaded by default.

## Licensing

No license has been added for original MCBench code. Third-party projects retain their own licenses; see docs/THIRD_PARTY_AND_LICENSES.md. Do not bundle Prism, Java, Minecraft assets, mods, or telemetry binaries without reviewing the exact redistribution terms.
