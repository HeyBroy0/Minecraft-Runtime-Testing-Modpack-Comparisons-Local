# Adapter and integration development

## Architecture decision

MCBench uses a hybrid architecture. The desktop application owns generic experiment orchestration and safety. Separate, reviewed integrations own runtime-specific control, benchmark execution, and metric collection. Procedure packages remain portable data and fixture bundles; they do not contain executable adapters.

The boundary is intentional: a Procedure should remain unchanged when MCBench replaces PresentMon, updates a Minecraft control bridge, or changes how it launches a dedicated server. It describes the experiment, not the implementation.

## Responsibility split

| Layer | Owns | Examples |
|---|---|---|
| MCBench core | Plan validation, candidate selection, deterministic schedule, serial execution, time budgets, cancellation, validity policy, artifact verification, normalized results | ImportPlanService, ImportPlanCompiler, ProcedureExecutionCoordinator |
| Runtime adapter | Start/readiness/process identity, runtime session, typed game/server controls, reset, graceful shutdown | Prism/Fabric client, Fabric dedicated server, Horizon client/server, Calcite server |
| Workload engine | The benchmark work performed within a runtime session | MineBench suite, custom entity-rendering scene, Fabric chunk/AI/block-entity/redstone harness, Horizon scenario |
| Measurement provider | Time-bounded observations independent of the workload definition | PresentMon, JFR, Spark, packet/byte/RTT collector, hardware sensors |
| Procedure | Stable workload definition, fixture references, typed action parameters, expected results and invariants | Static rendering, terrain flight, entity scene, piston extender, hopper loop |
| Import Plan | Candidate configurations and composition of Procedure invocations, repetitions, warm-ups, and order | Paired randomized mod comparison |

The runtime adapter does not become the workload engine. The workload engine does not become the telemetry provider. A provider must not be mistaken for the source of benchmark work.

## Host-side contracts now in MCBench

The desktop app now defines these host interfaces:

- `IBenchmarkRuntimeAdapter` registers one or more runtime targets. Its `PrepareAsync` hook runs before process launch so the adapter can provision/verify the candidate and stage a fresh copy of the declared fixture. MCBench passes hash-verified fixture paths and metadata in the execution context. `StartAsync` then launches and attaches to the selected runtime.
- `IBenchmarkRuntimeSession` provides the process identity, per-execution reset hook, typed action dispatch, and graceful stop.
- `IWorkloadEngine` handles `run-*` benchmark actions while using the already-open runtime session.
- `IMeasurementProvider` starts a measurement session for a named profile. MCBench starts these sessions immediately before the first `run-*` action and stops them after the last, so telemetry overlaps the benchmark rather than executing afterward.
- `BenchmarkAdapterRegistry` rejects duplicate runtime/action ownership and only registers host-provided implementations.
- `ProcedureExecutionCoordinator` performs preflight, executes the compiled schedule sequentially, enforces run budgets, verifies that reported artifacts stay inside the execution directory, hashes those artifacts, and writes raw JSON plus a measured-observation CSV.

The coordinator records warm-ups but does not start measurement-provider sessions for them; warm-up action/provider results are retained in raw execution records but excluded from `metrics.csv`. Before each scheduled execution, it invokes the runtime adapter's `PrepareAsync` with the installed Procedure's validated fixture source map; only after preparation succeeds does it call `StartAsync` to launch the runtime. For measured executions, measurement sessions bracket the span from the first to last workload-engine action. An invalid observation is retained as raw output and can stop the run according to the Import Plan policy. A runtime session must confirm graceful shutdown before the next candidate is launched. The coordinator does not forcibly terminate a game or server.

**Current implementation status:** the contracts, registry, preflight and sequential coordinator are implemented, but this build registers zero runtime adapters, zero workload engines, and zero measurement providers. Therefore no new Import Plan is runnable yet. The previous process-observation runner remains a separate, legacy path. A contract is not counted as an integration until an actual adapter is registered and passes an end-to-end test.

## First-party Minecraft control bridge

For Fabric workloads, implement a first-party companion mod (working name: **MCBench Control Bridge**) and a corresponding Prism/Fabric runtime adapter.

The bridge should expose only typed operations needed by validated Procedures: readiness, fixture identity, world/fixture state checks, specific block interactions, exact tick waits, entity counts, camera presets/paths, and workload event/counter snapshots. It must not expose an arbitrary console command, shell, filesystem, or class-loading endpoint.

