# MCBench

A portable, local-first Minecraft benchmarking workbench. Initial target: Windows 11 x64, Minecraft 26.3, Fabric, Java 25, and Prism Launcher.

## Current status

**Safe process-observation runner and repository-driven Prism provisioning implemented; in-game benchmark engines remain in progress.**

MCBench can fetch a YAML benchmark plan from a public GitHub repository at a full commit SHA, resolve exact Modrinth versions and required pinned dependencies, generate a Modrinth modpack archive, and ask Prism Launcher to install Minecraft, Fabric, and the selected mods into isolated instances. MCBench then verifies Minecraft/Fabric component versions and every installed mod JAR's SHA-512 before saving the local runnable plan.

The current benchmark adapter measures Prism-launch-to-Minecraft-Java-process detection, process CPU time, and working-set memory during an early-start window. It does **not** measure FPS, frame time, 1% lows, GPU use, tick rate, server throughput, network performance, or steady-state gameplay. MineBench and PresentMon integration is still future work.

Java 25 must already be available and selected in Prism. This build does not install or select a JDK.

## Safety and execution model

- One benchmark operation at a time; one Minecraft client at a time during a comparison.
- Maximum 4 variants, 3 repetitions, 120-second sampling windows, and a 30-minute benchmark run budget.
- Provisioning is bounded to 100 resolved Modrinth files, 256 MiB per file, 2 GiB total mod payload, dependency depth 8, 200 version nodes, and 30 minutes total.
- Require at least 2 GiB physical memory available before launch; request a graceful game close and stop the run if available memory falls below 1 GiB.
- Before Prism import, require the mod payload size plus a 3 GiB free-disk reserve for Minecraft and libraries.
- Repository YAML must be fetched from raw.githubusercontent.com at a full 40-character commit SHA. Plans cannot specify scripts, shell commands, executables, arbitrary URLs, or file overrides.
- Automatic provisioning currently supports Modrinth only. Every selected mod must use an exact immutable version ID. Required dependencies are followed only when Modrinth provides a pinned version ID; MCBench never selects floating/latest versions.
- Modrinth files must come from HTTPS cdn.modrinth.com and must have valid SHA-1/SHA-512 metadata. Installed files are checked against SHA-512.
- A zero-mod variant is valid and can be used as a clean Fabric baseline.
- Prism installs Minecraft, Fabric, and mod files. Java runtime provisioning is not implemented.
- MCBench never forcibly kills Prism or Minecraft, and never overwrites or deletes existing instances. Partial success is checkpointed for retry.
- Module ZIPs are data-only metadata. DLLs, JARs, scripts, executables, native libraries, nested paths, and symlinks are rejected.
- Results remain local; uploads are not implemented.

These guardrails reduce MCBench-induced resource contention but cannot guarantee that Minecraft, a third-party mod, a graphics driver, Java, or Windows cannot crash. Back up important worlds and use disposable test instances.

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

The [Fastest piston extender fixture](workloads/redstone/fastest-piston-extender.md) records the supplied lever at (24, -32, 118), the diamond block travel from (24, -30, 16) to (24, -30, 116), one-tick extension, 6–8 tick hold, and 300-tick retraction. It also records the source archive hash and the old save metadata. The source archive has **not** been rewritten or falsely relabeled; a real 26.3 save migration and a separate upgraded-world hash are still required.

These fixture files are specifications only. The current MCBench runner does not yet automate lever interactions, camera motion, MineBench workload lifecycle, or structured in-game result import. See the fixture runbook for the required validation and the distinction between specified behavior and implemented automation.

## Add data-only modules

The importer accepts ZIP files containing only root-level module.json, optional README.md, and optional LICENSE text files. An example manifest is at modules/examples/process-observer/module.json. A module can select only an adapter already built into MCBench; importing metadata cannot add executable code.

Minecraft mod JARs are separate third-party software and are installed by Prism from pinned Modrinth metadata, not from module ZIPs.

## Build

Requires the .NET 10 SDK and Windows.

    dotnet restore ./src/MCBench.App/MCBench.App.csproj
    dotnet build ./src/MCBench.App/MCBench.App.csproj -c Release
    ./scripts/publish-portable.ps1

The publish script creates a self-contained Windows x64 build in artifacts/portable/ and writes `SHA256SUMS.txt` for the MCBench executable. The current executable is not Authenticode-signed; Chrome or Windows reputation-based warnings may still appear for a new unsigned app. The SHA-256 file helps detect a changed or corrupted executable after extraction, but it does not establish publisher identity or replace malware scanning. The build does not bundle third-party launcher or Java binaries.

## Remaining milestones

1. Java runtime provisioning and automatic verification that the selected runtime matches the plan.
2. MineBench client workload coordination and structured in-game result import.
3. PresentMon capture/parsing, frame-time distributions, FPS/1% lows, GPU and focus/visibility telemetry.
4. Warm-up/interleaved repetitions, measurement quality checks, statistics, comparison dashboard, and report export.
5. CurseForge support with a separate trusted resolver and exact file pins.
6. Server health/throughput and network workload modules.
7. Automated tests for plan resolution, pack writing, Prism import, cancellation, and recovery.

## Licensing

No license has been added for original MCBench code. Third-party projects retain their own licenses; see docs/THIRD_PARTY_AND_LICENSES.md. Do not bundle Prism, Java, Minecraft assets, mods, or telemetry binaries without reviewing the exact redistribution terms.
