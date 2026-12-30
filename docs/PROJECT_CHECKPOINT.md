# Project checkpoint — 2026-12-30

## Snapshot

**Project:** MCBench — portable, local-first Minecraft benchmark and mod-configuration comparison workbench.

**Target:** Windows 11 x64, Minecraft 26.3, Fabric Loader, Java 25, Prism Launcher.

**Current implementation:** repository-pinned YAML plan loading, automatic Modrinth-to-Prism instance provisioning, SHA-512 mod verification, a bounded process-observation runner, a data-only module importer, JSON/CSV outputs, SQLite persistence, and Windows portable packaging. A first workload-fixture documentation catalog now specifies reproducible world controls, reset behavior, camera contracts, and measurement scope.

## Implemented

- WPF .NET 10 app and portable Data/ workspace.
- YAML plan parsing with duplicate-key rejection, 1 MiB plan limit, typed validation, and bounded process-observation settings.
- Public raw GitHub plan loading pinned to a full commit SHA. Local plan copy has a source URL/commit/SHA-256 provenance sidecar.
- Automatic Prism provisioning for Minecraft 26.3 / Fabric via generated Modrinth .mrpack archives.
- Exact Modrinth project/version ownership and compatibility validation; required dependencies are followed only when the dependency has an immutable version ID.
- Prism installs Minecraft, Fabric and selected mod files into MCBench's portable Prism profile.
- MCBench verifies exact Minecraft/Fabric component versions plus every mod file's size and SHA-512. Unexpected mod JARs block use.
- Zero-mod variants are supported for clean baselines.
- Existing Prism instances are reused only after verification; no existing instance is overwritten or deleted.
- Disk-space preflight requires the mod payload plus a 3 GiB Minecraft/libraries reserve. Runtime requires at least 2 GiB available physical memory before launch and stops gracefully below 1 GiB.
- Partial provisioning records assigned instance IDs in a local checkpoint plan for retry.
- The process observer refuses to start while another Minecraft Java client is running, detects the target instance's Java process through WMI, samples CPU and working-set memory, and asks the game window to close normally.
- JSON/CSV outputs, a frozen plan snapshot, SQLite run metadata, and SHA-256 artifact hashes.
- Module ZIP import restricted to small root-level text manifests/docs. No executable plug-ins are loaded.
- Workload fixture documentation standard at `workloads/README.md`, including input/action, reset, camera, migration, and measurement requirements.
- Fastest piston extender runbook and descriptive YAML fixture manifest with exact lever/block positions and tick timings.

## What is measured today

The process observer measures Prism-launch-to-Minecraft-Java-process detection and early-start CPU/working-set memory. It does not measure title-screen readiness, FPS, frame-time percentiles, 1% lows, GPU usage, tick rate, server throughput, network performance, or steady-state gameplay.

MineBench client workload coordination, PresentMon capture, camera control, lever interaction, fixture reset automation, and structured in-game result import remain future work. The piston fixture YAML is descriptive only and is not an executable MCBench plan.

## World fixture migration note

The supplied `Fastest piston extender.zip` source archive has SHA-256 `50f7ab904c2b6c249d2e11edd8b89f31746088c59aeed550ad69cb21958054da`. Its `level.dat` identifies the world as Minecraft 1.19.4 / data version 3337. Minecraft 26.3 uses data version 5023 and the post-26.1 world-folder layout. The original archive must remain immutable; create a working copy, open and save it in Minecraft 26.3, then record the new archive hash and verify the old-world warning is gone. Do not suppress the warning by changing only the version tags.

The fixture runbook records the lever at `(24, -32, 118)), the diamond block path from `(24, -30, 16)` to `(24, -30, 116)`, one-tick extension, 6–8 tick hold (8-tick default for repeatability), and 300-tick retraction. The exact stationary camera pose remains to be recorded. The user reports an approximately half-second freeze during extension; this is a measurement target to quantify, not a guaranteed result.

The archive migration and post-upgrade control checks have **not** been executed in this development environment. Keep the fixture status at `needs-world-migration` until a 26.3-saved copy passes the runbook validation.

## Repository plan workflow

1. Commit a YAML plan in a public GitHub repository using docs/REPOSITORY_INSTRUCTIONS.md.
2. Pin the raw GitHub URL to a full 40-character commit SHA.
3. Load that plan in MCBench.
4. Provision instances. MCBench resolves Modrinth versions and dependencies and imports one .mrpack per variant through Prism.
5. Verify the resulting instances and run using the generated local plan.

Java 25 must already be installed and selected in Prism. MCBench does not install or select the JDK in this build.

## Safety boundaries

- Maximum 4 variants, 100 resolved mod files, 256 MiB per file, 2 GiB total payload, dependency depth 8, and 200 version nodes.
- 30-minute provisioning and benchmark budgets.
- Sequential execution and one Minecraft process at a time.
- Existing Prism instances are never overwritten/deleted. Partial provisioning is preserved and resumable.
- No arbitrary repository scripts, shell commands, external executable paths, or executable module packages.
- Third-party mods are executable code. Use reviewed, pinned releases in disposable instances/worlds.

These measures reduce MCBench-induced resource contention but cannot guarantee that a game, mod, driver, JVM, or OS cannot crash.

## Remaining work

1. Java runtime provisioning and automatic verification of selected Java major.
2. MineBench client workload coordination and structured result import, including a fixture-triggered piston case.
3. PresentMon capture/parsing for FPS and frame-time distributions, GPU/focus telemetry, plus camera state and camera-path orchestration.
4. Workload input adapter for allow-listed in-game interactions, state verification, exact-tick waits, per-observation world cloning/reset, and completion validation.
5. Warm-up/interleaved repetitions, quality checks, statistics, comparison UI and report export.
6. CurseForge support using a separate trusted pinned resolver.
7. Server health/throughput and network workload adapters.
8. Automated tests for plan resolution, pack writing, Prism import, cancellation, recovery, fixture input/reset contracts, and camera reproducibility.

## Build and verification

The earlier process-observation commit passed Windows Actions restore, build and portable publish. The latest repository provisioning changes are being validated by Windows Actions. Actual Prism CLI import, Minecraft startup, WMI detection and graceful-close behavior still require interactive Windows smoke testing.
