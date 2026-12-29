# Candidate integrations

This page separates reusable tools from MCBench-owned code.

## Adopt before reimplementing

### MineBench
- Target: Fabric 26.3 client.
- Use: fixed camera paths and standardized render scenes.
- Capture its JSON/CSV output and correlate it with PresentMon samples.
- MineBench itself is AGPL-3.0-or-later; its separate API is MIT. Keep it as an independently installed Minecraft mod.

### PresentMon
- Target: Windows 11.
- Use: frame presentation events, CPU/display frame durations, and latency metrics across graphics APIs.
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

### JDK Flight Recorder
- Target: Java 25 runtime.
- Use: JVM CPU, allocation, GC, thread, and runtime events.
- Start/stop recordings with JFR/JDK tooling and store .jfr files beside each run.
- Keep recording settings consistent between candidate variants.

## Useful adjacent projects

### Packwiz
A Git-friendly TOML modpack manifest and CLI. It can be useful for version-locking mod sets, optional client/server-side mods, importing/exporting packs, and reproducible pack metadata. Prism should remain the main GUI and instance owner; Packwiz is a candidate backend for modpack manifests, not a replacement launcher.

### Modrinth API
Use the official API to resolve project IDs, exact version IDs, supported Minecraft versions, loaders, dependencies, and download URLs. Store the resolved version IDs and SHA-256 values in the experiment manifest. Do not resolve a floating latest version at execution time after the plan has been frozen.

### MCMark
A deterministic benchmark concept worth studying, but the currently documented release targets Forge 1.20.1, so it is not a direct runtime dependency for this Fabric 26.3 project.

## Not in the first milestone

- Automated mod resolution/installation
- Automated Java provisioning
- Automatic server world provisioning/reset
- MineBench launch and results import
- PresentMon capture and parsing
- spark/JFR profile lifecycle
- Server and network Fabric modules
- GitHub plan synchronization and uploads
