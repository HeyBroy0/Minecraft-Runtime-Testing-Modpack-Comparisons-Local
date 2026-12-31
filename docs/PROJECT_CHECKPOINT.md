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


## 2026-12-30 follow-up — Import Plans and Procedures

The Import Plan / Procedure slice is on `work/safe-benchmark-runner`:

- `mcbench/import-plan/v1` models plan metadata, target version, up to 64 candidates, per-candidate runtime/mod configuration, ordered Procedure invocations, candidate subsets, warm-up/measured repetitions, ordering seed, time budget, and result formats.
- `mcbench-procedure/v1` models versioned workloads, runtime targets, declared capability requirements, typed actions, and optional hashed world fixtures.
- `ProcedureRegistry` imports data-only ZIP packages, rejects unknown files / unsafe paths / symlinks / unsupported actions / unknown capabilities, verifies fixture SHA-256, stages installation, and keeps versions immutable.
- `ProcedureCapabilityCatalog` distinguishes host capabilities that are implemented from those still planned. A valid plan with missing capabilities is explicitly non-runnable.
- `ImportPlanService` validates references and runtime compatibility. `ImportPlanCompiler` expands steps into a deterministic sequential schedule with warm-up and paired-randomized or candidate-major ordering.
- The WPF UI imports Procedure packages, loads or selects Import Plans, validates them, and previews the compiled schedule. The old process-observation plan remains a legacy path.

The initial workload catalog maps all requested areas: MineBench static/terrain/entity rendering; Fabric server chunk generation/entity AI/block entities/redstone; Horizon multiplayer and chunk delivery; Calcite server work; and packet-bandwidth measurements for PulseNet comparisons. This catalog is roadmap metadata only; it does not claim those runtime adapters exist.

**Not yet implemented:** executing the new compiled schedule, provisioning the new candidate model, MineBench/PresentMon lifecycle, fixture interaction/camera controls, first-party Fabric server control mod/harness, Horizon and Calcite process adapters, network clients and packet counters, and cross-workload result analysis. Do not label any of those workloads as executable until an end-to-end test produces validated raw artifacts.


## 2026-12-30 follow-up — hybrid adapter host

The agreed design is now recorded in [INTEGRATION_MODEL.md](INTEGRATION_MODEL.md) and [ADAPTER_DEVELOPMENT.md](ADAPTER_DEVELOPMENT.md): MCBench owns experiment orchestration and result integrity; runtime adapters own launch/control; workload engines own benchmark execution; measurement providers own telemetry; Procedures remain declarative workload/fixture packages. External executable adapters are a separate future package type, never part of Procedure ZIPs.

Implemented on `work/safe-benchmark-runner`:

- Host contracts: `IBenchmarkRuntimeAdapter`, `IBenchmarkRuntimeSession`, `IWorkloadEngine`, `IMeasurementProvider`, and `IMeasurementSession`. Measurement providers are started/stopped around the workload-engine action span, not run sequentially as workload actions.
- `BenchmarkAdapterRegistry` enforces unique runtime/action routing and separates workload-engine actions from measurement actions.
- `ProcedureExecutionCoordinator` performs an integration preflight, invokes the compiled schedule sequentially, applies reset hooks, routes actions, enforces the whole-plan budget, requires graceful shutdown, verifies artifact paths/hashes, and writes raw `result.json` / `execution.json` plus measured `metrics.csv`.
- Import Plan validation now requires a runtime capability for each selected candidate, in addition to each Procedure action's required capability.
- The WPF UI reports registered adapter/engine/provider counts, lists missing integration routes, and has a guarded Run Import Plan action that remains disabled until preflight passes.
- Procedure installation now verifies the stored manifest SHA-256 sidecar as well as every fixture hash. The source ZIP hash is retained as provenance, not treated as publisher authentication.

**Not implemented yet:** this build intentionally registers zero runtime adapters, zero workload engines, and zero measurement providers. Therefore the new coordinator has no runnable Minecraft integrations to dispatch. The legacy process-observation runner remains available separately. The next implementation slice should be a single end-to-end Prism/Fabric client adapter with the MineBench workload engine and PresentMon provider, followed by repeatable fixture controls and then server/runtime adapters.

The prior Windows Actions run for commit `4aa69567e8eee1314c83f1e7f2311785f42ed425` completed restore, build, and portable x64 publish successfully. The current host-contract/coordinator changes require a fresh CI run; do not infer that they compile until that run completes.


