# MCBench architecture

## Runtime boundaries

MCBench is the desktop orchestrator. It should not implement a Minecraft launcher, mod downloader, game renderer, or JVM profiler from scratch.

- **MCBench desktop app:** validates plans, provisions portable paths, starts external processes, coordinates test state, records measurements, and presents comparisons.
- **Prism Launcher:** owns Minecraft authentication, instance metadata, assets, libraries, and launch configuration. MCBench uses Prism's documented command-line interface.
- **Fabric benchmark modules:** execute deterministic work inside the Minecraft client or dedicated server and export structured result files.
- **External telemetry:** PresentMon captures Windows presentation events; JFR records JVM events; optional hardware telemetry can be added later.
- **SQLite:** stores run metadata, module versions, environment fingerprints, and artifact references. Large raw outputs remain files under Results.

## Portable workspace

The app derives its workspace from its executable directory. It does not write benchmark data into AppData or the user's default Minecraft folder.

    MCBench/
      MCBench.exe
      Data/
        Tools/Prism/       # Prism executable and supporting files, added by user/bootstrapper
        PrismData/         # passed to Prism using -d
        Java/              # managed Java distributions
        Plans/
        Modules/
        Results/
        Cache/
        Logs/
        Database/mcbench.sqlite

Moving the entire directory should preserve paths relative to the application. Settings store the Prism executable path; a later milestone should normalize paths inside the portable root to relative paths.

## Plan and module trust model

- Plans are YAML data deserialized into fixed C# model types.
- Duplicate YAML keys are rejected and plans are limited to 1 MiB.
- Unknown module IDs and workload IDs are rejected by the validator.
- A plan never names an executable, command line, script, DLL, or arbitrary file path.
- Module archives require a manifest, compatible Minecraft/loader declaration, SHA-256 verification, and explicit user approval before installation.
- Downloaded modules are not loaded into the desktop process. Minecraft-side JARs run in the separate Java process managed by Prism.
- GitHub-sourced plans are pinned to a commit SHA and reviewed before execution.
- Uploading is opt-in and disabled by default.

The current implementation validates plan fields and workload identifiers. It does not yet download mods, install modules, launch benchmark instances, or execute tests.

## Execution model

Default mode is sequential:

1. Resolve and freeze mod versions for every variant.
2. Create isolated client and server instances from a known base.
3. Provision or select the pinned Java runtime and Fabric loader.
4. Run warm-up, then measurement windows; record system telemetry.
5. Stop and restore the test instance/world before the next variant.
6. Repeat with interleaved baseline/candidate ordering where practical.
7. Validate raw result files, calculate median and dispersion, and store a manifest.

The network integration suite is a special case: it starts the server and one or more clients concurrently. Loopback tests characterize the host networking stack and Minecraft packet-processing path. They are not a measurement of Wi-Fi or Internet performance.

## Measurement boundaries

- **Client rendering:** MineBench is the in-game workload; PresentMon is external frame-presentation telemetry. Keep the game visible and focused for valid tests.
- **Server real-time health:** tick duration distribution, TPS, CPU, heap, GC and process memory.
- **Server throughput:** fixed amount of work or ticks measured by elapsed time. Do not report this as TPS.
- **Network:** bytes and packets by direction, message-size distribution, RTT percentiles, concurrent connections, and server tick impact.
- **System:** CPU utilization, effective clock/frequency where available, temperature/throttling flags, available memory, process working set, and background load.

A run should be flagged rather than silently accepted when telemetry is missing, the client loses focus, thermal throttling occurs, or repeated measurements disagree beyond the plan's tolerance.
