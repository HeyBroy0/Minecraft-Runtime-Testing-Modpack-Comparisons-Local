# Repository benchmark instructions

MCBench loads a YAML benchmark plan from a public GitHub repository. The URL must be a raw GitHub URL pinned to a full 40-character commit SHA:

    https://raw.githubusercontent.com/OWNER/REPOSITORY/FULL_COMMIT_SHA/plans/benchmark.yaml

Branch and tag URLs are rejected so the same instructions can be fetched again later.

## Required structure

Use the mcbench/v1 schema and include:

- benchmark.minecraftVersion: currently 26.3
- benchmark.loader: currently fabric
- benchmark.fabricLoaderVersion: exact Fabric Loader version, checked against Fabric metadata
- benchmark.javaMajor: currently 25; Java 25 must already be available and selected in Prism
- Two to four variants, each with an ID, display name and a mods list
- Each mod: source modrinth, project slug or project ID, and exact immutable Modrinth version ID
- environment.processObservation: true, with client/server/network false for the currently supported runner

A zero-mod list is valid. This is useful for a clean Minecraft/Fabric baseline compared with a candidate containing mods.

Do not use a human-readable Modrinth release version in mods[].version. It must be the immutable Modrinth version ID. MCBench checks that the exact version belongs to the stated project.

A plan may omit prismInstanceId before provisioning. MCBench creates the instance in its managed Prism profile and writes the actual folder ID into a generated local plan. If the plan contains a managed-profile instance ID already, MCBench reuses it only after verifying the entire pinned environment.

## Example plan

    schema: mcbench/v1
    benchmark:
      id: my-modpack-comparison
      name: My modpack comparison
      minecraftVersion: "26.3"
      loader: fabric
      fabricLoaderVersion: "PIN_EXACT_FABRIC_LOADER_VERSION"
      javaMajor: 25

    environment:
      client: false
      server: false
      network: false
      processObservation: true
      execution: sequential

    variants:
      - id: baseline
        name: Baseline
        mods: []

      - id: candidate
        name: Candidate
        mods:
          - source: modrinth
            project: "MODRINTH_PROJECT_SLUG_OR_ID"
            version: "EXACT_MODRINTH_VERSION_ID"

    processObservation:
      module: mcbench-process-observer
      repetitions: 1
      waitTimeoutSeconds: 120
      sampleSeconds: 30

    results:
      formats: [json, csv]
      upload: false

Replace placeholders with exact values before committing. Choose versions compatible with Minecraft 26.3 and Fabric. The baseline and candidate lists can differ.

## Resolution and trust boundaries

- MCBench resolves each project slug/ID and verifies the exact version's project ID, Minecraft support, Fabric support, and release status.
- Required dependencies are followed only when Modrinth provides a pinned dependency version ID. If a required dependency has no immutable version ID in the API response, provisioning stops rather than guessing. Choose a release whose required dependency graph is fully pinned.
- Optional and incompatible dependencies are not automatically installed.
- MCBench generates a local Modrinth .mrpack with exact Minecraft and Fabric dependencies and pinned mod files. Prism's native importer downloads and installs Minecraft, Fabric and the selected mods.
- MCBench verifies the installed Prism component manifest and every expected mod JAR's size and SHA-512. Unlisted extra JARs block the instance from being used.
- Only HTTPS downloads from cdn.modrinth.com are accepted.
- This implementation is Modrinth-only. CurseForge and arbitrary third-party URLs are not provisioned.
- Repository plans cannot specify scripts, shell commands, executable paths, or archive overrides.
- Java 25 must be configured in Prism. This build does not install or select a JDK.
- Instances live under MCBench's Data/PrismData profile. Existing instances are never overwritten or deleted.
- Partial provisioning leaves created instances untouched and saves a local checkpoint plan when IDs have been assigned. Retrying verifies and resumes these instances.

