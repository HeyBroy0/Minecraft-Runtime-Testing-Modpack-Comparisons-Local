# Procedure packages

A Procedure is a versioned, installable workload definition. It tells MCBench **what sequence to run**, which runtime and fixture it requires, which measurements are expected, and what conditions make an observation valid. It is not a script or plug-in.

The manifest schema is [procedure.schema.json](../schemas/procedure.schema.json). Every package contains one `procedure.json` at its root and may include `README.md`, `LICENSE` / `LICENSE.txt`, and immutable world assets under `fixtures/`.

## Package layout

```text
my-procedure.zip
  procedure.json
  README.md                 # optional
  LICENSE                   # optional
  fixtures/
    my-world.zip            # optional; must be declared and hashed
```

Every fixture must be declared in `procedure.json` with an ID, exact package-relative path, SHA-256, Minecraft version, and optional data version. The importer verifies every fixture hash before installation, stores packages under `Data/Procedures/<id>/<version>/`, and verifies installed fixture hashes whenever it discovers installed packages. Installed versions are immutable; import a new version rather than replacing one.

Current package bounds: 512 MiB compressed, 2 GiB expanded, 64 entries, 1 MiB manifest, 256 KiB documentation per file, 1 GiB per fixture, 32 fixtures, 100 workloads, and 256 actions per workload.

## Trust boundary

Procedure packages are data-only. The importer rejects arbitrary nested directories, paths outside the declared fixture location, symlinks, duplicate entries, unknown package files, and executable content. In particular, a package cannot add a JAR, DLL, EXE, native library, PowerShell/Python/shell script, JavaScript, or arbitrary Minecraft command.

A workload consists of typed actions from the fixed host action catalog plus optional workload-level measurement-provider declarations. Action fields are typed and bounded; free-form command strings are not supported. Each action maps to a named capability implemented by MCBench or by a reviewed execution adapter. Unknown actions and unknown capabilities fail validation.

This is deliberate: an AI-authored package can combine capabilities already supported by MCBench, but it cannot silently install a new executable code path into the desktop app. A future third-party adapter system would need an explicit signing, permission, sandboxing, review, and update model. It is not part of this initial Procedure format.

## Supported action vocabulary

| Action | Required fields / purpose |
|---|---|
| `wait-client-ready` | Bounded `timeoutSeconds` |
| `clone-world-fixture`, `verify-world-fixture`, `restore-world-fixture` | Declared `fixtureId` |
| `assert-block` | Exact x/y/z and namespaced `expectedBlock`; optional state |
| `interact-block` | Exact x/y/z, expected block/state, resulting state |
| `assert-entity-count` | Namespaced `entityType` and bounded `expectedCount` |
| `wait-game-ticks` | Bounded `ticks` |
| `set-camera-preset` | Named `cameraPreset` |
| `run-minebench-suite`, `run-minebench-custom-suite` | Named `suiteId` |
| `run-fabric-server-workload` | Named `scenarioId`; optional bounded duration |
| `run-horizon-client-benchmark`, `run-horizon-server-benchmark` | Named `scenarioId` |
| `run-calcite-server-benchmark` | Named `scenarioId` |
| `orchestrate-network-clients` | Bounded client count and duration |

All action handlers are currently marked planned unless their capability catalog entry explicitly says implemented. Importing an action definition does not imply its handler exists.

## Workload measurement providers

Measurement providers are declared at workload scope in the optional `measurements` array, not as sequential actions. Example:

```yaml
measurements:
  - provider: presentmon
    profile: frame-pacing
```

Supported provider IDs are `presentmon`, `jfr`, `spark`, and `network-traffic`. Every declaration must have a known provider capability listed in `requiredCapabilities`. The provider must also support the target runtime and named profile.

The coordinator starts all declared providers immediately before the first `run-*` workload-engine action and stops them after the last. This lets PresentMon capture MineBench's actual rendering interval. Warm-up repetitions do not start measurement sessions. Raw provider artifacts and typed metrics are attached to the corresponding execution; warm-up results remain in raw JSON but are omitted from measured `metrics.csv`.

The `network-traffic` provider additionally requires `topology` (`loopback` or `lan`) and `durationSeconds` (5–600). Its workload must include `orchestrate-network-clients` with bounded client count, duration, and payload size. This keeps the traffic generator and measurement collector as separate integration responsibilities.

## Capability model

The capability catalog is code-owned in `ProcedureCapabilityCatalog.cs`. Packages may require known capabilities but cannot register or replace them. On discovery, MCBench compares each workload's requirements with the current host catalog and reports missing capabilities. A procedure with pending capabilities can be installed and inspected, but an Import Plan using it is not runnable.

## Authoring workflow

1. Create `procedure.json` using [procedure.schema.json](../schemas/procedure.schema.json).
2. Give the Procedure and every workload/action/fixture a stable ID.
3. List all runtime targets and capabilities required by the actions.
4. Use only the typed action vocabulary; do not embed shell commands, chat commands, or executable paths.
5. Add each world fixture under `fixtures/` and calculate its SHA-256.
6. Add a README explaining workload intent, controlled work, reset behavior, expected states, metric definitions, and invalidation rules.
7. Zip the package with the manifest at the archive root, then import it in MCBench.
8. Build an Import Plan that references the exact Procedure ID/version and selected workloads.

Changing implementation behavior requires a reviewed MCBench adapter/capability release. Changing only the workload sequence, parameters supported by the action contract, or fixture data requires a new Procedure package version.
