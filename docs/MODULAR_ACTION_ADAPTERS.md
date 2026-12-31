# Modular Runtime Action Adapters

## Why a second adapter type exists

A Minecraft runtime needs exactly one lifecycle owner for a given runtime target. The Prism/Fabric runtime adapter provisions/verifies a selected instance, launches the Java process, establishes the authenticated in-game session, and closes it gracefully.

That lifecycle adapter should not become a monolith containing every possible action. A separate runtime action adapter can contribute one or more typed actions to an already registered runtime without taking over process lifecycle.

The registry therefore has two separate ownership rules:

- One `IBenchmarkRuntimeAdapter` owns each runtime target, such as `prism-fabric-client`.
- Multiple `IRuntimeActionAdapter` implementations may contribute distinct action IDs to the same runtime target. Each action/runtime pair has one owner. Duplicate action claims are rejected.

A supplemental action adapter can use only a narrow extension channel that the lifecycle session explicitly exposes. It cannot launch another Minecraft process or send arbitrary commands.

## Game Tick Wait extension

The first example is the Fabric Game Tick Wait adapter:

| Part | Identity | Responsibility |
|---|---|---|
| Existing runtime | `prism-fabric-client-control` v0.2.0 | Prism lifecycle, world opening, block read/interact, player positioning, graceful close |
| Supplemental action adapter | `fabric-game-tick-wait` v0.1.0 | Implements only `wait-game-ticks` |
| Fabric companion | `mcbench_game_tick_adapter` v0.1.0 | Exposes the integrated-server tick counter |
| Procedure action | `wait-game-ticks` | Requests a bounded number of completed game ticks |

The C# action adapter implements `IRuntimeActionAdapter`. The existing Prism session implements `IRuntimeExtensionSession`, which exposes a restricted endpoint:

- Extension ID: `game-ticks`
- Method: `GET`
- Path: `/v1/ticks`
- Request body: none

All other routes are rejected. The endpoint is loopback-only, uses the same random per-run token as the parent Control Bridge session, and verifies the matching session and companion version before use.

The Fabric companion subscribes to the integrated-server `END_SERVER_TICK` event and increments a monotonic counter once per completed server tick. It does not estimate ticks from elapsed time or assume 20 TPS. It is inert unless the parent runtime stages `config/mcbench-control/game-ticks.json` for a run.

The action adapter samples the counter, sets a target of starting count + requested ticks, and polls until the counter reaches that target. It returns:

- requested tick count;
- starting tick count;
- target tick count;
- ending tick count;
- observed tick delta;
- wall-clock time spent waiting.

The completion contract is **at least N completed integrated-server ticks**. The observed delta is recorded because OS scheduling or client polling may allow the counter to advance beyond the target between samples. A timeout or a stopped/resetting server fails the action.

## How the coordinator composes them

Preflight checks an action against the workload-engine registry, then the supplemental action-adapter registry, then the lifecycle adapter's own supported actions. At execution time the same routing order is used. The action result records the actual handler ID and version, so a result can demonstrate that `wait-game-ticks` was handled by `fabric-game-tick-wait` while all surrounding actions were handled by `prism-fabric-client-control`.

The add-on package is imported separately from the existing runtime package. During Prism provisioning, the provisioner resolves both reviewed packages and installs both JARs as regular Fabric mods. Existing MCBench-managed instances can receive the new JAR after their ownership marker and existing component hashes have been verified. An unmarked/manual Prism instance is not modified.

## Piston retraction Procedure

`Piston-Extender-Retraction-Procedure-0.3.0.zip` intentionally contains no world fixture. It extends the persisted save created by the successful v0.2 control run, where the lever was left powered on.

The associated Import Plan references the existing managed Prism instance ID from `Results.zip`. Its sequence is:

1. Open `Fastest piston extender`.
2. Retry until the lever at `(24, -32, 118)` is observable and `powered=true`.
3. Verify the diamond block is at the extended endpoint `(24, -30, 116)`.
4. Position the player within normal interaction reach.
5. Wait for at least 9 completed integrated-server ticks.
6. Toggle the lever off using the original Control Bridge's normal block interaction route.
7. Wait for at least 300 further completed integrated-server ticks.
8. Verify the lever is off and the diamond block is at `(24, -30, 16)`.

The retry timeout on `assert-block` addresses the earlier observation where the world was open but the target block was briefly reported as `minecraft:void_air`. It does not hide a persistent problem: if the expected block/state never becomes visible before the timeout, the Procedure fails.

## Adding another action adapter

A future adapter should follow the same small contract:

1. Add a dedicated capability and action schema/validation if the action needs new parameters.
2. Implement an `IRuntimeActionAdapter` for one or a few specific action IDs.
3. Reuse the already-running `IBenchmarkRuntimeSession`; add only an explicitly allowed extension route if the action needs new in-game observations.
4. Register the adapter after its lifecycle runtime exists.
5. Add isolated unit tests for the action implementation and a composition test proving the original runtime remains registered.
6. Pin any Fabric companion JAR in a separately versioned Adapter Package with its hash and host integration ID.
7. Run CI builds/tests and then a real Minecraft smoke test before advertising the action as production-ready.

Do not create another runtime adapter for the same `prism-fabric-client` target just to add one action.
