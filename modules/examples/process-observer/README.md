# Legacy metadata-profile example

This folder demonstrates the **metadata-only profile** ZIP accepted by the current MCBench importer. It is not an executable module or a tool/harness installer.

A ZIP may contain only these root-level text files:

- `module.json`
- `README.md` (optional)
- `LICENSE` (optional)

The manifest can select only an adapter already compiled into MCBench. At this checkpoint, the only supported adapter is `minecraft-process-observer`. Importing this package does not add a new measurement, harness, command, Minecraft mod, or executable. MCBench does not load DLLs, JARs, scripts, native libraries, or arbitrary adapter implementations from module archives.

The optional profile ID can be referenced by the current legacy process-observation plan field:

```yaml
processObservation:
  module: community-process-observer
  repetitions: 1
  waitTimeoutSeconds: 120
  sampleSeconds: 30
```

This selects the same built-in process observer. It does not add FPS, frame-time, server-tick, throughput, network, camera, or in-game workload capability.

The intended future architecture separates world fixtures, workload definitions, measurement providers, and execution adapters/harnesses. See [INTEGRATION_MODEL.md](../../docs/INTEGRATION_MODEL.md) before creating new integration packages.