## 2026-12-31 follow-up — durable Import Plan run state and core tests

The application now persists Import Plan lifecycle state in the existing SQLite database:

- A run is inserted with `running` status before the execution schedule begins.
- Completion records terminal status, completion time, execution counts, valid-execution count, and warning count.
- On startup, any prior run still marked `running` is changed to `interrupted`. The run directory and raw execution artifacts are retained; MCBench does not attempt to resume a partially completed benchmark automatically.
- The WPF workbench shows the eight most recent Import Plan runs and their status.

A new `tests/MCBench.Tests` project exercises SQLite run-history transitions and adapter-registry routing/duplicate-owner rejection. The Windows Actions workflow now runs these tests after compiling the application and before portable publishing.

**Still outstanding in the core app:** richer live run-state/progress UI, per-execution checkpoint/recovery controls, settings and integration diagnostics, result browsing/export, test coverage for coordinator cancellation and provider cleanup, and automated end-to-end tests with a deterministic runtime. The new tests verify the database and registry foundations only; they do not claim a Minecraft benchmark can run.

**Next validation sequence:**
1. Confirm Windows build, test project restore, and test pass in Actions.
2. Add a deterministic synthetic runtime/engine/provider test fixture and exercise the coordinator end-to-end without launching Minecraft.
3. Add the first reviewed real integration in a small scope (Prism/Fabric client launch and readiness), then a MineBench scene with PresentMon capture.
4. Run a disposable clean-world smoke test, inspect raw logs/metrics, verify graceful shutdown and artifact hashes, then repeat with a second candidate.
5. Only after that, add fixture interaction/camera controls and expand to server/network adapters.


## 2026-12-31 follow-up — Experiment Bundles and Adapter Package import

The WPF workbench now provides separate controls and status displays for Experiment Bundles, Adapter Packages, Procedures, and Import Plans.

- `mcbench-adapter/v1` has a strict Adapter Package manifest and registry. Adapter descriptors are installed by immutable ID/version, with package and manifest SHA-256 integrity records and optional declared companion JAR hash validation. Imported adapter code is **not executed**.
- `mcbench/experiment-bundle/v1` is a unified ZIP transport containing an Adapter Package manifest, Procedure manifest, Import Plan, and declared fixture files. Its importer composes the existing registries, validates component identity/version links and plan references, installs each part, rolls back newly installed components on later import failure, retains the source bundle hash, and selects the included Import Plan in the UI.
- Individual Adapter Package and Procedure imports remain supported. Import Plans can be selected/validated independently after their referenced Procedures are installed.
- Single-candidate plans are now accepted for one-off smoke tests; multi-candidate comparison plans remain supported.
- Procedure action definitions now include opening an existing single-player world and waiting a bounded elapsed real-time interval. The new actions are schema/validation entries only until their runtime handlers are registered.
- New Windows CI tests import a synthetic Experiment Bundle through the same registries and verify the Adapter Package, Procedure fixture, one-candidate Import Plan, and installed bundle registration.

**Verified:** commit `1299208a173d94e38e76ff8eeccad961834a76ad` passed Windows Actions restore, build, application tests, portable x64 publish, and artifact upload. The portable artifact is `MCBench-portable-win-x64`.

**Generated test bundle:** `Fastest-Piston-Extender-Control-Smoke-Test-0.1.0.mcbundle.zip` includes the pinned Minecraft 26.3 world fixture, Adapter Package descriptor, Procedure, and one-candidate Import Plan. Its expected sequence is client readiness → open save → verify lever off → wait 20 wall-clock seconds → normal block interaction → verify lever on.

**Not yet implemented:** the test bundle deliberately has no runnable Control Bridge JAR. The app still has zero registered Prism/Fabric runtime adapters and typed action handlers for world opening, fixture installation/verification, elapsed wait, and block interaction. Therefore its Import Plan should validate and preview, but remain non-runnable. Do not report this as a Minecraft smoke-test pass until the bridge and runtime adapter are built and run on a real instance.


## 2026-12-31 follow-up — pre-launch fixture preparation contract

