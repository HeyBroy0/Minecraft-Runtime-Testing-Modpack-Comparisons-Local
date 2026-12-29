# Project checkpoint — 2026-12-29

This document is the handoff point for the next development session. Read it before changing the architecture or adding integrations. It records the implemented state, verified build status, constraints, and recommended order of work.

## Snapshot

**Project:** MCBench — portable, local-first Minecraft benchmark and mod-configuration comparison workbench.

**Initial target:** Windows 11 x64, Minecraft 26.3, Fabric Loader, Java 25, with Prism Launcher as the external instance/authentication manager.

**Repository state at this checkpoint:** `main` was at `f7911e42dd8ce93936c4dfaf2868fa3b438ddcc8` before this checkpoint document was added. The repository is intentionally public during development. No third-party launcher, mod, Java, or telemetry binaries are committed.

**Overall status:** The Milestone 1 desktop foundation builds successfully. The application is not yet an end-to-end benchmark runner. The benchmark orchestrator, functional extension loader, benchmark workloads, measurement capture, result comparison, and GitHub synchronization remain to be implemented.

## What is implemented

### Desktop application and portable workspace

- WPF desktop application targeting `.NET 10` and `net10.0-windows`.
- Publish configuration targets `win-x64`, self-contained, single-file output.
- Portable data directories are created beneath `Data/` adjacent to the application. The intended layout is documented in [ARCHITECTURE.md](ARCHITECTURE.md).
- Hardware/environment probe currently reports OS, processor, architecture, and physical memory.
- Settings persistence and a SQLite database initialization path exist.
- SQLite initialization currently establishes the `benchmark_runs`, `run_artifacts`, and `installed_modules` tables. Treat this as storage scaffolding, not a complete result persistence/query/reporting implementation.

### Plans

- A starter plan exists at `plans/fabric-26.3-starter.yaml`.
- The JSON schema is at `schemas/benchmark-plan.schema.json`.
- YAML is deserialized into fixed C# model types.
- The validator rejects duplicate YAML keys and plans larger than 1 MiB.
- Current validation checks the supported target (Minecraft 26.3 / Fabric / Java 25), variant/repetition declarations, and known workload identifiers.
- Unknown workload declarations are rejected. Integrations that are listed but not yet implemented can produce warnings.
- Plans are declarative data. Do not add arbitrary PowerShell, shell, Python, executable paths, or free-form host command execution to plan files.

### Prism Launcher

- The app can locate/select an existing `PrismLauncher.exe`.
- It launches Prism with the configured portable data root (`-d`) and can optionally select an instance (`-l`).
- Prism remains a separate process and owns Minecraft authentication, metadata, libraries, and instance management.

**Important limitation:** MCBench does not currently download or bootstrap Prism, provision Java, create/clone Minecraft instances, install Fabric, resolve/download mods, or configure an instance automatically. Those steps still require manual setup in Prism.

### Build and CI

- GitHub Actions workflow: `.github/workflows/build.yml`.
- Workflow restores, builds, publishes a self-contained Windows x64 app, and uploads the portable output as a CI artifact.
- The most recent foundation build recorded for this checkpoint completed successfully: workflow run ID `52585072683`, job ID `162711714183`.
- The portable CI artifact was uploaded with a 14-day retention period. It is a temporary build artifact, not a permanent release.
- A successful CI build proves compilation and packaging on the Windows runner. It does **not** prove full interactive runtime behavior on the target laptop. A Windows smoke test is still required.

## What is not implemented

The following should be treated as future work, even where a design note or catalog entry already exists:

1. **Benchmark run orchestration:** no complete run lifecycle, warm-up/measurement scheduling, cancellation, timeout handling, cleanup, or recovery.
2. **Dependency and instance provisioning:** no automated Prism setup, Java 25 provisioning, Fabric installation, instance cloning/reset, or mod resolution/download.
3. **Module framework:** `modules/catalog.json` is a descriptive catalog. There is no functional module package installer, compatibility resolver, module lifecycle API, integrity-verification workflow, or module update mechanism.
4. **Client benchmark execution:** no MineBench launch/configuration lifecycle or result-file import.
5. **External telemetry:** no PresentMon process capture/parser, JFR lifecycle management, or LibreHardwareMonitor sampling.
6. **Server workloads:** no automated server test harness using Carpet, Chunky, or spark; no custom Fabric server benchmark module.
7. **Network workloads:** no controlled traffic/latency test module or multi-client orchestration.
8. **Result processing:** no completed result manifest, data-quality validation, median/dispersion analysis, A/B comparison UI, or report export.
9. **GitHub workflow:** no plan fetch/review/pin-to-commit flow, result upload, or GitHub authentication integration.
10. **AI plan authoring:** no AI-assisted configuration authoring/validation workflow.

Do not describe the current app as already benchmarking Minecraft. It currently prepares the workspace and plans, checks the host environment, initializes its local database, and delegates launching to an existing Prism installation.

## Architecture decisions to preserve

- **MCBench orchestrates; Prism launches.** Do not reimplement Minecraft authentication or launcher metadata management.
- **Minecraft-side workload code runs in the game/server JVM.** Keep the WPF app out of the game process.
- **External collectors run as separate processes or supported libraries.** Keep telemetry adapters isolated behind explicit interfaces.
- **Plans are declarative and constrained.** A plan may select known workloads and parameters; it must not become a general-purpose script runner.
- **Modules are independently versioned.** Before installing one, validate its manifest, supported Minecraft/loader/runtime versions, origin, and SHA-256; require explicit user approval.
- **Do not load downloaded module code into the desktop process.** Minecraft mods belong in the isolated Prism instance. External executables should be launched only through MCBench-owned, allowlisted adapters with validated arguments.
- **Reproducibility matters more than convenience.** Freeze exact project/version IDs, artifact hashes, loader/runtime versions, workload parameters, world seed/state, and benchmark-plan Git commit before a run.
- **Local-first by default.** Store data under the portable workspace. Do not upload plans or results unless the user explicitly enables the action.
- **Sequential tests by default.** Client, server, and other high-load tests should not compete for the same CPU/memory unless concurrency is the subject of the test.
- **Keep rendering tests visible and focused.** A minimized/background client is not a valid FPS comparison.
- **Separate server health from throughput.** Tick duration/TPS under real-time load and fixed-work completion throughput are different measurements. Do not label a tick-sprint/throughput result as TPS.
- **Separate loopback from physical network tests.** Loopback characterizes local TCP/IP and Minecraft packet processing; actual Wi-Fi/LAN performance requires a second machine and a controlled network path.
- **Record invalidity instead of hiding it.** Focus loss, missing telemetry, thermal throttling, background load, world-state drift, or excessive run-to-run variance should flag a result.

## Recommended next development sequence

Prefer a small working vertical slice over implementing every candidate integration in parallel.

### Step 0 — Windows smoke test

Run the current portable build on Windows 11 and verify:

- app starts without missing-runtime installation;
- portable `Data/` structure is created beside the executable;
- environment information is plausible;
- starter plan can be created and validated;
- duplicate-key/invalid-plan cases fail cleanly;
- an existing Prism executable can be selected and launched;
- the configured Prism data root is used;
- SQLite database and expected tables are created;
- errors are written to the portable log directory.

Capture failures and actual logs before adding more features. CI compilation alone is not a substitute for this test.

### Step 1 — Define the runner and module contracts

Before adding more UI, define typed contracts and persisted state for:

- benchmark plan and frozen/resolved experiment manifest;
- run state (queued, preparing, running, collecting, finalizing, completed, failed, cancelled);
- workload/module metadata and compatibility;
- environment and instance description;
- raw measurement/artifact references;
- validation warnings and invalid-run reasons.

Introduce testable services for process execution, Prism interaction, workload preparation/execution, telemetry capture, result validation, and persistence. Keep UI code as orchestration/presentation rather than embedding these responsibilities in window event handlers.

### Step 2 — Deliver one end-to-end client benchmark

Initially allow a manually prepared Fabric 26.3 Prism instance. This avoids making launcher provisioning, mod resolution, module installation, and benchmark execution all debugging variables at once.

A minimum successful flow should be:

1. load and validate a plan;
2. select a known existing Prism instance;
3. snapshot its Minecraft/Fabric/Java/mod configuration;
4. launch the instance through Prism;
5. execute one known client workload;
6. capture PresentMon data and import the workload's structured output;
7. validate and store raw artifacts plus metadata in the portable results directory and SQLite;
8. display one result and compare it with a second run.

MineBench is the planned client workload candidate; PresentMon is the planned frame-presentation collector. Confirm exact Minecraft 26.3/Fabric compatibility and exact release artifacts at implementation time rather than assuming a floating latest release.

### Step 3 — Automate repeatable instance provisioning

After the vertical slice works, implement isolated instance creation/cloning and dependency resolution:

- select/pin the Prism instance baseline;
- provision or select an exact Java 25 distribution;
- install exact Minecraft/Fabric versions;
- resolve mods through the appropriate official project API;
- record project ID, version ID, source URL, side, dependency resolution, and SHA-256;
- verify downloaded bytes before installing;
- restore clean instance/world state between variants and repetitions.

Do not resolve “latest” dependencies during the measurement run. Freeze them before the run begins.

### Step 4 — Add telemetry and server/network workloads

Recommended integration order:

1. PresentMon CLI capture and stable CSV parser.
2. JFR recording lifecycle and attachment to a run.
3. Optional LibreHardwareMonitor sensor sampling; do not require administrator elevation for the whole app.
4. MineBench result import and controlled client scenarios.
5. Server harness using compatible Carpet/Chunky/spark integrations where they provide controlled workloads/diagnostics.
6. Custom Fabric server/network module only for measurement gaps not covered by existing tools.

Detailed profiling can perturb short benchmarks. Separate low-overhead measurement passes from deeper diagnostic profiles and keep settings consistent between variants.

### Step 5 — Comparison, reporting, and GitHub sync

- Preserve raw measurements; calculate median and spread across repetitions.
- Compare variants only when workload, world state, measurement settings, and environment are compatible.
- Make plan retrieval pin to an immutable Git commit and require review before execution.
- Keep uploads opt-in, show exactly what will be uploaded, and never include credentials in plans/results.
- Store credentials using an OS credential store rather than plaintext settings.

## Relevant project documentation and files

- [README.md](../README.md) — user-facing project overview and current build/run instructions.
- [ARCHITECTURE.md](ARCHITECTURE.md) — app/Prism/module boundaries, workspace layout, execution and measurement design.
- [INTEGRATIONS.md](INTEGRATIONS.md) — candidate third-party projects and suggested integration order.
- [THIRD_PARTY_AND_LICENSES.md](THIRD_PARTY_AND_LICENSES.md) — license inventory and private-use/distribution notes.
- `src/MCBench.App/` — current WPF app, models, and services.
- `plans/fabric-26.3-starter.yaml` — starter benchmark plan.
- `schemas/benchmark-plan.schema.json` — plan schema.
- `modules/catalog.json` — candidate module/dependency catalog, not an installer.
- `.github/workflows/build.yml` — Windows build/publish workflow.

## Licensing and repository visibility notes

- The repository is intentionally public for now; this is a project visibility choice, not a license grant for third-party dependencies.
- No license has been added for original MCBench code. Public visibility alone does not grant others a general right to reuse that code.
- Keep third-party binaries, JARs, game assets, Java distributions, and launcher files out of the repository unless redistribution terms and notices have been reviewed for the exact versions.
- Licenses still apply to the components. Ordinary private use generally does not trigger GPL/AGPL source-distribution obligations, but making copies available or distributing a bundled portable package is a different matter. See the license notes before bundling anything.
- **Archiving a GitHub repository does not make it private.** When the project is finished, change repository visibility to private as a separate step, then archive it if a read-only state is desired. Making the repository private does not erase copies/forks already created while it was public.

## Handoff instruction

Continue from this checkpoint rather than treating planned integrations as existing code. First run the current executable on Windows and validate the foundation. Then implement a testable runner contract and one complete client benchmark path. Expand into automatic provisioning, server/network workloads, and GitHub synchronization only after that path produces repeatable, inspectable results.
