# Safe execution notes

MCBench is designed to coordinate a user's existing Prism instances, not stress the machine artificially.

## Hard limits

- One benchmark run at a time inside the app.
- One Minecraft process at a time during a run; pre-existing Minecraft clients block a run.
- Maximum 4 variants and 3 repetitions.
- Launch discovery timeout must be 15–180 seconds.
- Sample window must be 10–120 seconds.
- Whole-run timeout is 30 minutes.
- Graceful close wait is 12 seconds.
- A variant that does not close normally stops the run before the next instance is started.

## Process handling

Prism is started with UseShellExecute=false and an argument list, not a composed command string. The instance ID is restricted to alphanumeric characters, dots, underscores, and hyphens.

Minecraft processes are identified through Windows Management Instrumentation command-line metadata. MCBench does not guess based only on a process name. If WMI is unavailable or access fails, a run aborts before starting Prism.

On normal completion or cancellation, the game window receives a standard close request. MCBench does not call Process.Kill, taskkill, or native process-termination APIs. If the game is unresponsive or has no closeable window, the user is told to close it manually.

## Module packages

Imported module archives are data-only manifests and documentation. The importer rejects nested paths, symbolic links, executable artifacts, and all entries except module.json, README.md, and LICENSE text files. A manifest can select only a built-in adapter. Adding a new adapter requires a reviewed application code change.

This format does not install Minecraft mods. Third-party mods are executable code inside Minecraft and must be installed separately into disposable test instances.

## Residual risk

These controls reduce the chance that MCBench causes resource contention or leaves a game running unintentionally. They cannot prevent defects in Minecraft, third-party mods, Java, graphics drivers, Windows, or hardware from causing crashes or high resource usage. Back up important worlds, avoid unrelated concurrent workloads, and stop a run if the host becomes unstable.
