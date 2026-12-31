# MCBench architecture

## Runtime boundaries

MCBench is the desktop orchestrator. It does not implement a Minecraft launcher, mod downloader, renderer, or JVM profiler from scratch.

- **MCBench desktop app:** validates declarative plans, provisions portable paths, resolves repository instructions, builds a Modrinth pack, coordinates Prism import, runs bounded observations, and stores results.
- **Prism Launcher:** owns Minecraft authentication, instance metadata, assets, libraries, game/loader installation, and launch configuration. MCBench invokes its CLI with a validated instance ID or local .mrpack.
- **Modrinth API:** supplies immutable project/version metadata, compatibility declarations, dependencies, download locations, and file hashes. MCBench uses exact pinned version IDs and does not resolve "latest".
- **Workload and fixture layer:** versioned world fixtures and declarative workloads define controlled setup, typed actions, expected states, reset procedures, and camera contracts. The host coordinator can dispatch these definitions only when matching integrations are registered.
- **Runtime adapters:** reviewed implementations own process lifecycle, readiness, typed runtime controls, reset, and graceful shutdown for Prism/Fabric, Horizon, and Calcite.
- **Workload engines:** MineBench and server/network scenario engines perform defined benchmark work through an active runtime session.
- **Measurement providers:** PresentMon, Spark, JFR, packet capture, hardware sensors, and process observation collect measurements independently from the workload engine.
- **Measurement providers:** explicit collectors such as PresentMon, Spark, JFR, hardware sensors, and the built-in process observer each own their metric schema and lifecycle. A metric provider does not itself create benchmark work.
- **Windows Management Instrumentation:** identifies Minecraft Java processes by command-line metadata.
- **SQLite:** stores run metadata and artifact hashes. JSON/CSV files remain under Results.

## Portable workspace

    MCBench/
      MCBench.exe
      Data/
        Tools/Prism/
        PrismData/
          instances/
        Java/
        Plans/
        Modules/<module-id>/<version>/  # legacy data-only adapter profiles
        Procedures/<procedure-id>/<version>/
        Results/<run-id>/
        Cache/GeneratedPacks/
        Logs/
        Database/mcbench.sqlite

Prism imports and launches use the selected Prism data root shown in the UI. Windows defaults to the standard %APPDATA%/PrismLauncher root; a selected portable Prism installation uses its adjacent portable profile. The older MCBench Data/PrismData profile can be selected explicitly and is never silently merged or deleted.

## Repository plan trust model

- MCBench accepts public raw GitHub YAML URLs pinned to a full 40-character commit SHA. Branch and tag URLs are rejected.
- Downloads are limited to 1 MiB and stored locally with a provenance sidecar containing URL, commit SHA, and plan SHA-256.
- Plans are YAML data mapped to fixed C# models. Duplicate YAML keys are rejected.
- Plans never name a process, executable, command line, script, DLL, native library, or arbitrary download URL.
- Modrinth project IDs/slugs and exact version IDs are resolved through the official API. Version ownership and Minecraft/Fabric compatibility are checked.
- Required dependencies are followed only if a pinned dependency version ID is declared. If a required dependency has no pinned version, provisioning stops rather than guessing.
- Direct mod files must come from HTTPS cdn.modrinth.com and include valid SHA-1 and SHA-512 hashes. Installed JARs are verified by SHA-512.
- Automatic provisioning currently supports Fabric and Modrinth only. CurseForge, floating versions, custom URLs, and unreviewed instructions are not installed.

## Instance provisioning

1. Resolve the exact Fabric Loader version against Fabric metadata.
2. Resolve every variant's direct Modrinth projects and pinned version IDs.
3. Recursively resolve required dependencies to a bounded depth and node count.
4. Generate a local Modrinth .mrpack with the exact Minecraft/Fabric dependencies and approved mod files.
5. Invoke Prism's native importer using MCBench's portable Prism root.
6. Verify Prism's component manifest contains the exact Minecraft and Fabric Loader versions.
7. Verify expected mod JAR names, sizes, and SHA-512 hashes. Unexpected JARs block benchmark use.
8. Save the resulting Prism instance folder IDs into a generated local plan.

