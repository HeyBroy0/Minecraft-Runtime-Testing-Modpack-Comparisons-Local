# Experiment Bundles and Adapter Packages

## Purpose

An Experiment Bundle is a transport archive that installs a matched set of independently versioned Adapter Packages, a Procedure package, an Import Plan, and any declared fixture files in one operation. The bundle itself is not a workload format. After installation, each component remains in its own registry and retains its own ID, version, and integrity checks.

## Bundle format versions

- **v1** remains supported for existing bundles containing exactly one Adapter Package, declared by `adapterManifestPath`.
- **v2** supports 1–16 independently versioned Adapter Packages, declared by `adapterManifestPaths`. Their IDs and versions do not need to match the enclosing bundle ID/version.

The Procedure, Import Plan, and fixture paths are common to both versions. In either version, the Import Plan ID must equal the enclosing bundle ID and at least one plan step must reference the contained Procedure.

## v1 layout (single adapter)

```text
experiment.mcbundle.zip
├── bundle.json
├── README.md
├── adapter/
│   ├── adapter.json
│   └── artifacts/<adapter-id>.jar
├── procedure/
│   └── procedure.json
├── plan/
│   └── import-plan.yaml
└── fixtures/
    └── <fixture-id>.zip
```

## v2 layout (multiple adapters)

```text
experiment.mcbundle.zip
├── bundle.json
├── README.md
├── adapters/
│   ├── <adapter-name-a>/
│   │   ├── adapter.json
│   │   └── artifacts/<adapter-id-a>.jar
│   └── <adapter-name-b>/
│       ├── adapter.json
│       └── artifacts/<adapter-id-b>.jar
├── procedure/
│   └── procedure.json
├── plan/
│   └── import-plan.yaml
└── fixtures/
    └── <fixture-id>.zip
```

Example v2 `bundle.json`:

```json
{
  "schema": "mcbench/experiment-bundle/v2",
  "id": "experiment-id",
  "version": "1.0.0",
  "name": "Experiment name",
  "publisher": "Publisher",
  "description": "Bundle description",
  "adapterManifestPaths": [
    "adapters/runtime/adapter.json",
    "adapters/tick-actions/adapter.json"
  ],
  "procedureManifestPath": "procedure/procedure.json",
  "importPlanPath": "plan/import-plan.yaml",
  "fixturePaths": []
}
```

Each adapter manifest independently declares the JAR path as `artifacts/<adapter-id>.jar`. Within the enclosing bundle, that artifact is stored beside its manifest directory, for example `adapters/runtime/artifacts/<adapter-id>.jar`. Adapter IDs must be unique within one bundle.

## Installation and integrity

The importer checks archive paths for traversal, duplicate entries, and symbolic links. It rejects undeclared files. Component manifests are deserialized with unknown JSON properties rejected. Adapter companion artifacts are verified by the Adapter Package Registry; Procedure fixture files are verified against their declared SHA-256 hashes.

The importer stages each component and delegates installation to the Adapter Package Registry and Procedure Registry. If an exact ID/version is already installed, it reuses that component only when the installed manifest matches the bundled manifest and the installed artifacts/fixtures still pass registry integrity checks. A conflicting manifest is rejected; an installed package is never overwritten. It validates the Import Plan before saving it, stores the original bundle ZIP, and rolls back only package versions newly installed by the current import if a later step fails.

Adapter Package import never loads arbitrary .NET assemblies or scripts into MCBench. Only reviewed, compiled host integrations with recognized host integration IDs can be activated. Companion Fabric JARs are installed as mods in MCBench-managed Prism instances, with their hashes verified.

The application reports all included Adapter Packages after import. Run eligibility remains separate: the required host integration/action routes must be registered, and every Prism candidate must resolve in the selected Prism data profile.

## Fastest piston extender — modular v0.3.0 bundle

The modular retraction test is a v2 bundle with two independently versioned adapters:

| Component | ID | Version | Responsibility |
|---|---|---:|---|
| Primary Control Bridge | `piston-extender-smoke.adapter` | `0.2.0` | Prism/Fabric client lifecycle, world opening, block reads/interactions, player positioning, and graceful close |
| Supplemental tick adapter | `fabric-game-tick-wait` | `0.1.0` | Adds only the `wait-game-ticks` action |
| Procedure | `piston-extender-cycle.procedure` | `0.3.0` | Opens the pre-existing save and performs the 9-tick / lever-toggle / 300-tick retraction sequence |
| Import Plan | `piston-extender-retraction` | — | Selects the existing managed Prism candidate and the v0.3.0 Procedure |

The bundle uses these component paths:

```text
bundle.json
README.md
adapters/control-bridge/adapter.json
adapters/control-bridge/artifacts/piston-extender-smoke.adapter.jar
adapters/game-tick-wait/adapter.json
adapters/game-tick-wait/artifacts/fabric-game-tick-wait.jar
procedure/procedure.json
plan/import-plan.yaml
```

This Procedure intentionally declares **no fixture**. It reuses the save `Fastest piston extender` from the successful earlier control run. Its initial conditions are that the lever at `(24, -32, 118)` is powered and the diamond block is at the extended endpoint `(24, -30, 116)`. The Import Plan pins the Prism instance ID recorded in the earlier run.

That means the bundle contains every component required to execute the *retraction Procedure*, but it is not a fresh-machine reproduction package: the referenced MCBench-managed Prism instance and its saved world must already exist in the selected Prism profile. The original v0.2 fixture archive was not present among the files available when this bundle was assembled, so it is not represented as a bundled fixture. It must not be replaced by a synthetic world.

The action routing expected from a successful run is:

- Control Bridge: `wait-client-ready`, `open-singleplayer-world`, `assert-block`, `position-player-for-block`, `interact-block`, and final graceful close.
- Tick adapter: both `wait-game-ticks` actions (9 ticks before the lever toggle, then 300 ticks afterward).

The coordinator records the handler ID and version on every action result, allowing a completed run to demonstrate which adapter handled each action.

## Earlier v0.2 smoke-test bundle

The earlier `Fastest-Piston-Extender-Control-Smoke-Test-0.2.0.mcbundle.zip` was a v1 single-adapter bundle containing the primary Control Bridge, the v0.2.0 control Procedure, its Import Plan, and the original Minecraft 26.3 world fixture. Its successful run created the existing save reused by the v0.3.0 retraction Procedure.

The v0.2.0 bundle remains a valid v1 import format. V2 is additive and does not change how existing v1 archives are read.

## Expected import and run flow

1. Import the v2 `.mcbundle.zip`. MCBench installs both Adapter Packages independently, installs the Procedure, validates and selects the Import Plan.
2. Configure PrismLauncher.exe and select the Prism data profile containing the previously provisioned managed instance.
3. Use **Verify assigned Prism candidates**. The provisioner verifies the instance ownership marker and installed components, then stages/verifies both companion JARs.
4. Inspect the Import Plan validation dialog. It should report both integrations available and the candidate instance present in the selected Prism profile.
5. Run the plan. The primary Control Bridge owns the client lifecycle and normal controls; the supplemental adapter owns only the game-tick wait actions.

If the old save is absent, the Procedure should fail its starting assertions. It does not silently restore or replace the world.

## Scope and limitations

This is a control and timing correctness test, not a calibrated performance benchmark. It checks game-tick waits and block-state transitions but does not measure TPS, piston operation throughput, FPS, frame time, CPU/GPU load, or network metrics.
