# Third-party software and license notes

This is a practical project inventory, not legal advice. Verify the exact license file for the exact version selected before copying a binary, redistributing an archive, publishing modified source, or incorporating code.

## Private-use point

Your understanding is broadly correct, with an important qualification: **the licenses still apply, but their distribution and network-source obligations generally are not triggered by ordinary private use.**

GPLv3 §2 expressly permits making, running, and propagating covered works that you do not convey, without conditions. Its definitions distinguish ordinary execution from conveying a copy to someone else. Merely running a GPL program locally, or modifying a private copy and keeping it to yourself, does not normally require you to publish source code or provide source to anyone.

AGPLv3 has the same basic no-convey permission. Its additional §13 condition applies when you modify an AGPL-covered program and your modified version supports remote users interacting with it over a computer network: those remote users must be offered the corresponding source. That is not normally implicated by a single-user local benchmark setup. If you later let other people use a modified AGPL server over a network, review that exact architecture.

The distinctions that matter here:

- **Using software locally:** generally fine under GPL/AGPL without publishing your private changes.
- **Modifying a private copy:** generally fine without disclosing the modifications, so long as you do not convey the covered work.
- **Making a public repository of your own independent code:** does not automatically place your code under the licenses of programs it launches or references.
- **Committing a modified third-party GPL/AGPL program or distributing its JAR/binary:** this is a different case. Making copies available publicly can count as conveying, even when no money changes hands. Required notices and corresponding-source obligations may apply.
- **Bundling Prism, MineBench, or other third-party binaries in a portable ZIP:** treat this as redistribution and satisfy each component's terms. The simplest approach is to keep third-party tools as separate downloads and preserve their license notices.
- **Uploading only benchmark results:** numeric measurements and reports are not, by themselves, a distribution of the benchmark software.

This repository is currently public. It contains MCBench's own source and links/manifests for third-party software, but does not commit Prism, MineBench, spark, Carpet, Chunky, Java, or PresentMon binaries or their source. That avoids conveying those upstream programs through this repository. Public visibility does mean anyone can inspect the MCBench source; consider making the repository private if you want the project itself to remain personal. No MCBench license has been added yet, so do not assume public visibility grants general reuse rights to this project's original code.

## Current candidate components

| Component | Intended use | Upstream license | Current project treatment |
|---|---|---|---|
| Prism Launcher | Separate launcher process and instance manager | GPL-3.0-only; logo/assets CC BY-SA 4.0 | Not bundled in this source milestone. User selects an existing executable. |
| MineBench | Client-side deterministic rendering workload | AGPL-3.0-or-later; separate API is MIT | Download into a local Minecraft instance; no MineBench implementation code is copied into MCBench. |
| PresentMon | Windows frame-presentation telemetry | MIT | Optional external tool; if redistributed later, preserve copyright and license notices. |
| spark | JVM/server profiling and health metrics | GPL-3.0 | Optional Minecraft mod downloaded separately. |
| Carpet | Server-side tick controls and test support | MIT | Optional Minecraft mod downloaded separately. |
| Chunky | Chunk-generation workload and pre-generator | GPL-3.0-only | Optional Minecraft mod downloaded separately. |
| LibreHardwareMonitor | CPU/GPU/sensor telemetry library | MPL-2.0; review third-party notices for included components | Optional .NET library; some sensor paths require administrator privileges or drivers. |
| JDK Flight Recorder | JVM event recording | Depends on the selected JDK distribution and its terms | Use the selected Java distribution's included tooling; record vendor/version. |
| Packwiz | Version-controlled modpack manifests and installer tooling | MIT | Optional external CLI; use for modpack metadata, not as a launcher. |
| YamlDotNet | YAML parser | MIT | NuGet dependency of MCBench. |
| Microsoft.Data.Sqlite | SQLite ADO.NET provider | MIT | NuGet dependency of MCBench. |
| System.Management | Windows Management Instrumentation API | MIT | Used only to identify Minecraft Java process command lines; unavailable WMI aborts a run before launch. |

## Practical rules for this repository

1. Do not commit third-party JARs, launcher binaries, Java distributions, logos, or game assets.
2. Download software from its official project or trusted package endpoint and record version, source URL, and SHA-256.
3. Keep third-party notices with any portable package that includes third-party binaries.
4. Do not copy MineBench implementation code into MCBench. Use its released mod as a separate Minecraft mod; its separately MIT-licensed API may be used only within the API's own terms.
5. Keep Prism as a separate launched process. Do not embed or fork launcher code unless there is a clear need and the resulting license obligations are reviewed.
6. MPL-2.0 has file-level copyleft requirements for covered modifications when those files are distributed; private use is not distribution. Review LibreHardwareMonitor's third-party notices before bundling any of its library packages.
7. If the repository is later made private, that does not undo any distribution that has already occurred.
