# Project checkpoint — 2026-12-30

## Snapshot

**Project:** MCBench — portable, local-first Minecraft benchmark and mod-configuration comparison workbench.

**Target:** Windows 11 x64, Minecraft 26.3, Fabric Loader, Java 25, Prism Launcher.

**Current implementation:** repository-pinned YAML plan loading, automatic Modrinth-to-Prism instance provisioning, SHA-512 mod verification, a bounded process-observation runner, a legacy metadata-profile importer, JSON/CSV outputs, SQLite persistence, and Windows portable packaging. Workload-fixture and integration-model documentation now distinguish fixtures, workload definitions, measurement providers, and execution adapters/harnesses.

## Implemented

- WPF .NET 10 app and portable Data/ workspace.
- YAML plan parsing with duplicate-key rejection, 1 MiB plan limit, typed validation, and bounded process-observation settings.
- Public raw GitHub plan loading pinned to a full commit SHA. Local plan copy has a source URL/commit/SHA-256 provenance sidecar.
- Automatic Prism provisioning for Minecraft 26.3 / Fabric via generated Modrinth .mrpack archives.
- Exact Modrinth project/version ownership and compatibility validation; required dependencies are followed only when the dependency has an immutable version ID.
- Prism installs Minecraft, Fabric and selected mod files into MCBench's portable Prism profile.
- MCBench verifies exact Minecraft/Fabric component versions plus every mod file's size and SHA-512. Unexpected mod JARs block use.
- Zero-mod variants are supported for clean baselines.
- Existing Prism instances are reused only after verification; no existing instance is overwritten or deleted.
- Disk-space preflight requires the mod payload plus a 3 GiB Minecraft/libraries reserve. Runtime requires at least 2 GiB available physical memory before launch and stops gracefully below 1 GiB.
- Partial provisioning records assigned instance IDs in a local checkpoint plan for retry.
- The process observer refuses to start while another Minecraft Java client is running, detects the target instance's Java process through WMI, samples CPU and working-set memory, and asks the game window to close normally.
- JSON/CSV outputs, a frozen plan snapshot, SQLite run metadata, and SHA-256 artifact hashes.
- Legacy module ZIP import restricted to small root-level metadata/profile docs. It cannot install tools or add adapters; no executable plug-ins are loaded.
- Workload fixture documentation standard at `workloads/README.md`, including input/action, reset, camera, migration, and measurement requirements.
- Fastest piston extender runbook and descriptive YAML fixture manifest with exact lever/block positions and tick timings.

## What is measured today

The process observer measures Prism-launch-to-Minecraft-Java-process detection and early-start CPU/working-set memory. It does not measure title-screen readiness, FPS, frame-time percentiles, 1% lows, GPU usage, tick rate, server throughput, network performance, or steady-state gameplay.

MineBench client workload coordination, PresentMon capture, camera control, lever interaction, fixture reset automation, and structured in-game result import remain future work. The piston fixture YAML is descriptive only and is not an executable MCBench plan.

## World fixture version and provenance

Two archives are retained for the Fastest piston extender:

- Original source: `Fastest piston extender.zip`, SHA-256 `50f7ab904c2b6c249d2e11edd8b89f31746088c59aeed550ad69cb21958054da`, `level.dat` Minecraft 1.19.4 / data version 3337.
- Active fixture: `Fastest piston extender(1).zip`, size 4,272,951 bytes, SHA-256 `7b5a55339aa69f4a3c1d4bb69ab1d79c80447de87589515db117d76fcbe77c4a`, `level.dat` Minecraft 26.3 / data version 5023.

The active archive's metadata and newer world-folder layout were inspected directly. It is now the pinned fixture for new runs; the original archive remains immutable provenance and must not be used for 26.3 campaigns.

The fixture runbook records the lever at `(24, -32, 118)`, the diamond block path from `(24, -30, 16)` to `(24, -30, 116)`, one-tick extension, 6–8 tick hold (8-tick default for repeatability), and 300-tick retraction. The user confirms that positions and timings behave the same in 26.3. The exact stationary camera pose, formal fresh-copy reset procedure, and benchmark automation remain outstanding. The reported approximately half-second freeze is a measurement target, not a guaranteed result.

Fixture status is `needs-validation`, not `needs-world-migration`: save-version migration is confirmed from the uploaded archive, while camera/reset/formal-run validation still needs recording. The desktop app does not yet execute fixture inputs or camera control.

## Integration and extension model

The old module ZIP importer is a metadata-profile importer only: it can select a built-in adapter, currently just the process observer. It cannot import a tool, harness, measurement collector, command, Fabric mod JAR, or executable. The app UI now labels it as a metadata profile to avoid implying that it extends runtime capabilities.

