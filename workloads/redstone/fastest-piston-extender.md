# Fastest piston extender — operator and benchmark guide

## Fixture identity

| Field | Value |
|---|---|
| Fixture ID | `redstone.fastest-piston-extender` |
| Category | Redstone / piston / moving-block burst |
| Active world archive | `Fastest piston extender(1).zip` |
| Original archive | `Fastest piston extender.zip` |
| Edition | Java Edition |
| Target test version | Minecraft 26.3 |
| Active archive size | 4,272,951 bytes |
| Active archive SHA-256 | `7b5a55339aa69f4a3c1d4bb69ab1d79c80447de87589515db117d76fcbe77c4a` |
| Active `level.dat` version | 26.3; data version 5023 |
| Original archive SHA-256 | `50f7ab904c2b6c249d2e11edd8b89f31746088c59aeed550ad69cb21958054da` |
| Original `level.dat` version | 1.19.4; data version 3337 |
| Fixture status | `needs-validation` |

The new upload is the active 26.3 fixture. Inspection of its compressed `level.dat` confirms `Version.Name=26.3` and `DataVersion=5023`. Its archive also contains the updated world-folder layout. The original 1.19.4 archive remains separate and immutable for provenance; do not use it for new 26.3 benchmark runs.

The user reports that the machine behaves the same in 26.3, with the same lever, block coordinates, and timings. That operator confirmation is recorded here. The archive metadata has been inspected in this workflow, but I have not independently launched the world or operated the lever in Minecraft.

## Version and archive handling

Migration is no longer outstanding for the active fixture archive. Keep both archives:

- **Original source:** `Fastest piston extender.zip`, SHA-256 `50f7ab904c2b6c249d2e11edd8b89f31746088c59aeed550ad69cb21958054da`.
- **Active 26.3 fixture:** `Fastest piston extender(1).zip`, SHA-256 `7b5a55339aa69f4a3c1d4bb69ab1d79c80447de87589515db117d76fcbe77c4a`.

The active fixture should be treated as immutable. Create a fresh working copy for each independent observation or paired comparison block. Record the active fixture hash in every run result. If it is ever opened and saved again, compute and record the new archive hash rather than silently replacing the provenance value.

## Physical controls and expected behavior

The input is a **lever block** at the following exact block coordinate:

| Purpose | XYZ |
|---|---|
| Control lever | `(24, -32, 118)` |
| Diamond block start | `(24, -30, 16)` |
| Diamond block end | `(24, -30, 116)` |

The diamond block travels 100 blocks along the Z axis.

### Lever ON — extension phase

1. Confirm the lever is OFF and the diamond block is at `(24, -30, 16)`.
2. Toggle the lever ON once.
3. The diamond block reaches `(24, -30, 116)` after **exactly 1 game tick**, according to the fixture specification and user confirmation.
4. Record the trigger event, completion tick, client frame-time trace, and available server tick telemetry.

### Hold before retraction

The machine needs **6–8 game ticks** after activation before the lever may be toggled OFF. Use **8 ticks** as the deterministic default for benchmark runs. Do not shorten this interval to chase a faster cycle.

### Lever OFF — retraction phase

1. After the 8-tick hold, toggle the lever OFF once.
2. The diamond block returns to `(24, -30, 16)` over **300 game ticks**.
3. Wait for the full 300-tick interval and verify the block is back at its start position before another repetition.

At the normal 20 TPS reference rate, one tick is nominally 50 ms, the 8-tick hold is nominally 400 ms, and 300 ticks is nominally 15 seconds. Those are conversions for interpretation only: lag changes wall-clock duration. Record both tick counts and wall-clock elapsed time.

## Repeatable run procedure

For each independent observation:

