# MCBench architecture

## Runtime boundaries

MCBench is the desktop orchestrator. It does not implement a Minecraft launcher, mod downloader, renderer, or JVM profiler from scratch.

- **MCBench desktop app:** validates declarative plans, provisions portable paths, resolves repository instructions, builds a Modrinth pack, coordinates Prism import, runs bounded observations, and stores results.
- **Prism Launcher:** owns Minecraft authentication, instance metadata, assets, libraries, game/loader installation, and launch configuration. MCBench invokes its CLI with a validated instance ID or local .mrpack.
- **Modrinth API:** supplies immutable project/version metadata, compatibility declarations, dependencies, download locations, and file hashes. MCBench uses exact pinned version IDs and does not resolve "latest".
- **Minecraft-side workload modules:** intended to execute deterministic work inside the client or dedicated server and export structured results. These in-game adapters are not implemented yet.
- **Windows Management Instrumentation:** identifies Minecraft Java processes by command-line metadata.
- **SQLite:** stores run metadata and artifact hashes. JSON/CSV files remain under Results.

## Portable workspace

    MCBench/
      MCBench.exe
      Data/
        Tools/Prism/
        PrismData/
          instances/
        Java/
        Plans/
        Modules/<module-id>/<version>/
        Results/<run-id>/
        Cache/GeneratedPacks/
        Logs/
        Database/mcbench.sqlite

Prism is always started with MCBench's Data/PrismData application root. Instances created in a different Prism profile are not visible to this runner.

## Repository plan trust model

- MCBench accepts public raw GitHub YAML URLs pinned to a full 40-character commit SHA. Branch and tag URLs are rejected.
- Downloads are limited to 1 MiB and stored locally with a provenance sidecar containing URL, commit SHA, and plan SHA-256.
- Plans are YAML data mapped to fixed C# models. Duplicate YAML keys are rejected.
- Plans never name a process, executable, command line, script, DLL, native library, or arbitrary download URL.
- Modrinth project IDs/slugs and exact version IDs are resolved through the official API. Version ownership and Minecraft/Fabric compatibility are checked.
- Required dependencies are followed only if a pinned dependency version ID is declared. If a required dependency has no pinned version, provisioning stops rather than guessing.
- Direct mod files must come from HTTPS cdn.modrinth.com and include valid SHA-1 and SHA-512 hashes. Installed JARs are verified by SHA-512.
- Automatic provisioning currently supports Fabric and Modrinth only. CurseForge, floating versions, custom URLs, and unreviewed instructions are not installed.

## Instance provisioning

1. Resolve the exact Fabric Loader version against Fabric metadata.
2. Resolve every variant's direct Modrinth projects and pinned version IDs.
3. Recursively resolve required dependencies to a bounded depth and node count.
4. Generate a local Modrinth .mrpack with the exact Minecraft/Fabric dependencies and approved mod files.
5. Invoke Prism's native importer using MCBench's portable Prism root.
6. Verify Prism's component manifest contains the exact Minecraft and Fabric Loader versions.
7. Verify expected mod JAR names, sizes, and SHA-512 hashes. Unexpected JARs block benchmark use.
8. Save the resulting Prism instance folder IDs into a generated local plan.

Provisioning limits are 2–4 variants, 100 resolved mod files, 256 MiB per file, 2 GiB total mod payload, dependency depth 8, 200 version nodes, and a 30-minute total budget. A variant with zero mods is a valid Minecraft/Fabric baseline.

Provisioning is append-only. Existing instances are never overwritten or deleted. A plan that names an existing managed-profile instance can reuse it only if its Minecraft/Fabric components and full expected mod file set verify. New instance IDs are written into the in-memory plan as soon as Prism creates the instance. If a later step fails, the UI saves a local checkpoint so the operator can resume.

Prism installs the game, loader, and mods. Java runtime installation and selection are not automated; Java 25 must be configured in Prism before benchmarking.

## Implemented execution slice

This build implements one process-observation adapter:

1. Validate that the plan enables only environment.processObservation.
2. Confirm PrismLauncher.exe exists and each variant maps to a distinct, validated instance ID under Data/PrismData/instances.
3. Query WMI for existing Minecraft Java processes. If one is already active, refuse the run to avoid resource overlap.
4. Launch the requested Prism instance and detect a newly created Java process matching that instance's game directory. Process discovery is bounded.
5. Sample process CPU time and working-set memory once per second for 10–120 seconds.
6. Request a normal window close and wait up to 12 seconds. Never forcibly terminate the game.
7. Stop the whole run if the game does not close normally; do not launch the next variant.
8. Write result.json, observations.csv, and a frozen plan snapshot, plus SQLite metadata and SHA-256 artifact hashes.
9. Enforce a 30-minute whole-run budget. Variants and repetitions run sequentially.

This is early-start process telemetry. It is not title-screen readiness, FPS, frame time, GPU utilization, tick duration, throughput, or steady-state gameplay.

## Module package model

Module ZIPs are data-only metadata. They can contain only root-level module.json, README.md, and LICENSE text files within strict size limits. A module can select only a built-in adapter. MCBench never loads assemblies, JARs, scripts, or native code from module archives. Actual new benchmark workloads require reviewed application adapters and, where appropriate, separate Minecraft-side JARs.

## Measurement boundaries

- **Process observer:** launch-to-Java-process detection, average CPU over sample, and average/peak working set. Not FPS, frame time, tick duration, throughput, or GPU utilization.
- **Client rendering:** MineBench workload plus PresentMon frame-presentation telemetry (future).
- **Server health:** tick duration distribution, TPS, CPU, heap, GC and process memory (future).
- **Server throughput:** fixed work completion time; not the same as TPS.
- **Network:** bytes/packets by direction, message-size distribution, RTT percentiles, client count, and server tick impact (future).

These guardrails reduce benchmark-induced contention but cannot guarantee that Minecraft, third-party mods, drivers, or the operating system cannot crash.
