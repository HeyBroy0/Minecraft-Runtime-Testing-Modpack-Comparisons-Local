# Import Plans

Import Plans are the experiment definition consumed by MCBench. They are declarative YAML files; they select candidate instances, installed Procedure packages, workloads, repetition counts, warm-ups, ordering, and result formats. They do not contain implementation code.

The current schema is `mcbench/import-plan/v1`, described by [import-plan.schema.json](../schemas/import-plan.schema.json). A starter example is [import-plan-rendering-example.yaml](../plans/import-plan-rendering-example.yaml).

## Structure

- `plan`: stable ID, display name, and description.
- `target`: Minecraft 26.3 and Java 25; an exact Fabric Loader version is required when any candidate uses a Prism/Fabric runtime.
- `candidates`: named configurations to compare. A candidate has one runtime type, an optional Prism instance ID, and its own exact Modrinth mod list when it is a Fabric candidate.
- `steps`: ordered Procedure invocations. Each step selects a Procedure ID/version, one of its workload IDs, a candidate subset, measured repetitions, warm-up repetitions, and whether a fresh fixture copy is required before each execution.
- `execution`: sequential execution, candidate ordering, deterministic random seed, time budget, and invalid-observation policy.
- `results`: requested local formats and an upload flag. Upload is not implemented and remains opt-in.

A step with an empty `candidateIds` list means all candidates. Use explicit IDs to select a subset for a particular workload. Every selected candidate must use a runtime declared by the workload.

## Candidate runtimes

| Runtime | Purpose |
|---|---|
| `prism-fabric-client` | Fabric client workloads such as MineBench rendering |
| `prism-fabric-server` | Fabric dedicated-server workloads and mod comparisons |
| `horizon-client` | Horizon's separate client runtime |
| `horizon-server` | Horizon's separate dedicated-server runtime |
| `calcite-server` | Calcite's separate dedicated-server runtime |

A candidate's `mods` list is only valid for a Prism/Fabric candidate. It must use exact Modrinth version IDs. Horizon and Calcite are separate runtimes and are not installed as Prism mods. The same conceptual modpack comparison can be represented by linked client/server candidates with the same candidate label and corresponding pinned configurations.

## Repetition and ordering

- `warmupRepetitions` are executed but excluded from measured statistics.
- `repetitions` are measured observations per selected candidate.
- `paired-randomized` executes one paired block at a time and shuffles candidate order within each block using `randomSeed`. This reduces systematic order/thermal bias.
- `candidate-major` completes all warm-ups and measured repetitions for one candidate before moving to the next.
- Procedure steps are chained in YAML order. Each step completes before the next begins.
- MCBench's initial policy is sequential. Parallel execution must be explicitly designed for a workload where concurrency itself is being measured; it is not a general default.

The scheduler expands every invocation before execution, making the planned operation count reviewable. Current validation limits are 64 candidates, 100 procedure steps, 100 measured repetitions and 20 warm-up repetitions per step, and 50,000 expanded executions. These are input-safety limits, not a claim that a single desktop can finish such a campaign within a practical period.

## Validation versus execution

The app currently validates Import Plans against installed Procedure definitions and compiles a deterministic schedule preview. A plan can be **valid but not runnable** when an action requires a host adapter that is not implemented. The UI lists those missing capabilities. Importing a package does not silently skip unsupported operations and does not make them executable.

Import Plan validation and scheduling do not yet provision v1 candidate mod lists, start arbitrary runtimes, execute in-game actions, or collect the requested benchmark measurements. Those are separate runtime-adapter milestones. The existing process-observation runner remains a legacy path and measures startup/CPU/working-set only.

## Example

See [plans/import-plan-rendering-example.yaml](../plans/import-plan-rendering-example.yaml). Import the matching Procedure package first; the example is not expected to validate until that exact package version is installed.
