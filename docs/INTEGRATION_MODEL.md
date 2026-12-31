# MCBench integration and extension model

## Why the current "module" importer is confusing

The legacy **Import metadata profile** feature does not import tools, benchmark engines, measurement collectors, commands, JARs, DLLs, scripts, or executable harnesses. The new Procedure package importer is also data-only, but it accepts typed workload definitions and hashed world fixtures.

Its exact behavior is deliberately narrow:

- Accept a ZIP containing only root-level `module.json`, optional `README.md`, and optional `LICENSE` text.
- Validate a metadata manifest for Minecraft 26.3 / Fabric.
- Accept only an adapter identifier already compiled into MCBench. The only accepted adapter today is `minecraft-process-observer`.
- Store the manifest and package hash under `Data/Modules/<id>/<version>/`.
- Never load the package as executable code.

It can label/select a built-in adapter profile; it cannot add new behavior. The example "community module" uses the same built-in process observer. This is a **metadata-profile importer**, not a general plugin system. The distinction is intentional, but the UI label "Import module ZIP" suggests a broader capability than exists.

## Recommended vocabulary

Use distinct terms for distinct objects. Avoid using "module" as a catch-all.

| Object | What it contains | Who executes it |
|---|---|---|
| **World fixture** | World archive, immutable hash, Minecraft version, setup/reset instructions, coordinates, preconditions, expected states, and camera contract | Minecraft plus a fixture-aware workload adapter |
| **Workload definition** | Deterministic sequence of typed actions, waits, warm-up, measurement windows, expected work, reset, and validity rules | A reviewed execution adapter |
| **Measurement provider** | A named metric source, version, output schema, configuration, and provenance; examples include PresentMon, Spark, JFR, or hardware sensors | A built-in collector or a narrowly scoped external-tool adapter |
| **Execution adapter / harness** | The reviewed implementation that launches a game/server/client, applies inputs, collects signals, and writes structured results | MCBench or a separate, explicitly selected runner |
| **Integration** | A pinned connection to an external tool or service, including its compatibility and capability contract | A dedicated built-in integration |
| **Campaign plan** | A reproducible composition of variants, fixtures, workloads, providers, repetitions, and analysis rules | MCBench scheduler/orchestrator |

A Fabric mod/JAR that runs inside Minecraft is a game-side dependency, not a desktop metadata module. It should be pinned and installed as a Minecraft dependency, or built and reviewed as a first-party companion mod. A standalone binary such as PresentMon is a measurement tool, not a workload definition. A Python server runner is an execution harness, not a fixture.

## Five capability layers

### 1. Fixtures

Fixtures are data, not code. Store a world snapshot and its documentation separately from the engine. Each fixture needs source and active-world hashes, exact Minecraft version/data version, input coordinates, initial and expected state, reset/clone procedure, and camera setup.

The Fastest piston extender is the reference example. Its active 26.3 archive is pinned by SHA-256; its control procedure describes the lever and diamond-block travel. It is not an executable module.

### 2. Workloads

Workloads describe *what work should happen*, not how to run arbitrary commands. Use a versioned declarative schema with typed, allow-listed actions, such as:

- `interact_with_lever` at a named fixture coordinate, with required initial and resulting state;
- `wait_game_ticks` with a bounded integer;
- `assert_block_position` or `assert_entity_count`;
- `start_minebench_suite` from an allow-listed suite ID;
- `start_server_scenario` from a pinned server workload ID.

Each action has a precondition, timeout, postcondition, and invalidation reason. Unknown action types fail closed. The manifest must not accept arbitrary PowerShell, shell, Python, JavaScript, Java class names, executable paths, chat text, or unvalidated command strings.

Where an existing trusted harness needs a specific Minecraft console command, its adapter owns a fixed, reviewed command template and validates typed arguments. The workload YAML selects an operation and parameters; it does not supply free-form commands. This supports controlled Carpet/server operations without turning plans into remote-code execution.

### 3. Measurement providers

Providers produce measurements, not game work. They need explicit metric definitions and provenance.

| Provider | Primary role | Integration shape |
|---|---|---|
| PresentMon | Windows frame presentation and frame-time distributions | Pinned external Windows tool plus output parser |
| MineBench | In-game client rendering workload and benchmark output | Pinned Fabric mod plus client lifecycle/result adapter |
| Spark | Server/client diagnostics where supported | Pinned mod plus bounded report collector; diagnostic runs kept separate when profiling overhead matters |
| JDK Flight Recorder | JVM events, allocation, GC and thread diagnostics | Selected JDK tooling plus recording lifecycle/parser |
| Hardware sensor provider | CPU/GPU clocks, temperatures, power and utilization where available | Supported hardware API/library with sensor identity and sampling metadata |
| Process observer | Process startup, CPU time, and working set | Existing built-in Windows adapter |

