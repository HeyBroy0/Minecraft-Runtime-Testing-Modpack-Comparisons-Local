# Example data-only module package

This folder demonstrates the manifest shape accepted by MCBench's module importer.

To import it, create a ZIP containing only these root-level text files:

- `module.json`
- `README.md` (optional)
- `LICENSE` (optional)

The package is metadata, not executable code. MCBench does not load DLLs, JARs, scripts, native libraries, or arbitrary adapter implementations from module archives. Its `adapter` must name an adapter built into the desktop application.

To use this example in a plan, set:

```yaml
processObservation:
  module: community-process-observer
  repetitions: 1
  waitTimeoutSeconds: 120
  sampleSeconds: 30
```

This profile uses the same built-in process observer and does not add an in-game FPS or server benchmark workload.