Provisioning limits are 2–4 variants, 100 resolved mod files, 256 MiB per file, 2 GiB total mod payload, dependency depth 8, 200 version nodes, and a 30-minute total budget. A variant with zero mods is a valid Minecraft/Fabric baseline.

Provisioning is append-only. Existing instances are never overwritten or deleted. A plan that names an existing managed-profile instance can reuse it only if its Minecraft/Fabric components and full expected mod file set verify. New instance IDs are written into the in-memory plan as soon as Prism creates the instance. If a later step fails, the UI saves a local checkpoint so the operator can resume.

Prism installs the game, loader, and mods. Java runtime installation and selection are not automated; Java 25 must be configured in Prism before benchmarking.

## Implemented execution slice

This build implements one process-observation adapter:

1. Validate that the plan enables only environment.processObservation.
2. Confirm PrismLauncher.exe exists and each variant maps to a distinct, validated instance ID under Data/PrismData/instances.
3. Query WMI for existing Minecraft Java processes. If one is already active, refuse the run to avoid resource overlap.
4. Launch the requested Prism instance and detect a newly created Java process matching that instance's game directory. Process discovery is bounded.
5. Sample process CPU time and working-set memory once per second for 10–120 seconds.
6. Request a normal window close and wait up to 12 seconds. Never forcibly terminate the game.
7. Stop the whole run if the game does not close normally; do not launch the next variant.
8. Write result.json, observations.csv, and a frozen plan snapshot, plus SQLite metadata and SHA-256 artifact hashes.
9. Enforce a 30-minute whole-run budget. Variants and repetitions run sequentially.

This is early-start process telemetry. It is not title-screen readiness, FPS, frame time, GPU utilization, tick duration, throughput, or steady-state gameplay.

## Integration and extension model

The current module ZIP importer is a **metadata-profile importer**, not a plugin or tool installer. It accepts only root-level module.json, README.md, and LICENSE text; the manifest can select only the adapter compiled into MCBench. The only accepted adapter today is minecraft-process-observer. It cannot add MineBench, PresentMon, Spark, JFR, a server harness, measurement collectors, Minecraft commands, or executable code.

Keep the concepts separate:
- **Fixtures** are immutable world data plus hashes and operator/runbook documentation.
- **Workload definitions** are declarative state machines with typed, allow-listed actions, timing, preconditions, postconditions, reset rules, and camera setup.
- **Measurement providers** acquire named metrics and preserve tool/source/version provenance.
- **Execution adapters / harnesses** are reviewed code that performs work, coordinates processes, applies approved actions, validates outcomes, and writes structured results.
- **Campaign plans** compose fixtures, workloads, adapters, providers, variants, and repetitions.

Use fixed, reviewed command templates inside a specific adapter when a tool needs Minecraft console commands. Plans select an operation and typed parameters; they must not contain arbitrary chat/console text, shell commands, scripts, executable paths, or class names. An imported ZIP must never gain arbitrary process, file, or network access.

See [INTEGRATION_MODEL.md](INTEGRATION_MODEL.md) for the capability layers, trust boundaries, repository responsibilities, migration recommendation, and illustrative campaign structure. The workload fixture documentation standard is in [workloads/README.md](../workloads/README.md).

## Measurement boundaries

- **Process observer:** launch-to-Java-process detection, average CPU over sample, and average/peak working set. Not FPS, frame time, tick duration, throughput, or GPU utilization.
- **Client rendering:** MineBench workload plus PresentMon frame-presentation telemetry (future).
- **Server health:** tick duration distribution, TPS, CPU, heap, GC and process memory (future).
- **Server throughput:** fixed work completion time; not the same as TPS.
- **Network:** bytes/packets by direction, message-size distribution, RTT percentiles, client count, and server tick impact (future).

These guardrails reduce benchmark-induced contention but cannot guarantee that Minecraft, third-party mods, drivers, or the operating system cannot crash.