The runtime adapter lifecycle now has an explicit `PrepareAsync` phase before `StartAsync`. MCBench resolves the installed Procedure's fixtures, verifies their hashes through the Procedure Registry, and supplies a typed fixture-source map (ID, absolute package file path, SHA-256, Minecraft version, data version, and world-folder name) in the execution context. A Prism/Fabric adapter can use this phase to stage a fresh world copy under the candidate instance's `minecraft/saves/` before launching the client. The subsequent Procedure opens that known world after the bridge reports readiness.

The piston smoke-test Procedure expresses fixture selection on the workload, rather than placing the fixture-copy operation after the game has already launched. The test still has no registered runtime implementation; this change establishes the contract only.


## 2026-12-31 follow-up — Import Plan Prism candidate provisioning and import-source pickers

A separate Provision / verify Prism candidates action is now available in the Import Plan workbench.

- The new overload provisions 1-4 `prism-fabric-client` candidates from `ImportPlan` using the existing exact-version Modrinth resolver and Prism .mrpack importer.
- This intentionally does not mark the Prism runtime capability as implemented and does not enable Run Import Plan. It prepares candidate instances independently from Procedure execution.
- New instances are verified against Minecraft 26.3, the pinned Fabric Loader version, and exact mod file hashes. Existing candidate instance IDs are re-verified and reused only when they resolve in the selected Prism data profile.
- The provisioner maps successful Prism instance IDs back into the Import Plan. On partial failure, IDs assigned before the failure are preserved.
- A new local YAML snapshot named `provisioned-<plan-id>-*.yaml` is saved under `Data/Plans`; the original imported bundle plan is not mutated.
- The UI action is available only for 1-4 Prism/Fabric client candidates, Minecraft 26.3, Java 25, a pinned Fabric Loader, and a configured PrismLauncher.exe. It does not support Horizon, Calcite, or dedicated-server candidates.
- Adapter, Procedure, Bundle, and legacy metadata ZIP pickers now open in the user's Downloads folder (falling back to Documents/Desktop) instead of their install destinations.

**Verified:** commit `d94f379b150cde91d60312b874a8c17ef7e85d21` passed Windows Actions restore, build, test, portable publish, and artifact upload. Bundle-import tests also verify provisioned Import Plan snapshots round-trip the Prism instance ID.

**Current next blocker:** the actual Prism/Fabric runtime and Fabric Control Bridge are still not implemented or registered. The new button should let the user verify the Prism instance can be produced from the bundle plan. The Run Import Plan button should remain disabled until the runtime adapter and the client-ready, fixture, world-opening, elapsed-wait, block-inspection, and block-interaction handlers are implemented and tested.


## 2026-12-31 follow-up — first Prism/Fabric Control Bridge and piston smoke test

The first reviewed Minecraft client-control integration is now implemented.

- integrations/fabric-control-bridge builds a Fabric 26.3 client mod mcbench_control_bridge v0.2.0 against Java 25, Fabric Loader 0.19.5, and Fabric API 0.166.2+26.3.
- The bridge is inert unless MCBench stages a per-run configuration. When active it binds an ephemeral port on 127.0.0.1, requires a 256-bit random run token, and exposes typed endpoints for status, opening an existing save, block-state inspection, player positioning for a block interaction, ordinary client block interaction, and normal close.
- PrismFabricClientRuntimeAdapter is a reviewed host implementation for prism-fabric-client. It verifies the candidate is MCBench-managed, checks adapter/bridge/fixture hashes, restores a fresh fixture copy before launch, writes the session configuration, launches the exact Prism instance in the configured data profile, checks bridge ID/version/session identity, and dispatches the v0.2 action set.
- Lever interaction checks the precondition (minecraft:lever, powered=false), uses Minecraft's normal client useItemOn path with an empty hotbar slot and a BlockHitResult, then polls for powered=true. The player-position action verifies the target block and a collision-free adjacent standing location within interaction reach. The adapter requests graceful client shutdown and never force-kills Minecraft.
- The Prism provisioner installs both the hash-pinned Fabric API Modrinth version and the exact bridge JAR into new MCBench-managed instances. It marks an instance as MCBench-managed only after component and mod-file verification. Existing unmarked Prism instances are not modified by the bridge provisioning path.
- The UI registers the reviewed runtime adapter after a matching, hash-verified Adapter Package v0.2.0 is imported. A plan is run-enabled only after candidate instances are provisioned and their IDs are saved to the separate provisioned plan snapshot. Re-verifying an already-assigned managed instance reuses the same snapshot.
- Procedure action schemas/validation now include position-player-for-block; the new v0.2 piston Procedure uses actions supported by the adapter and no longer depends on a post-launch fixture-copy action.