Communication should be restricted to local IPC or loopback, authenticated with a short-lived per-run token, and bound to the selected Minecraft process/session. Requests should carry unique IDs and bounded deadlines. The bridge should return structured state and event acknowledgements rather than forcing MCBench to infer completion from sleeps or log text.

Keep the bridge idle during timed measurement windows unless a measured action requires it. Prefer event-driven acknowledgements and counters over high-frequency polling. Any necessary bridge instrumentation must be identical across compared candidates, and its measurement overhead must be quantified.

The companion mod is executable game code. It must be built from a reviewed source revision, pinned to an exact compatible release and SHA-256, have its license recorded, and be installed as an explicit candidate dependency or managed companion. It is not shipped inside a Procedure ZIP.

## Workload and measurement integrations

### Supplemental runtime action adapters

The runtime lifecycle and individual action implementations are intentionally separable. `IBenchmarkRuntimeAdapter` remains the single owner for a runtime target. The app now also has `IRuntimeActionAdapter`, which may claim one or more typed action IDs on an already registered runtime. The registry rejects duplicate action/runtime ownership and refuses to register an action adapter before its lifecycle runtime exists.

The action coordinator routes in this order: workload engine for `run-*` actions, supplemental runtime action adapter for a registered typed action, then the lifecycle runtime session for its own actions. The result stores the actual action handler ID/version. This lets one Procedure combine operations from cooperating packages while preserving a single Minecraft process/session.

The first implementation is `FabricGameTickWaitActionAdapter` v0.1.0. It implements only `wait-game-ticks` for `prism-fabric-client`. Its separate Fabric mod `mcbench_game_tick_adapter` v0.1.0 subscribes to the integrated server's END_SERVER_TICK event and exposes a monotonic completed-tick counter on a typed, authenticated loopback extension route. The parent Prism/Fabric runtime session only exposes the fixed GET `/v1/ticks` route under extension ID `game-ticks`; arbitrary paths, HTTP methods, and request bodies are rejected.

The action waits for at least N completed server ticks rather than delaying for N/20 seconds. It reports starting/target/ending counters and the actual observed delta, since sampling can occur after the target tick if the client thread is delayed. This is explicitly different from a wall-clock wait.

See [Modular Action Adapters](MODULAR_ACTION_ADAPTERS.md) for the full composition contract and the piston retraction example.

## First registered Prism/Fabric client integration

The first reviewed host integration is PrismFabricClientRuntimeAdapter, paired with the first-party Fabric client mod in integrations/fabric-control-bridge.

The adapter is activated only when MCBench finds the expected Adapter Package host ID, compatible bridge version, and a SHA-256-verified companion JAR. It does not load that JAR into the MCBench process. Instead, the Prism provisioner adds the JAR to a newly created MCBench-managed Minecraft instance alongside the exact Modrinth dependencies pinned by the Import Plan.

The adapter lifecycle is:

1. PrepareAsync verifies that the target Prism instance is MCBench-managed, verifies the installed fixture ZIP hash, restores a clean save copy under minecraft/saves/, verifies the bridge JAR hash, and stages a run-scoped bridge configuration.
2. StartAsync launches the exact named Prism instance in the configured Prism data profile, waits for the bridge state file, verifies bridge ID/version/session ID, and attaches to the Minecraft Java process.
3. Typed Procedure actions call a loopback HTTP API protected by a random per-run token. The server binds only to 127.0.0.1 on an ephemeral port and the mod remains inert when no run configuration is present.
4. The bridge supports client readiness, opening a named existing save, block-state inspection, safe player positioning near a block, and normal client useItemOn interaction. MCBench handles elapsed real-time waits and fixture marker verification.
5. Stop asks the client to close normally and waits for process exit. It does not force-terminate Minecraft if graceful shutdown fails.

For the piston test, the client interaction handler checks the expected lever block and initial powered=false state, requires an empty hotbar slot, invokes the ordinary client interaction method with a BlockHitResult, and polls until the client reports the requested powered=true result. The adapter never directly writes the lever block-state property.