## Import Plan and Procedure architecture

The new model has three distinct layers:

1. **Import Plan** — declarative candidate configurations and an ordered list of Procedure/workload invocations. Candidates may be Prism/Fabric client or server instances, Horizon client/server runtimes, or Calcite servers. Each step chooses a candidate subset, repetitions, warm-ups, and fixture-reset behavior.
2. **Procedure package** — versioned `procedure.json` with typed actions, compatible runtime targets, required host capabilities, and optional SHA-256-pinned world fixture archives. Import packages into `Data/Procedures/<id>/<version>/`.
3. **Benchmark Runtime** — application-owned scheduler and reviewed adapters. The scheduler compiles a deterministic sequential execution list; adapters own launch/readiness, in-game interaction, workload execution, measurement collection, validity checks, and graceful cleanup.

### Import Plan compilation

- Procedure ID and version are resolved exactly; no floating package version is selected.
- Workload runtime compatibility is checked against each selected candidate. An empty candidate list means all candidates; explicit IDs enable per-test selection.
- Warm-ups and measured repetitions are expanded before execution. `paired-randomized` shuffles candidate order inside each repetition block using a recorded seed; `candidate-major` groups work by candidate. Procedure steps are chained in declared order.
- Current safe limits are 64 candidates, 100 plan steps, 100 measured repetitions, 20 warm-ups, and 50,000 expanded invocations. Execution concurrency remains one.
- Validation and schedule compilation are not execution. Missing action capabilities make a plan non-runnable and must be shown before any run can begin.

### Procedure package trust model

- Accepted files are `procedure.json`, optional root-level README/LICENSE text, and fixture archives declared as `fixtures/<fixture-id>.zip` or `.mcworld`.
- The importer validates the manifest, supported action vocabulary, runtime targets, capability IDs, fixture metadata, per-file SHA-256, archive paths, entry count, and compressed/expanded size limits.
- Imported procedures are data only. They cannot add a new adapter, executable, game mod JAR, DLL, native library, script, free-form chat command, or shell command.
- New behavior requires a reviewed host adapter/capability implementation. Importing AI-generated procedure data does not grant it operating-system or Minecraft process access.

See [Import Plan authoring](IMPORT_PLANS.md), [Procedure packages](PROCEDURES.md), and the [workload matrix](WORKLOAD_MATRIX.md).


## Hybrid adapter execution model

The chosen model is hybrid: MCBench owns generic orchestration, while dedicated integrations implement runtime-specific control, workload execution, and measurement collection. Procedure packages remain declarative data plus hashed fixtures and cannot register code.

The host contracts live in `IntegrationContracts.cs`:

- `IBenchmarkRuntimeAdapter` opens one runtime session for a selected candidate.
- `IBenchmarkRuntimeSession` handles reset, typed in-runtime actions, process identity, and graceful stop.
- `IWorkloadEngine` runs a benchmark suite such as MineBench or a server workload through an active runtime session.
- `IMeasurementProvider` captures a named data source such as PresentMon, JFR, Spark, or network counters.

`BenchmarkAdapterRegistry` registers only host-provided implementations and prevents multiple integrations from claiming the same runtime/action route. Runtime-specific capability requirements are added during Import Plan validation, so a candidate cannot appear runnable merely because its Procedure action names are recognized.

`ProcedureExecutionCoordinator` preflights every selected candidate/action before starting, compiles and executes the deterministic schedule sequentially, applies the run time budget, asks the runtime session to reset between observations when requested, routes actions to the correct engine/provider/runtime adapter, verifies artifact paths and SHA-256 values, and persists per-execution JSON plus a measured-metrics CSV. A session must confirm graceful shutdown before the next candidate is started.

**No runtime adapter, workload engine, or measurement provider is registered in this build yet.** The coordinator is therefore an implemented host-side execution path, not evidence that MineBench, the Fabric bridge, PresentMon, Horizon, Calcite, or network workloads already run. The next milestone is an end-to-end first-party client adapter slice.
