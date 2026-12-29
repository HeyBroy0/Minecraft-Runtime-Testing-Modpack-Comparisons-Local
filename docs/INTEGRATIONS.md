# Candidate integrations

This page separates reusable tools from MCBench-owned code. The target is Windows 11, Minecraft 26.3, Fabric, and Java 25.

## Recommended integrations

### Prism Launcher
Use Prism's documented command line and portable data-root option. Let Prism own authentication, Minecraft metadata, instances, and launcher configuration. MCBench should not implement a launcher.

### MineBench
- Target: Fabric 26.3 client.
- Use: fixed camera paths and standardized render scenes.
- Capture its JSON/CSV output and correlate it with PresentMon samples.
- MineBench itself is AGPL-3.0-or-later; its separate API is MIT. Keep it as an independently installed Minecraft mod.

### PresentMon
- Target: Windows 11.
- Use: frame presentation events, CPU/display frame durations, and latency metrics.
- Prefer the console collector and machine-readable output for unattended capture.
- Do not assume all GPU hardware telemetry is available on every driver.

### spark
- Target: server and client diagnostics, with a compatible 26.3 Fabric artifact.
- Use: health metrics, tick monitoring, and short CPU profiles.
- Treat detailed profiling as a separate diagnostic pass because profilers can perturb a benchmark.

### Carpet
- Target: Fabric 26.3.
- Use: controlled tick operations, /tick warp, test setup, and scripted in-game controls.
- Scarpet can express game-side workload setup without giving a plan arbitrary host operating-system command execution.
- Fake players are a useful server-side simulation aid, but not a substitute for real network clients.

### Chunky
- Target: Fabric 26.3.
- Use: repeatable chunk-generation throughput tests and pre-generation experiments. The current release line includes a 26.3 Fabric build.
- Record its version, task shape, radius, worker/concurrency settings, seed, and starting world state.
- Restore a clean copy of the world between repetitions; otherwise the benchmark mostly measures already-generated chunks.
- Chunky is GPL-3.0-only. It is an optional mod installed into local test instances, not copied into the MCBench repository.

### JDK Flight Recorder
- Target: Java 25 runtime.
- Use: JVM CPU, allocation, GC, thread, and runtime events.
- Start/stop recordings with JFR/JDK tooling and store .jfr files beside each run.
- The JDK includes JFR tooling. The default recording configuration is intended for low-overhead collection; the profile configuration is more detailed and can perturb short benchmarks. Keep settings consistent.

### LibreHardwareMonitor
- Target: Windows 11.
- Use: CPU/GPU temperatures, clocks, utilization, fan and sensor readings where the hardware exposes them.
- The .NET library targets .NET 10 and is licensed under MPL-2.0. Some sensor access requires administrator privileges or hardware drivers.
- Integrate as optional telemetry. Do not make the whole app require elevation; unavailable sensors should be recorded as unavailable.
- Verify sensor support on the Pavilion Aero before treating any value as authoritative.

## Useful adjacent projects

### Packwiz
A Git-friendly TOML modpack manifest and CLI. It can complement Prism by keeping exact mod versions, side-specific options, file hashes, and pack metadata in version control. It can import/export Modrinth and CurseForge pack formats. It is not a GUI launcher and its own documentation says it is not designed as a GUI mod-file manager. Recommended use: let MCBench read a Packwiz lock/manifest as one way to define a variant, then create the runnable Prism instance.

### Modrinth API
Use the official API to resolve project IDs, exact version IDs, supported Minecraft versions, loaders, dependencies, and download URLs. Store the resolved version IDs and SHA-256 values in the experiment manifest. Do not resolve a floating latest version at execution time after the plan has been frozen.

### CapFrameX
A useful independent Windows tool for manually checking frame-time results. It combines PresentMon capture with charts and hardware monitoring. MCBench should capture PresentMon data directly instead of depending on CapFrameX as a runtime component; use CapFrameX as a cross-check during development.

### MCMark
A deterministic benchmark concept worth studying, but the documented project release targets Forge 1.20.1, so it is not a direct runtime dependency for this Fabric 26.3 project.

## First implementation priority

1. PresentMon CLI capture and CSV parser.
2. JFR recording lifecycle and result attachment.
3. Optional LibreHardwareMonitor sensor sampling.
4. MineBench client-run orchestration and result import.
5. Carpet + Chunky + spark based server workload harness.
6. Custom Fabric server/network test module only where these tools do not provide controlled measurements.

## Not in the first milestone

- Automated mod resolution/installation
- Automated Java provisioning
- Automatic server world provisioning/reset
- MineBench launch and results import
- PresentMon capture and parsing
- spark/JFR profile lifecycle
- Server and network Fabric modules
- GitHub plan synchronization and uploads
