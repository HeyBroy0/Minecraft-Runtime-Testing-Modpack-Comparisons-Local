# Requested workload matrix

This document separates the workload being measured, the runtime used to execute it, the candidate optimization being compared, and the measurement provider. An integration name in this table is not proof that the adapter is implemented.

| Requested workload | Procedure family | Candidate/runtime | Required measurement and correctness signals |
|---|---|---|---|
| Static rendering | MineBench rendering | Fabric client; baseline and candidate mod lists | Frame-time distribution, FPS/1% and 0.1% lows where supported, GPU time when available, focus/VSync validity, identical static scene |
| Terrain rendering | MineBench rendering | Fabric client; MineBench fixed flight/terrain scenes | Same camera path, render settings, warmed chunks, frame-time distribution and presentation telemetry |
| Entity rendering | MineBench custom rendering suite | Fabric client; custom suite companion for controlled entity scene | Fixed entity types/counts/positions, visibility and camera state, client frame pacing; keep separate from AI simulation |
| Chunk generation | Fabric server workload | Fabric dedicated server; Smooth Server candidate mod list | Unique chunks actually generated, generation completion acknowledgements, seed/region, elapsed time, server CPU/tick impact; restore a clean world between runs |
| Entity AI | Fabric server workload | Fabric dedicated server; mod candidates | Fixed entity population and task mix, completed AI/pathfinding work, tick duration and CPU; avoid treating entity count alone as AI throughput |
| Hopper/block entities | Fabric server workload | Fabric dedicated server; mod candidates | Fixed inventories/routes, items moved, successful transfer count, block-entity update work, tick duration and CPU |
| Redstone | Fabric server workload | Fabric dedicated server; mod candidates and immutable redstone fixtures | Pulse/update counts, exact state transitions, completion time, tick duration and fixture reset verification |
| Multiplayer simulation | Horizon or Fabric server harness | Dedicated server plus controlled clients/bots | Connected clients, simulation actions completed, tick health, client process and network metrics; report simulated bots separately from real clients |
| Chunk delivery/network traffic | Horizon/Fabric/Calcite server and client harnesses | Server plus controlled network clients | Requested/delivered chunk counts, bytes per direction, delivery latency/throughput, RTT, client/server CPU and server tick impact |
| Packet bandwidth | MCBench network measurement procedure | Fabric/Horizon/Calcite server with controlled clients | Bytes and packets by direction, throughput, message-size distribution, connection count, RTT percentiles, loss/retry where observable |

## Integration roles

- **MineBench** is the client workload engine. Its built-in suites cover repeatable rendering cases, and its extension API can support custom suites such as a controlled entity-rendering scene. PresentMon is a separate Windows presentation collector, not the workload.
- **Smooth Server** is an optimization candidate. MCBench still needs its own controlled workload harness and direct work counters; installing Smooth Server does not create the benchmark.
- **Horizon** is a separate Minecraft runtime with its own client and server. Its benchmark driver needs an adapter that owns that runtime's lifecycle; it must not be treated as a Prism/Fabric mod.
- **Calcite** is a separate server runtime. It needs a server adapter and compatible workload protocol. Cross-engine comparisons must use an equivalent workload and account for runtime-specific setup.
- **PulseNet** is an optimization candidate for the packet/network tests. It is not the measurement provider; packet and byte counters plus controlled clients must measure its effect.

## Comparability constraints

1. Keep static/terrain/entity rendering distinct. Terrain rendering includes camera movement and chunk/scene work; static rendering does not.
2. Keep entity rendering distinct from entity AI. Rendering measures client-side scene work; AI measures server-side simulation.
3. Keep chunk generation distinct from chunk delivery. Generation creates world data; delivery sends existing data over the network.
4. Keep packet bandwidth distinct from application throughput. Bytes/sec alone does not reveal latency, packet rate, or gameplay work completed.
5. Keep loopback and LAN results in separate groups. Loopback measures a local transport path; it is not a Wi-Fi/LAN measurement.
6. Use matched worlds, seeds, settings, entity populations, client counts, and network profiles. Reset worlds or fixture copies between independent observations.
7. Preserve raw observations and invalid-run reasons. Never silently omit failed setup, incomplete work, focus loss, or missing telemetry.

## Current implementation state

**Implemented host foundation:** Import Plan and Procedure schemas, strict data-only package verification, capability inventory, deterministic schedule compilation, runtime/workload/measurement adapter contracts, a duplicate-safe adapter registry, integration preflight, and a sequential execution coordinator with run budgets, cancellation, graceful shutdown, artifact verification, and JSON/CSV result output. Measurement providers are declared at workload scope and run concurrently around the first-to-last `run-*` action span. The WPF UI exposes a guarded Run Import Plan action.

**Not yet implemented:** the registry is intentionally empty. There are no actual Prism/Fabric, MineBench, PresentMon, Fabric server-harness, Horizon, Calcite, or packet-metrics adapters registered in this build, so Import Plans remain non-runnable. The workload definitions in `procedures/catalog.json` are a roadmap, not runnable Procedure packages. Do not label any benchmark workflow complete until its runtime, workload engine, measurement provider, fixture handling, and end-to-end outputs are implemented and tested.