One provider cannot stand in for another. Client frame pacing does not prove server tick health; process CPU does not measure FPS; synthetic tick sprint does not measure client networking.

### 4. Execution adapters and harnesses

Adapters are the reviewed code boundary. Initially, they should be compiled into MCBench or run as separately versioned, first-party/approved companion applications with an explicit input/output contract. Each adapter declares:

- target side: desktop, Minecraft client, integrated server, dedicated server, or remote client;
- supported Minecraft/loader/Java/OS versions;
- allowed actions and required capabilities;
- startup, readiness, cancellation, timeout, and graceful shutdown behavior;
- result schema, validity checks, and error semantics;
- source revision, release, license, and SHA-256 hashes for every executable artifact.

Do not execute code from an imported ZIP merely because its manifest claims a capability. A future third-party plugin system would need a separate trust model, permission model, signing/review policy, isolation design, upgrade/uninstall behavior, and tests. It is not the purpose of the current metadata importer.

### 5. Campaign plans

An Import Plan composes validated objects, rather than embedding implementations:

```yaml
campaign:
  target:
    minecraft: "26.3"
    loader: fabric
  fixture: redstone.fastest-piston-extender
  workload: redstone.piston-burst-cycle
  execution:
    adapter: mcbench.client-fixture-driver
    version: "0.1.0"
  measurements:
    - provider: presentmon
      profile: frame-pacing
    - provider: process-observer
      profile: process-resources
    - provider: integrated-server-tick
      profile: tick-health
  repetitions: 5
  reset: fresh-fixture-copy
```

This is an architectural example, **not a currently accepted plan schema**. Every referenced adapter, provider, fixture, and workload must be registered, pinned, and validated before a campaign can run.

## How the two existing repositories fit

### Local MCBench desktop repository

The local WPF app is the Windows desktop orchestrator. Today it provisions pinned Fabric instances through Prism, stores plans/results, and performs a bounded process observation. Its current module importer is data-only and supports only the process observer adapter. MineBench, PresentMon, camera control, fixture actions, and structured client benchmark import are still integration work.

The host-side contracts and sequential coordinator are now implemented. The next integration milestone is the first end-to-end Prism/Fabric client runtime adapter, followed by a MineBench workload engine and PresentMon measurement provider; arbitrary module ZIP execution remains out of scope.

### Dedicated-server harness repository

The separate repository already owns a more developed server execution and analysis path: pinned server pack builds, randomized paired blocks, isolated server processes, workload setup/validation, process telemetry, structured outputs, and paired analysis.

Use that repository as the server-side harness rather than copying its scheduling/analysis engine into a desktop ZIP plugin. A future MCBench integration can submit a validated campaign request through the repository's existing workflow interface and collect its structured artifacts, or call a separately packaged runner with the same contract. The desktop app should own campaign selection and cross-domain report assembly; the server harness should retain server lifecycle, server workloads, and its paired-block analysis until a tested migration proves otherwise.

Current server workload limitations remain visible in the source repository: entity exposure does not directly count AI decisions/pathfinding; the redstone scenario validates observer placement but does not directly count physical pulse/update throughput; force-load and persisted-region deltas are not direct timed chunk-generation event counters. Its current network plan/JSON validator is not a real protocol-aware Minecraft client driver. Do not label those gaps as implemented modules.

## Migration recommendation

1. Keep the current data-only importer isolated and label it clearly as a **metadata profile**. It is not the future tool/harness system.
2. Consider deprecating that importer once plan validation can select the built-in process observer directly; the current package adds no execution capability of its own.
3. Keep `modules/catalog.json` as an **integration inventory** if useful, but track implementation status, target version, license, source revision, exact artifact hash, and contract per entry. A catalog entry is not proof of an integration.
4. Add first-class fixture and workload manifests using the existing workload documentation standard.
5. Implement capability-specific adapters for MineBench, PresentMon, fixture controls/camera, and server-harness dispatch, one at a time.
6. Add external-tool acquisition only through approved official sources and immutable version/hash pins. Keep executable downloads, installation, invocation, and cleanup explicit and separately logged.
7. Only revisit third-party executable plugins if first-party adapters cannot meet a demonstrated need. Imported code must never gain arbitrary command execution or unrestricted file/process/network access.


## Experiment Bundle and Adapter Package importer

The WPF application now accepts a unified Experiment Bundle ZIP or its individual components. A bundle contains `bundle.json`, `adapter/adapter.json`, `procedure/procedure.json`, `plan/import-plan.yaml`, optional documentation, and the fixture files referenced by both manifests.

