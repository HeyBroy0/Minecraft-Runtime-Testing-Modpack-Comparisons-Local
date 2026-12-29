# MCBench

A portable, local-first Minecraft benchmarking workbench. The first target is Windows 11 x64, Minecraft 26.3, Fabric, and Java 25.

## Status

**Milestone 1 — desktop foundation built; end-to-end benchmark execution is not implemented yet.** The app builds as a self-contained Windows x64 executable and includes portable workspace setup, hardware/environment detection, YAML plan validation, basic Prism Launcher integration, and SQLite schema initialization. It does not yet provision Minecraft instances or mods, execute benchmark workloads, capture telemetry, compare results, or synchronize with GitHub.

See [the current project checkpoint](docs/PROJECT_CHECKPOINT.md) for the verified implementation status, known gaps, design constraints, and recommended next steps.

## Design principles

- **Portable:** keep application data, Prism instances, managed Java runtimes, plans, modules, results, and logs under the `Data/` directory beside `MCBench.exe`.
- **Reproducible:** store exact Minecraft, loader, Java, mod project/version, module, workload, and environment information with each run.
- **Declarative plans:** benchmark plans are YAML data, not arbitrary scripts. A plan cannot run PowerShell, shell commands, or executable code.
- **Extensible:** workload modules are separately versioned packages with a manifest, compatibility declaration, integrity hash, and explicit install approval.
- **Local-first:** no results leave the machine unless upload is explicitly enabled and configured.
- **Comparable:** run repetitions, alternate variants, preserve raw observations, and report medians and spread rather than hiding variance.

## First target

- Windows 11 x64
- Minecraft 26.3
- Fabric Loader
- Java 25
- Prism Launcher (portable data root)
- MineBench for client rendering measurements
- PresentMon for Windows frame-presentation telemetry
- spark, Carpet, and JDK Flight Recorder as optional server-side instrumentation

Server and network benchmark engines are planned as dedicated Fabric modules. Client rendering must remain visible and actively rendering; background/minimized client runs are not considered valid FPS measurements.

## Build

Requires the .NET 10 SDK and Windows.

```powershell
dotnet restore ./src/MCBench.App/MCBench.App.csproj
dotnet build ./src/MCBench.App/MCBench.App.csproj -c Release
./scripts/publish-portable.ps1
```

The publish script creates a self-contained Windows x64 build in `artifacts/portable/`. It does not currently bundle third-party launcher or Java binaries; those are provisioned into the portable workspace.

## Run

1. Start `MCBench.exe`.
2. Choose **Create starter plan** to create a local YAML plan.
3. Choose **Validate plan** to check its schema and workload declarations.
4. Choose **Locate PrismLauncher.exe** and then **Launch Prism** to initialise the managed Prism data root.
5. Use Prism to authenticate and create/import the Fabric 26.3 instances. Automated instance and mod installation is a later milestone.

## Repository layout

- `src/MCBench.App/` — WPF desktop application and portable runtime services
- `plans/` — checked-in example benchmark plans
- `schemas/` — machine-readable JSON schemas
- `modules/` — module catalog and manifest examples
- `docs/PROJECT_CHECKPOINT.md` — authoritative development handoff and next steps
- `docs/` — architecture, integrations, and third-party license notes
- `.github/workflows/` — Windows build workflow

## Benchmark comparability notes

- Server throughput and real-time tick health are separate measurements.
- Loopback networking measures the local TCP/IP and Minecraft packet-processing path, not Wi-Fi/LAN performance.
- Client and server tests run sequentially by default to avoid competing for the same CPU and memory.
- Thermal throttling, focus loss, background load, invalid/missing telemetry, and excessive run-to-run variation must be marked in the result.
- A benchmark result records the benchmark plan commit and all downloaded artifact hashes.

## License and personal use

No license has been added for the original MCBench code yet. Third-party projects retain their own licenses; see [Third-party software and licenses](docs/THIRD_PARTY_AND_LICENSES.md). Private use generally does not trigger GPL/AGPL source-distribution requirements, but publishing or sharing modified copies can. This is a practical summary, not legal advice.
