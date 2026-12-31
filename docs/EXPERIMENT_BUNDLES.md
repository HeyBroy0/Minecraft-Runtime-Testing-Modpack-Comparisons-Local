# Experiment Bundles and Adapter Packages

## Purpose

An Experiment Bundle is a convenient transport archive that installs a matched Adapter Package, Procedure package, Import Plan, and their fixture files in one operation. The components remain separate objects after installation and keep their own IDs, versions, hashes, and validation rules.

The bundle is not a new execution language and does not bypass the existing registries. Its importer delegates to the Adapter Package Registry, Procedure Registry, and Import Plan Service.

## Bundle layout

A bundle uses these fixed component paths:

```text
experiment.mcbundle.zip
├── bundle.json
├── README.md
├── adapter/
│   └── adapter.json
├── procedure/
│   └── procedure.json
├── plan/
│   └── import-plan.yaml
└── fixtures/
    └── <fixture-id>.zip
```

The component manifests are independently versioned. `bundle.json` identifies the related component manifests and fixture paths. For the current v1 bundle convention, adapter and Procedure IDs are `<bundle-id>.adapter` and `<bundle-id>.procedure`; their versions match the bundle version. The Import Plan ID matches the bundle ID and references the contained Procedure version.

## Separate imports

The application also exposes separate controls:

- **Import Adapter Package** installs a standalone Adapter Package descriptor and any hash-verified companion artifact.
- **Import Procedure ZIP** installs declarative workloads and fixtures.
- **Validate / select Import Plan** selects a local plan after the referenced Procedure is installed.
- **Import Experiment Bundle** installs the related parts together, validates them, and selects the included Import Plan.

Individual installs are useful for updating or debugging a component. The bundle import is the normal path for sharing a complete experiment.

## Installation and trust

All archive paths are checked for traversal, duplicate entries, and symbolic links. Component and bundle manifests are parsed with unknown JSON properties rejected. Fixture SHA-256 hashes are verified by the Procedure Registry. Companion artifacts must be declared in the adapter manifest and match their SHA-256.

The bundle importer stages its temporary component archives, imports each component through its owner registry, validates the plan, and rolls back newly installed component versions if a later step fails. The installed bundle retains its original source ZIP and verifies its hash when enumerated.

An Adapter Package manifest is a descriptor and compatibility declaration. Importing a JAR does not load it into MCBench, launch it, or cause the app to execute imported code. A reviewed host integration must explicitly register the adapter and its routes. This build does not yet register the Prism/Fabric runtime or the Control Bridge, so the piston bundle remains non-runnable even after its candidate instance has been provisioned.

## Current smoke-test bundle

`Fastest-Piston-Extender-Control-Smoke-Test-0.1.0.mcbundle.zip` contains:

- Adapter descriptor `piston-extender-smoke.adapter` v0.1.0.
- Procedure `piston-extender-smoke.procedure` v0.1.0.
- One-candidate Import Plan `piston-extender-smoke`.
- The pinned Minecraft 26.3 `Fastest piston extender` world fixture.

The Procedure contract is intended to: let the runtime adapter stage a fresh copy of the verified fixture before launch, wait until the client is ready, open the existing save, verify the lever at `(24, -32, 118)`, wait 20 seconds of elapsed wall-clock time, position the integrated-server player at a safe adjacent location within normal interaction reach, use the ordinary client block-interaction path to toggle the lever, wait for the powered state to be observed by the client, and verify the result. The runtime adapter receives the verified fixture path and metadata through the new pre-launch `PrepareAsync` context. The selected Fabric Loader version is pinned to 0.19.5, matching the MC 26.3 Fabric integration reference used while preparing this test package.

The first-party Prism/Fabric runtime integration and the Control Bridge companion are being developed as the first runnable workload path. The bridge is inert unless a run-scoped, random-token configuration file is staged in the managed Prism instance. It binds only to loopback, exposes typed operations, uses a normal client block interaction for the lever, and never executes arbitrary Minecraft commands.

## Expected UI result when importing the current smoke-test bundle

1. The bundle import reports one Adapter Package, one Procedure, and one Import Plan.
2. The Experiment Bundles list shows the bundle and its separate component IDs/versions.
3. Adapter Package and Procedure lists show the separately installed components.
4. The included Import Plan becomes selected and its one-execution schedule can be previewed.
5. The **Provision / verify Prism candidates** control is enabled when Prism is configured and the plan contains 1-4 Prism/Fabric client candidates. It creates or verifies the target instances and saves their Prism IDs into a separate `provisioned-<plan-id>-*.yaml` snapshot under `Data/Plans`. The imported bundle plan remains unchanged.
6. The **Run Import Plan** control remains disabled because the Prism/Fabric runtime adapter and in-game action routes are not registered.

Provisioning is preparation only. It does not launch Minecraft, open the world, wait 20 seconds, interact with the lever, or count as a benchmark run. Do not treat successful provisioning or structural validation as a completed Minecraft smoke test.
