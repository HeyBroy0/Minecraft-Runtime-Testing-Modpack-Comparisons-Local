# Project checkpoint — 2026-12-29

## Snapshot

**Project:** MCBench — portable, local-first Minecraft benchmark and mod-configuration comparison workbench.

**Initial target:** Windows 11 x64, Minecraft 26.3, Fabric Loader, Java 25, with Prism Launcher as the external instance manager.

**This branch adds:** a first bounded process-observation benchmark, a data-only module package importer, JSON/CSV result files, and SQLite result/artifact persistence. It is a useful runnable vertical slice, not a complete Minecraft performance suite.

## Implemented in this branch

- WPF .NET 10 desktop shell and portable Data/ workspace.
- YAML plan parsing, duplicate-key rejection, size limit, supported-target checks, unique variant / Prism instance ID validation, and bounded process-observation configuration.
- Prism Launcher invocation using argument-list APIs and a restricted instance ID.
- A process-observation runner that launches each variant sequentially, refuses to start if a Minecraft Java process is already running, discovers a new Minecraft Java process through WMI, and samples CPU time and working-set memory.
- Maximum 4 variants, 3 repetitions, 10–120 second sampling windows, 15–180 second launch detection timeout, and 30-minute total run budget.
- Cancellation and completion request a normal window close and wait up to 12 seconds. There is no forced process termination. If a game does not close normally, the run stops before the next variant.
- Module ZIP importer limited to root-level module.json, optional README.md, and optional LICENSE text files. No executable plug-ins are loaded; the adapter must be built into MCBench.
- JSON and CSV run outputs, with run metadata and SHA-256 artifact hashes stored in SQLite.
- Windows GitHub Actions build and portable packaging.

## What the process observer measures

It measures the interval from MCBench's Prism launch request until detection of a supported Minecraft Java command line. Sampling begins when the Java process appears and records process CPU usage plus average and peak working-set memory.

It does **not** measure title-screen readiness, FPS, frame time, GPU use, tick rate, server throughput, network performance, or steady-state gameplay. It also does not install mods or alter worlds. Users must prepare separate Prism instances manually.

## Setup for the current runner

1. Install Prism Launcher and create two separate Minecraft 26.3 / Fabric / Java 25 instances.
2. Set their IDs in plans/fabric-26.3-starter.yaml (baseline and candidate by default).
3. Keep every Minecraft client closed before running.
4. Build and launch MCBench, locate PrismLauncher.exe, validate/select the plan, and run.
5. Inspect Data/Results/<run-id>/result.json and observations.csv.

WMI must be available for command-line process discovery. If WMI cannot inspect Java command lines, the app aborts rather than guessing which Java process belongs to Minecraft.

## Safety limitations

The runner does not create artificial CPU or memory load. It observes a normally launched Minecraft process, enforces a timeout and total run budget, prevents overlapping variants, and never force-kills a process. These controls cannot guarantee that an installed mod, game, driver, or OS cannot crash or consume excessive resources. Use backed-up, disposable test instances and close unrelated Minecraft clients before running.

The module importer accepts metadata only. It does not sandbox or install Minecraft mod JARs. Minecraft mods run in the game JVM and should be treated as executable third-party code.

## Remaining work

1. Implement MineBench client workload coordination and structured in-game result import.
2. Add PresentMon capture/parsing and data-quality flags for focus loss, missing telemetry, throttling, and background load.
3. Provision or clone isolated Prism instances and resolve exact Modrinth / CurseForge versions and hashes.
4. Add server health and throughput adapters with distinct metrics.
5. Add loopback and physical LAN network workloads with correct labeling.
6. Add repeated-run statistics, comparison UI, report export, and automated tests.
7. Add reviewed built-in adapters for future module types. Keep plan files declarative and module packages non-executable.

## Build and verification status

The Windows GitHub Actions workflow is the authoritative build check. The current editing environment does not have the .NET SDK, so compilation and interactive Windows smoke testing have not been performed here. Do not treat a successful CI compile as proof that the Minecraft process-discovery and close lifecycle work correctly on every Prism/Java configuration.
