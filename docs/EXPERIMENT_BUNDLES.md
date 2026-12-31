# Experiment Bundles and Adapter Packages

## Purpose

An Experiment Bundle is a transport archive that installs a matched Adapter Package, Procedure package, Import Plan, and fixture files in one operation. The components remain separate objects after installation and keep their own IDs, versions, hashes, and validation rules.

The bundle importer delegates to the Adapter Package Registry, Procedure Registry, and Import Plan Service. It does not create a fourth workload format.

## Bundle layout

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

The component manifests are independently versioned. For the current convention, adapter and Procedure IDs are <bundle-id>.adapter and <bundle-id>.procedure; their versions match the bundle version. The Import Plan ID matches the bundle ID and references the contained Procedure version.

## Separate imports

The application exposes separate controls for Adapter Package import, Procedure import, and Import Plan selection/validation. The Import Experiment Bundle operation installs the related parts together and selects the included plan.

Individual component imports remain useful for debugging or updating one part. The combined bundle is the normal distribution format.

## Installation and trust

Archive paths are checked for traversal, duplicate entries, and symbolic links. Component and bundle manifests are parsed with unknown JSON properties rejected. Fixture SHA-256 hashes are verified by the Procedure Registry. Companion artifacts must be declared in the adapter manifest and match their SHA-256.

The bundle importer stages its temporary component archives, imports each component through its owner registry, validates the plan, and rolls back newly installed component versions if a later step fails. The installed bundle retains its original source ZIP and verifies its hash when enumerated.

Adapter Package import does not load arbitrary JARs into MCBench or execute imported DLLs/scripts. The application activates only reviewed, compiled host integrations with an exact supported host ID and compatible version. The Prism/Fabric Control Bridge JAR is installed as a mod in an MCBench-managed Minecraft instance; MCBench communicates with it through a run-scoped authenticated loopback API. Unknown host IDs do not receive runtime routes.

## Current piston smoke-test bundle v0.2.0

Fastest-Piston-Extender-Control-Smoke-Test-0.2.0.mcbundle.zip contains:

- Adapter Package piston-extender-smoke.adapter v0.2.0, including the compiled Fabric 26.3 Control Bridge JAR.
- Procedure piston-extender-smoke.procedure v0.2.0.
- One-candidate Import Plan piston-extender-smoke.
- The original hash-pinned Minecraft 26.3 Fastest piston extender world fixture.
- An exact Fabric API dependency in the candidate plan: Modrinth project P7dR8mSH, version Zns5SSRA (0.166.2+26.3).

The Procedure sequence is:

1. Wait for the Minecraft client and run-scoped bridge to be ready.
2. Open the existing save named Fastest piston extender.
3. Verify the selected fixture identity and the lever at (24, -32, 118).
4. Confirm the lever is powered=false.
5. Position the integrated-server player at a safe adjacent location within normal interaction reach.
6. Wait 20 seconds of elapsed wall-clock time.
7. Toggle the lever through Minecraft's normal client block-interaction path.
8. Poll for and assert powered=true.

The runtime adapter restores a fresh copy of the immutable fixture before launching the game. If the target block, initial state, bridge version, world fixture, safe position, or final state does not match, the execution fails instead of silently continuing.

## Expected UI and run flow

1. Import the v0.2.0 bundle. The app displays the separate Adapter Package, Procedure, fixture, and Import Plan.
2. Configure PrismLauncher.exe and the desired Prism data profile.
3. Select Provision / resume Prism candidates. MCBench creates a new managed Prism instance containing Minecraft 26.3, Fabric Loader 0.19.5, the pinned Fabric API, and the verified bridge JAR. It verifies mod hashes and saves a separate provisioned plan snapshot containing the Prism instance ID.
4. The application registers the reviewed Prism/Fabric runtime adapter when the expected v0.2.0 Adapter Package is installed. Run Import Plan becomes available after the candidate instance is provisioned and its ID is present in the selected plan.
5. Run the plan. MCBench stages the fresh world copy, launches the exact Prism instance, runs the action sequence, and requests a normal client close.

Provisioning a second time with the assigned managed instance ID verifies and reuses it; it should not generate another plan snapshot. Older v0.1 instances do not have the Control Bridge or the MCBench ownership marker. The v0.2 plan intentionally starts with no Prism instance ID, so it creates a fresh managed candidate instead of modifying the older instance.

## Scope and limitations

This is a control smoke test, not yet a performance benchmark. It verifies that MCBench can provision a compatible client, open the world, inspect a block, wait in real time, perform a normal lever interaction, observe the resulting state, and close the client. It does not report piston throughput, game ticks, FPS, frame time, CPU/GPU load, or network metrics. The Fabric bridge and desktop host passed CI compilation/tests; the full Minecraft run still needs validation on the target Windows/Prism installation.