The v0.2 Import Plan pins Fabric API 0.166.2+26.3 (Modrinth version ID Zns5SSRA) because the bridge uses Fabric client lifecycle events. Fabric API and the bridge JAR are installed as separate mod files and both are SHA-512 verified in the Prism instance. The optional game-tick adapter is installed as a separate JAR only when its Adapter Package is imported; the Prism provisioner then adds and verifies both reviewed companion JARs in the same managed instance.

This first Procedure is a control smoke test only. It does not collect piston throughput, tick duration, FPS, frame-time, CPU/GPU, or network performance.

## Client rendering

- The Prism/Fabric runtime adapter owns client startup, title/world readiness, Java process identity, window focus checks, and graceful exit.
- The MineBench workload engine starts a named built-in or reviewed custom suite, waits for the suite's completion signal, and imports MineBench's structured output.
- PresentMon runs independently as a measurement provider around the measured window. It records frame-presentation timing and available GPU timing fields; the parser preserves raw tool output and source version.
- Static rendering, terrain flight, and controlled entity rendering remain distinct workloads. Entity rendering is not entity AI.

### Dedicated server

- The Fabric server runtime adapter owns server provisioning/launch/readiness and the typed bridge/harness session.
- The Fabric server workload engine drives controlled chunk-generation, entity-AI, hopper/block-entity, and redstone scenarios with direct completion counters.
- Spark and JFR are optional providers. Profiled diagnostic runs should be distinct from low-overhead primary throughput runs when their overhead could change the result.
- Keep the existing dedicated-server repository as the owner of its current server setup, scenario execution, and analysis. Connect it through a validated request/result contract or a separately packaged worker; do not duplicate its logic in Procedure data.

### Horizon and Calcite

Horizon client/server and Calcite server are separate runtimes, not Fabric mods. Each needs its own runtime adapter, lifecycle checks, workload engine compatibility, and reproducible output contract. Do not route them through Prism or assume a shared control API.

### Network

A network measurement provider owns packet/byte counts by direction, rates, message-size distributions, RTT, and other observable transport metrics. A separate controlled-client harness owns client count and the traffic pattern. Loopback and LAN campaigns must be reported separately. PulseNet is a candidate under test, not the measurement tool.

## Adapter Package infrastructure

The app now has a separate Adapter Package manifest and registry. It accepts package metadata and, optionally, a specifically declared Fabric companion JAR under `artifacts/<adapter-id>.jar`. It verifies the artifact hash, stores the package by immutable ID/version, records package/manifest hashes, and displays the installed descriptor separately from Procedures and Import Plans.

The Experiment Bundle importer composes the adapter, Procedure, fixture, and Import Plan registries so a related set of parts can be installed in one operation. The same three component types can still be installed separately. Bundle and component manifests are independently versioned; component references are checked before installation is committed.

Adapter Package import does not load JARs into MCBench or execute arbitrary imported assemblies/scripts. The application only activates the explicitly reviewed mcbench.prism-fabric-client-control integration when the expected v0.2.0 companion JAR is present and its declared hash verifies. That known JAR is installed as a Fabric mod in an MCBench-managed Minecraft instance; the host adapter communicates with it through the typed loopback protocol described above. Unknown host integration IDs and arbitrary artifacts do not gain execution routes.

External community adapter execution remains a later phase. If untrusted extension logic is introduced, use a separate constrained worker boundary; do not load imported assemblies in-process or let a worker inherit arbitrary filesystem/process/network access.

Prefer WebAssembly for untrusted extension logic because capabilities can be denied by default. If an integration genuinely requires a native worker process, use a narrow JSON request/response protocol and host-enforced OS isolation (for example, a restricted Windows AppContainer with explicitly granted resources). A Windows Job Object is useful for time/memory/process limits but is not, by itself, a security sandbox. Never load an imported DLL into the MCBench process or allow an imported worker to inherit arbitrary filesystem, process, or network access.

Every executable adapter needs compatibility tests, protocol versioning, cancellation/recovery tests, resource limits, authenticated provenance, uninstall/rollback behavior, and documented licensing before it can be enabled. The first-party Prism/Fabric bridge is built by the repository workflow and has passed CI compilation/tests; an actual Minecraft world run remains to be validated on the target Windows/Prism installation.

## Authoring rule

An AI-created Procedure may select only action types and parameters already implemented by the host. When an experiment needs genuinely new behavior, implement and test the adapter/engine/provider first, register its capability, then publish a Procedure that uses it. Do not add a special case or executable workaround to the Procedure format.
