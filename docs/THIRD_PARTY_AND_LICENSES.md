# Third-party software and license notes

This is a practical project inventory, not legal advice. Verify the exact license file for the exact version selected before copying a binary, redistributing an archive, publishing modified source, or incorporating code.

## Private-use point

The general intuition is mostly right: merely running a GPL-licensed program privately, without conveying a copy to another person, does not normally trigger the GPL's source-distribution obligations. GPLv3 section 2 expressly permits making, running, and propagating covered works that are not conveyed, without conditions. The obligations become materially different when a covered copy is conveyed to another person.

AGPLv3 adds a network-use condition for a modified version that supports remote users interacting with it over a network. A local benchmark process and a local-only Minecraft instance do not, by themselves, make this a public network service.

This does **not** mean the licenses are irrelevant. They still define the permissions for copying, modifying, and conveying each component. A public Git repository or a shared portable ZIP is a form of making copies available; charging money is not required for license conditions to matter. If MCBench later bundles third-party binaries or modified third-party code, review the exact obligations and include the required notices/source materials.

## Current candidate components

| Component | Intended use | License reported by upstream | Current project treatment |
|---|---|---|---|
| Prism Launcher | Separate launcher process and instance manager | GPL-3.0-only; logo/assets CC BY-SA 4.0 | Not bundled in this source milestone. User selects an existing executable. |
| MineBench | Client-side deterministic rendering workload | AGPL-3.0-or-later; separate API is MIT | Download into a local Minecraft instance later; no MineBench code is copied into MCBench. |
| PresentMon | Windows frame-presentation telemetry | MIT | Optional external tool; if redistributed later, preserve license and third-party notices. |
| spark | JVM/server profiling and health metrics | GPL-3.0 | Optional Minecraft mod downloaded separately. |
| Carpet | Server-side tick controls and test support | MIT | Optional Minecraft mod downloaded separately. |
| JDK Flight Recorder | JVM event recording | Depends on the selected JDK distribution and its terms | Use the selected Java distribution's included tooling; record vendor/version. |
| YamlDotNet | YAML parser | MIT | NuGet dependency of MCBench. |
| Microsoft.Data.Sqlite | SQLite ADO.NET provider | MIT | NuGet dependency of MCBench. |

## Practical rules for this repository

1. Do not commit third-party JARs, launcher binaries, Java distributions, logos, or game assets.
2. Download software from its official project or trusted package endpoint and record version, source URL, and SHA-256.
3. Keep third-party notices with any portable package that includes third-party binaries.
4. Do not copy MineBench implementation code into MCBench. Use its released mod as a separate process dependency and its separately MIT-licensed API only if a custom in-game integration needs it.
5. Keep Prism as a separate launched process. Do not embed or fork launcher code unless there is a clear need and the resulting license obligations are reviewed.
6. If the repository is later made private, this does not replace license compliance for any copy that was already distributed.