Bundle import delegates to the existing Adapter Package Registry, Procedure Registry, and Import Plan Service. It validates the three component identities/versions, verifies adapter and fixture hashes, validates that the plan references the contained Procedure, installs each component under its own versioned workspace location, stores the imported plan, and selects that plan in the UI. The application also supports separate Adapter Package import, Procedure import, and Import Plan selection/validation.

Adapter Package installation does not load arbitrary JARs into MCBench. The application recognizes two reviewed host integration IDs. `mcbench.prism-fabric-client-control` registers the single Prism/Fabric runtime lifecycle owner when the v0.2.0 bridge JAR verifies. `mcbench.fabric-game-tick-wait` registers a supplemental action adapter when its separate v0.1.0 tick-companion JAR verifies. Both companions are installed as Fabric client mods in the same MCBench-managed Prism instance; the app talks to them through run-scoped authenticated loopback endpoints.

## Current implementation truth

As of this checkpoint:

- Data-only module metadata importer: implemented.
- Adapter Package and Experiment Bundle import: implemented (versioned component installation, integrity validation, and bundled fixture/plan installation).
- Executable external tool/harness/measurement installer: not implemented.
- Arbitrary command/script import: deliberately unsupported.
- Workload Procedures and fixture manifests: imported and executable for the first Prism/Fabric piston control smoke-test action set.
- Dedicated-server workloads and paired analysis: implemented in the separate repository, with the stated counter/measurement caveats.
- Host adapter contracts, registry, integration preflight, sequential Procedure coordinator, and artifact verification: implemented.
- First-party Prism/Fabric client runtime and Minecraft 26.3 Control Bridge: implemented and registered for the v0.2 piston control action set.
- Supplemental `IRuntimeActionAdapter` registry/routing: implemented. The Fabric Game Tick Wait adapter contributes only `wait-game-ticks` without taking another runtime target.
- Retryable `assert-block` with a bounded timeout: implemented to handle transient target-block/chunk readiness observations.
- MineBench, PresentMon, Fabric dedicated-server, Horizon, Calcite, Spark/JFR, and network measurement adapters/providers: not implemented or registered.


## Current Import Plan / Procedure implementation slice

The local desktop feature branch adds the `mcbench/import-plan/v1` and `mcbench-procedure/v1` models, JSON schemas, a strict Procedure ZIP importer, capability inventory, Import Plan validator, deterministic schedule compiler, and UI for package import / plan validation / schedule preview. The package importer only installs data and fixture archives. The schedule compiler does not launch Minecraft.

The requested integration roadmap is tracked in [WORKLOAD_MATRIX.md](WORKLOAD_MATRIX.md). Client rendering, the first-party Fabric server harness, Horizon/Calcite runtime adapters, fixture interactions, PresentMon, Spark/JFR collection, and real network traffic tests remain adapter work. An Import Plan that references those planned capabilities is validatable but must not be presented as runnable.


## Agreed hybrid design and current host implementation

The architecture decision is to make MCBench the stable orchestration host while keeping runtime control, workload engines, and measurement providers as independent implementations. Procedures describe the work and fixtures; they must not contain the implementation. This allows a Procedure to survive replacement of an external measurement tool or a change to the Minecraft control bridge.

The local app now contains typed interfaces for runtime adapters/sessions, workload engines, and measurement-provider sessions; an adapter registry with one-owner routing; and a sequential Procedure execution coordinator. Providers are declared at workload scope and run concurrently around the `run-*` workload-engine action span. The coordinator preflights all selected candidates and action routes, applies the Import Plan time budget, resets the runtime between executions when requested, routes actions by type, verifies adapter artifacts remain in the execution directory, hashes artifacts, records warm-up/measured status, and writes `result.json` plus `metrics.csv`. Graceful stop confirmation is required before the next candidate starts.

The runtime registry has one lifecycle owner for `prism-fabric-client`; the supplemental action-adapter registry lets additional packages contribute typed operations to that runtime. The Fabric Game Tick Wait adapter is registered only after the base Prism/Fabric runtime exists and its own verified package is imported. The coordinator records the action handler ID/version, allowing a Procedure result to prove that core actions used the base adapter while `wait-game-ticks` used the extension. Workload-engine and measurement-provider registries remain empty for this client test. Other plans remain non-runnable until their own runtime, action, workload-engine, and measurement routes are registered.

See [ADAPTER_DEVELOPMENT.md](ADAPTER_DEVELOPMENT.md) for the development contract, first-party Fabric Control Bridge design, and the later-phase external Adapter Package isolation model.


See [Modular Action Adapters](MODULAR_ACTION_ADAPTERS.md) for the game-tick extension contract and the separate Procedure/Import Plan example.