Generated bundle: Fastest-Piston-Extender-Control-Smoke-Test-0.2.0.mcbundle.zip contains the actual compiled bridge JAR, adapter manifest, Procedure, one-candidate Import Plan, and original fixture. The plan pins Fabric API 0.166.2+26.3 (Modrinth project P7dR8mSH, version ID Zns5SSRA).

CI verification: commit 8d2c8c7a54dc0899c071a78bf028f5633f7f9f78 passed the Windows workflow's Fabric 26.3 Gradle build, .NET 10 WPF build, application tests, portable x64 publishing, and uploads of both the app and Fabric Control Bridge artifact.

Scope limit: this is an executable control smoke test, not a piston performance benchmark. It validates client lifecycle and control actions but does not collect piston throughput, tick duration, FPS, frame-time, CPU/GPU, or network performance. CI compiled and tested the software components; the full interactive Minecraft run still requires validation on the target Windows/Prism installation.


## 2026-12-31 follow-up — modular game-tick action adapter and piston retraction Procedure

The first supplemental action adapter now extends the existing Prism/Fabric runtime without registering a second owner for `prism-fabric-client`.

- Added `IRuntimeActionAdapter` and `IRuntimeExtensionSession`. The registry permits a supplemental adapter to claim an action/runtime pair only after the lifecycle adapter for that runtime is registered. Duplicate action claims are rejected.
- The Procedure coordinator routes `run-*` workload actions to workload engines, supplemental action IDs to their action adapter, and remaining typed actions to the runtime session. Each action result records the actual handler ID and version.
- Added `FabricGameTickWaitActionAdapter` v0.1.0 for the single action `wait-game-ticks`. It reads a monotonic integrated-server tick counter through the existing runtime session's restricted extension channel and reports requested/start/target/end/observed-delta metrics. The completion semantics are “at least N completed server ticks”; the observed delta records any overshoot between polls.
- Added the separate Fabric companion project `integrations/fabric-game-tick-adapter`, mod ID `mcbench_game_tick_adapter` v0.1.0. It listens to Fabric's integrated-server END_SERVER_TICK event, exposes only GET `/v1/ticks` on loopback, uses the same run-scoped token/session ID, and remains inert without its own configuration file.
- The parent Prism/Fabric runtime stages a separate game-tick config file and implements `IRuntimeExtensionSession` with a strict allowlist for the extension ID `game-ticks`, GET method, and `/v1/ticks` path. It validates the extension's state file, adapter identity/version, and Minecraft process ID.
- Prism provisioning resolves both reviewed adapter packages. It installs/verifies the core Control Bridge JAR and the optional tick companion JAR into the same MCBench-managed instance. For an existing managed candidate, the additional JAR is copied atomically and SHA-512 verified without replacing a different file. An unmarked Prism instance is not modified.
- Added bounded retry support for `assert-block` via optional `timeoutSeconds` (1–1800). It retries transient `void_air`/unloaded-chunk observations and still fails if the expected identity/state never appears.
- Added unit tests proving the action-adapter registry composes with and does not replace the existing runtime, and that the tick adapter reports the requested/observed tick delta.

**New standalone Procedure:** `piston-extender-cycle.procedure` v0.3.0. It has no world fixture; it reuses the already saved `Fastest piston extender` world and the managed Prism instance ID taken from the successful v0.2 `Results.zip` execution. It verifies the lever is powered, verifies the diamond block is at the extended endpoint `(24, -30, 116)`, positions the player, waits at least 9 completed game ticks, toggles the lever off through normal client interaction, waits at least 300 further completed game ticks, then verifies the lever is off and the diamond block is back at `(24, -30, 16)`.

**Import order for the modularity test:** keep the original Control Bridge Adapter Package installed; import the new Fabric Game Tick Wait Adapter Package separately; import the new Procedure ZIP separately; then select the supplied Import Plan YAML. Verify the assigned Prism candidate to add/verify the supplemental JAR in the same managed instance. The execution records should show `prism-fabric-client-control` as handler for ordinary world/client actions and `fabric-game-tick-wait` as the handler for both `wait-game-ticks` actions.

The tick add-on build and full .NET/Windows workflow are being validated in CI. The live piston cycle has not been run on the user's PC; its final diamond-block state and tick-window behavior still require real Minecraft verification.
