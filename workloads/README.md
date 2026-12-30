# Workload fixture documentation standard

This folder defines the operator and automation contract for Minecraft worlds used as benchmark fixtures. A world that requires an input, interaction, camera setup, or reset must have its own runbook and machine-readable descriptive manifest before it is admitted to a benchmark campaign.

These files are **specifications, not executable MCBench plans**. The current desktop runner does not yet drive in-game controls, move the camera, or execute MineBench workloads.

## Required fixture layout

Use one directory per fixture:

```text
workloads/
  README.md
  <category>/
    <fixture-id>.md
    <fixture-id>.yaml
```

The Markdown runbook is authoritative for humans. The YAML manifest mirrors stable identifiers, exact coordinates, timing, preconditions, expected end states, measurement domains, and automation requirements so a future adapter can validate them without parsing prose.

## Required runbook sections

1. **Identity and provenance** — stable fixture ID, purpose, world filename, source, source archive SHA-256, license/permission notes, Minecraft edition/version, loader/mod requirements, and the version in which the world was last actually saved. Record source and upgraded hashes separately.
2. **Compatibility and migration** — world data version and save layout, whether migration is required, exact upgraded game version, backup procedure, and post-upgrade validation. Never make a world appear current by editing only its version tags.
3. **Preconditions** — required mode/difficulty, commands or permissions only when genuinely needed, loaded chunks, simulation distance, gamerules, weather/time, entity state, required mods, spawn/login state, and any fixture reset/clone procedure.
4. **Controls and inputs** — every required control's block/entity type, exact XYZ coordinate, interaction method, initial state, expected state transition, minimum/maximum timing, and whether the input is manual or automated. Do not rely on labels or approximate locations.
5. **Test procedure** — deterministic ordered steps, warm-up, trigger point, measurement interval, cooldown, reset interval, repetitions, and randomized/pairing policy. Distinguish game ticks from wall-clock time.
6. **Expected observations and validity checks** — expected block/entity state, exact completion point, counts/acknowledgements where available, timeout/failure conditions, and criteria that invalidate rather than merely flag a run.
7. **Camera and client presentation** — explicitly declare either a stationary camera or a scripted camera path. For a stationary view, record XYZ, yaw, pitch, FOV, render distance, simulation distance, perspective, and visibility/focus requirements. For a path, record ordered waypoints, orientation, movement speed, interpolation, dwell durations, and start/end triggers. If culling is under test, define the object visibility/occlusion states and distances.
8. **Measurement contract** — separate client rendering/frame pacing, client process resources, integrated/dedicated server tick health, world-generation work, and network traffic. State which metrics are captured, by which tool, and what is not measured. Do not use one domain as a proxy for another.
9. **Recovery and reset** — how to return to the exact initial state, how to recover after a timeout or interrupted run, and when to discard the working copy and clone the immutable source again.

## Automation rules

- Inputs must use an explicit, allow-listed interaction (for example, interact with a lever at a fixed block coordinate); do not make a fixture manifest a general-purpose command or script runner.
- Every automatic action needs a precondition and a postcondition. A toggle must verify the lever's starting state before clicking; blindly toggling an unknown state is not deterministic.
- Time-based waits must state the unit. A delay in ticks is not a promise of the same wall-clock duration under server lag.
- Keep one pristine source world and create a fresh working copy for each independent observation or paired block. Never let one candidate inherit another candidate's post-test world state.
- The same world bytes, settings, camera state, and input sequence must be used for baseline and candidate arms.
- Record the source archive hash, upgraded-world hash, and any per-run reset/clone identity with the result.
- Do not treat a world as benchmark-ready until migration, reset, input, completion, and camera checks have passed on the target Minecraft version.

## Camera policy

A camera path is part of the workload, not presentation polish. If camera motion is not implemented by the client harness, the runbook must say so and specify a reproducible manual camera setup. Manual camera runs must be marked as operator-driven and should not be mixed with automated results.

For entity rendering:
- A stationary view is valid for a fixed visible population and stable scene.
- A culling workload needs an explicit route or scripted visibility transitions, with distances, occluders, and expected visible populations defined.
- Entity AI/server simulation must be measured separately from entity rendering; visible entities alone do not establish how much AI work was completed.

For redstone and moving-block workloads, use a stationary, fully framed view where possible so camera movement does not confound the input-induced frame-time spike. If the full mechanism cannot fit in one view, define fixed camera segments and the trigger/reset protocol for each segment.

## Status labels

Use one of these states in each manifest:

- `needs-world-migration` — source world has not yet been saved by the target version.
- `needs-validation` — upgraded copy exists but control/reset/camera validation is incomplete.
- `ready-manual` — operator procedure validated; inputs or camera are manual.
- `ready-automated` — input, camera (if applicable), reset, and completion validation are automated and tested.

A document or manifest by itself never implies the fixture is runnable by the current MCBench build.