The new architecture is documented in `docs/INTEGRATION_MODEL.md`:
- fixtures: immutable world data, hashes, and operator/runbook instructions;
- workload definitions: declarative, typed actions, timing, pre/postconditions, resets, and camera contracts;
- measurement providers: PresentMon, MineBench result collection, Spark, JFR, hardware sensors, and process metrics;
- execution adapters/harnesses: reviewed implementations that execute workloads and collect structured results;
- campaign plans: composition of those parts.

The separate dedicated-server repository remains the server harness and analysis owner. A future desktop integration should use a validated request/result contract and retain that repository's server lifecycle rather than importing its code as an arbitrary module ZIP. Its documented counter gaps and the non-implemented real-client network driver remain in force.

## Repository plan workflow

1. Commit a YAML plan in a public GitHub repository using docs/REPOSITORY_INSTRUCTIONS.md.
2. Pin the raw GitHub URL to a full 40-character commit SHA.
3. Load that plan in MCBench.
4. Provision instances. MCBench resolves Modrinth versions and dependencies and imports one .mrpack per variant through Prism.
5. Verify the resulting instances and run using the generated local plan.

Java 25 must already be installed and selected in Prism. MCBench does not install or select the JDK in this build.

## Safety boundaries

- Maximum 4 variants, 100 resolved mod files, 256 MiB per file, 2 GiB total payload, dependency depth 8, and 200 version nodes.
- 30-minute provisioning and benchmark budgets.
- Sequential execution and one Minecraft process at a time.
- Existing Prism instances are never overwritten/deleted. Partial provisioning is preserved and resumable.
- No arbitrary repository scripts, shell commands, external executable paths, or executable module packages.
- Third-party mods are executable code. Use reviewed, pinned releases in disposable instances/worlds.

These measures reduce MCBench-induced resource contention but cannot guarantee that a game, mod, driver, JVM, or OS cannot crash.

## Remaining work

1. Java runtime provisioning and automatic verification of selected Java major.
2. MineBench client workload coordination and structured result import, including a fixture-triggered piston case.
3. PresentMon capture/parsing for FPS and frame-time distributions, GPU/focus telemetry, plus camera state and camera-path orchestration.
4. Workload input adapter for allow-listed in-game interactions, state verification, exact-tick waits, per-observation world cloning/reset, and completion validation.
5. Warm-up/interleaved repetitions, quality checks, statistics, comparison UI and report export.
6. CurseForge support using a separate trusted pinned resolver.
7. Server health/throughput and network workload adapters.
8. Automated tests for plan resolution, pack writing, Prism import, cancellation, recovery, fixture input/reset contracts, and camera reproducibility.

## Build and verification

The earlier process-observation commit passed Windows Actions restore, build and portable publish. The latest repository provisioning changes are being validated by Windows Actions. Actual Prism CLI import, Minecraft startup, WMI detection and graceful-close behavior still require interactive Windows smoke testing.

\n## 2026-12-30 follow-up — Import Plans and Procedures\n\nA feature branch, `work/import-plans-procedures`, introduces the next architecture slice:\n\n- `mcbench/import-plan/v1` models plan metadata, target version, up to 64 candidates, per-candidate runtime/mod configuration, ordered Procedure invocations, candidate subsets, warm-up/measured repetitions, ordering seed, time budget, and result formats.\n- `mcbench-procedure/v1` models versioned workloads, runtime targets, declared capability requirements, typed actions, and optional hashed world fixtures.\n- `ProcedureRegistry` imports data-only ZIP packages, rejects unknown files / unsafe paths / symlinks / unsupported actions / unknown capabilities, verifies fixture SHA-256, stages installation, and keeps versions immutable.\n- `ProcedureCapabilityCatalog` distinguishes host capabilities that are implemented from those still planned. A valid plan with missing capabilities is explicitly non-runnable.\n- `ImportPlanService` validates references and runtime compatibility. `ImportPlanCompiler` expands steps into a deterministic sequential schedule with warm-up and paired-randomized or candidate-major ordering.\n- The WPF UI imports Procedure packages, loads or selects Import Plans, validates them, and previews the compiled schedule. The old process-observation plan remains a legacy path.\n\nThe initial workload catalog maps all requested areas: MineBench static/terrain/entity rendering; Fabric server chunk generation/entity AI/block entities/redstone; Horizon multiplayer and chunk delivery; Calcite server work; and packet-bandwidth measurements for PulseNet comparisons. This catalog is roadmap metadata only; it does not claim those runtime adapters exist.\n\n**Not yet implemented:** executing the new compiled schedule, provisioning the new candidate model, MineBench/PresentMon lifecycle, fixture interaction/camera controls, first-party Fabric server control mod/harness, Horizon and Calcite process adapters, network clients and packet counters, and cross-workload result analysis. Do not label any of those workloads as executable until an end-to-end test produces validated raw artifacts.\n