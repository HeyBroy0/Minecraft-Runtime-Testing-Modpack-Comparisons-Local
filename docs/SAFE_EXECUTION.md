# Safe execution notes

MCBench coordinates isolated Prism instances without generating artificial CPU or memory stress.

## Hard limits

- One benchmark or provisioning operation at a time inside the app.
- One Minecraft client at a time during process-observation comparisons; pre-existing clients block the run.
- Maximum 4 variants and 3 repetitions.
- Launch detection timeout: 15–180 seconds.
- Sampling window: 10–120 seconds.
- Provisioning and benchmark budgets: 30 minutes each.
- At least 2 GiB of physical memory available before launch; stop sampling and request normal shutdown below 1 GiB available.
- Before each Prism import, require free disk space equal to the resolved mod payload plus a 3 GiB Minecraft/libraries reserve.
- Per-mod file limit: 256 MiB; total resolved payload: 2 GiB; resolved mod count: 100.
- Required dependency traversal: depth 8, 200 version nodes.
- Import and verification wait: 8 minutes per stage.
- Graceful close wait: 12 seconds.

## Repository plan trust

Only public raw.githubusercontent.com YAML URLs pinned to a full 40-character commit SHA are accepted. Plan downloads are limited to 1 MiB. Plan data cannot specify shell commands, scripts, executable paths, arbitrary download URLs, or archive overrides.

Automatic provisioning supports Modrinth only. Each direct mod must have an exact version ID. The project returned by the API must match the plan; the version must support the declared Minecraft version and Fabric. Required dependencies are followed only if Modrinth provides their pinned version IDs. No "latest" selection occurs.

Mod file URLs must use HTTPS cdn.modrinth.com and include valid SHA-1 and SHA-512 metadata. Prism installs the pack; MCBench verifies the imported Minecraft/Fabric versions and each installed JAR's SHA-512. Unexpected mod JARs block benchmark use.

A repository plan can cause executable Minecraft mod code to be downloaded. Review project identity, source, authors and exact versions before approving provisioning. Use disposable instances and worlds.

## Prism handling

Prism receives the data root selected in the MCBench Prism Launcher panel via its CLI. A valid legacy MCBench profile in Data/PrismData is reused first to preserve instances from older app builds. Otherwise, the Windows default data-root path is %APPDATA%\\PrismLauncher, even when Prism has not yet been set up; when a located Prism executable is portable (a portable.txt marker is beside it), MCBench uses the folder containing that marker unless a valid legacy profile or user-saved explicit root takes precedence. Users can select any existing Prism root in the UI. No profile data is copied, merged, or deleted. Launch requests use validated instance folder IDs, and the app verifies that the target instance exists in the selected profile before it attempts to launch.

Provisioning is append-only. Existing instances are not overwritten or deleted. An existing instance ID is reused only when its game, Fabric version, and expected mod files verify exactly. Partial imports are preserved; checkpoint plans make retries possible.

Prism installs Minecraft, Fabric and mod files. The selected Java runtime must be configured in Prism; Java installation and selection are not implemented yet. The process runner refuses to start below the available-memory preflight threshold and requests a graceful close if physical memory falls below the low-memory threshold during sampling.

## Process handling

Minecraft processes are identified with Windows Management Instrumentation metadata. MCBench snapshots Java PIDs before launch and first checks recognizable Minecraft or instance-specific arguments. When Prism/game arguments are not exposed by WMI, it can correlate a newly created Java process with a `latest.log` file update in the requested instance; it prefers a Java executable under the selected Prism profile. It also checks for existing Java processes launched from that profile's managed Java directory. If WMI fails, MCBench aborts rather than starting another client without checking existing processes.

On completion or cancellation, the game window receives a normal close request. MCBench does not call Process.Kill, taskkill, or native process-termination APIs. If the game does not close, the runner stops before launching the next variant and asks the user to close it manually.

## Residual risk

These controls reduce MCBench-induced resource contention but cannot prevent defects in Minecraft, third-party mods, Java, graphics drivers, Windows, or hardware from causing crashes or excessive usage. Back up important worlds, review mods, avoid concurrent heavy tasks, and stop testing if the system becomes unstable.