1. Create a fresh working copy from the active 26.3 fixture archive. Do not reuse a world left in an unknown state by a previous run.
2. Confirm the world has loaded the mechanism's chunks, the lever is OFF, and the diamond block is at the start coordinate.
3. Apply the same client settings, camera pose, render distance, simulation distance, window size, and focus state for every comparison arm.
4. Capture a short idle reference period before touching the lever.
5. Toggle ON once. Mark the input event and the one-tick expected completion.
6. Hold for 8 ticks.
7. Toggle OFF once. Mark the retraction start and observe the 300-tick return.
8. Confirm the diamond block is back at the start and the lever is OFF. Save/close the working copy or discard it and clone again before the next independent observation.

If the lever's initial state, block start position, expected extension, or reset result cannot be verified, mark the run invalid. Do not attempt to recover by repeatedly toggling the lever; discard that working copy and start from the immutable active fixture archive.

## What this workload is intended to measure

This fixture is designed to expose the cost of a short, dense redstone/piston update burst and the visible client stall that may coincide with it. The user reports that the PC can freeze for roughly half a second during extension; treat this as an observation to quantify, not as an expected benchmark result.

Capture and report these dimensions separately:

- **Client frame pacing:** PresentMon frame-time distribution, high-percentile/max frame time, and the timing/length of any presentation gap around the extension event. MineBench can provide its normal client workload metrics, but a dedicated piston trigger/correlation case still needs to be implemented.
- **Client resources:** CPU and working-set memory during the event. GPU telemetry where available.
- **Integrated-server health:** tick duration/MSPT and whether the trigger causes a long tick. A client frame stall alone does not prove the server tick was slow.
- **Workload correctness:** one successful extension, correct 100-block destination, valid 8-tick hold, completed 300-tick retraction, and restored initial state.

Use the same measurement tools and event window for baseline and candidate. Keep diagnostic profiling (for example, a detailed JFR/Spark session) separate from primary timing runs if its overhead could alter the result.

## Camera contract

Use a **stationary camera** for the first version of this test. It should frame the lever and the diamond block's full 100-block travel path without moving during the trigger or retraction. Camera motion would introduce an avoidable confound into the frame-time spike.

The supplied information does not specify an exact camera XYZ/yaw/pitch. Before a formal comparison, choose a view that shows the full path and record its XYZ, yaw, pitch, FOV, perspective, render distance, simulation distance, window dimensions, and focus/visibility state in the run metadata. Keep that pose identical across all runs. If one view cannot show the full path, define fixed camera segments and capture the same segments in the same order for every run; do not improvise camera movement during the timed interval.

The current MCBench build does not automate camera placement or movement. Until a camera adapter exists, this is an operator-controlled setup and must be marked as such.

## Automation contract

The future client workload adapter should expose only these fixture-specific actions:

- Verify lever state is OFF.
- Verify the diamond block is at the start coordinate.
- Interact once with the lever at `(24, -32, 118)`; verify ON.
- Wait 8 game ticks.
- Interact once with the same lever; verify OFF.
- Wait 300 game ticks.
- Verify the diamond block returned to the start coordinate.

The adapter must use state checks rather than blind toggles. It must stop and mark the observation invalid if a precondition or postcondition fails. It must not send arbitrary chat commands or scripts supplied by the world manifest.

**Automation status:** specified, not implemented in the current desktop runner. The current app only performs process observation; MineBench coordination, lever interaction, event correlation, camera control, and structured workload-result import remain future implementation work.

## Known limitations and validation checklist

- [x] Active archive's `level.dat` identifies Minecraft 26.3 / data version 5023.
- [x] Active archive hash is recorded separately from the original 1.19.4 source archive.
- [x] User confirms same machine behavior, block positions, and timings in 26.3.
- [ ] Exact control cycle rechecked from a pristine 26.3 working copy under the benchmark procedure.
- [ ] Camera pose and client settings are recorded.
- [ ] Fresh-world reset is repeatable and recorded.
- [ ] At least one complete automated input/result-validation cycle has passed before this fixture is marked `ready-automated`.

Keep the fixture at `needs-validation` until the camera, fresh-copy reset, and formal run-procedure checks are recorded. It may be run manually for exploratory measurements with the operator noting the camera state, but those runs should not be treated as fully reproducible campaign data.
