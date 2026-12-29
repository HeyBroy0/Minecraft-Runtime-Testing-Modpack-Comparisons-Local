# MCBench architecture

## Runtime boundaries

MCBench is the desktop orchestrator. It does not implement a Minecraft launcher, mod downloader, renderer, or JVM profiler from scratch.

- **MCBench desktop app:** validates declarative plans, provisions portable paths, starts Prism, coordinates bounded runs, captures process-level observations, and stores results.
- **Prism Launcher:** owns Minecraft authentication, instance metadata, assets, libraries, and launch configuration. MCBench invokes its command-line interface with a validated instance ID.
- **Minecraft-side workload modules:** intended to execute deterministic work inside the Minecraft client or dedicated server and export structured results. These in-game adapters are not implemented in this build.
- **Windows Management Instrumentation:** used to identify newly started Java processes whose command line matches supported Minecraft launch classes. Failure to inspect process command lines aborts before launch.
- **SQLite:** stores run metadata and artifact hashes. JSON/CSV files remain under Results.

## Portable workspace

The app derives its workspace from its executable directory:

    MCBench/
      MCBench.exe
      Data/
        Tools/Prism/
        PrismData/
        Java/
        Plans/
        Modules/<module-id>/<version>/
        Results/<run-id>/
        Cache/
        Logs/
        Database/mcbench.sqlite

Moving the entire directory should preserve paths relative to the application. Prism settings currently store the selected executable path.

## Plan and module trust model

- Plans are YAML data deserialized into fixed C# model types.
- Duplicate YAML keys are rejected and plans are limited to 1 MiB.
- Variant and Prism instance IDs are validated; process-observation runs are limited to four variants and three repetitions.
- A plan never names an executable, command line, script, DLL, or arbitrary file path.
- Module ZIP packages are limited to 2 MiB and 512 KiB expanded text. Only root-level module.json, README.md, and LICENSE files are accepted.
- ZIP paths, symbolic links, executable file extensions, nested paths, and other payload entries are rejected. The importer reads text entries and writes only approved text files into the portable module directory.
- A module's adapter must be on the desktop application's built-in allowlist. Importing metadata cannot add executable code, load a managed assembly, or run a script.
- Minecraft mod JARs are not module ZIP payloads; users install third-party mods separately through Prism and must review them as executable code in the Minecraft process.
- Uploading is disabled and not implemented.

## Implemented execution slice

This build implements one process-observation adapter:

1. Validate that the plan enables only environment.processObservation.
2. Confirm PrismLauncher.exe exists and each variant maps to a distinct, validated Prism instance ID.
3. Query WMI for existing Minecraft Java processes. If one is already active, refuse the run to avoid resource overlap.
4. Launch the Prism instance and detect a newly created Java process with a supported Minecraft command line. Process discovery is bounded by the plan's timeout.
5. Sample process CPU time and working-set memory once per second for 10–120 seconds.
6. Request normal window close and wait up to 12 seconds. Never forcibly terminate the process.
7. Stop the whole run if the game remains open; do not launch another variant concurrently.
8. Write result.json and observations.csv, plus SQLite metadata and SHA-256 hashes.
9. Enforce a 30-minute whole-run budget. All variants and repetitions run sequentially.

The startup interval is measured from the Prism launch request to detection of the Minecraft Java process. Sampling starts as soon as that process appears. This is early-start process telemetry, **not title-screen readiness or steady-state gameplay performance**.

## Future execution model

The next client benchmark requires a version-pinned in-game workload and telemetry collector. A complete FPS path should launch a manually prepared instance, coordinate MineBench's in-game workload and output, capture PresentMon presentation events, validate focus/visibility, and preserve raw traces. Server and network engines need separate adapters and bounded lifecycle contracts.

Do not add arbitrary host command execution to plans or metadata packages. External tools must be called only through narrowly scoped, reviewed adapters with validated arguments and timeouts. Tests remain sequential by default; concurrency should be enabled only when it is itself the experiment.

## Measurement boundaries

- **Process observer:** launch-to-Java-process detection, average CPU usage over the sample window, average and peak working set. Not FPS, frame time, tick duration, throughput, or GPU utilization.
- **Client rendering:** MineBench workload + PresentMon frame-presentation telemetry (future).
- **Server health:** tick duration distribution, TPS, CPU, heap, GC and process memory (future).
- **Server throughput:** fixed amount of work or ticks measured by elapsed time. Do not report this as TPS.
- **Network:** bytes/packets by direction, message-size distribution, RTT percentiles, client count, and server tick impact (future).

These guardrails reduce benchmark-induced contention but cannot guarantee that Minecraft, a third-party mod, drivers, or the operating system will never crash. Keep backups and use isolated test worlds and instances.
