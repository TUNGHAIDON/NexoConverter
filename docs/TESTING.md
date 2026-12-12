# Testing

## Unit and golden tests (CI)

```powershell
dotnet test Tests/NexoConverter.Tests.csproj -c Release
```

- `Tests/Fixtures/<name>/input` — small sample packs made for the tests (ItemsAdder, Oraxen, plain resource pack).
- `Tests/Golden/<name>-<mode>` — the expected `Nexo/` output for each pack, in `default` mode (fixes and
  sanitizing on) and `literal` mode (Nexo 1.19.1's converter output exactly). Recorded from v1.3.1.
- The golden tests compare every output file byte for byte. When a change of output is intended, record it again
  and review the result in git before committing:

  ```powershell
  $env:UPDATE_GOLDEN = '1'; dotnet test Tests/NexoConverter.Tests.csproj -c Release; Remove-Item Env:UPDATE_GOLDEN
  git diff --stat Tests/Golden
  ```

Fixtures and golden files are marked `-text` in `.gitattributes` so git never changes their line endings.

## Regression on real packs (local only)

Real packs are copyrighted, so they and their results stay outside the repo. `tools/regress.ps1` reads a case list
(default `..\regress\cases.json`), converts each input with the CLI and compares the output with a recorded
baseline (SHA-256 list of every file). Cases marked `"java": true` are also converted with the Java reference
(`NexoConverter.jar --literal`) and must match it byte for byte.

```powershell
powershell -File tools\regress.ps1 -Record   # record baselines from the current code
powershell -File tools\regress.ps1           # compare
```

Case file format:

```json
[ { "name": "my-pack-literal", "input": "C:\\packs\\MyPack\\ItemsAdder", "args": "--literal", "java": true } ]
```

Add `"nexo": true` to a literal case to also compare it with Nexo's own converter (next section); those checks
only run with `-AcceptEula` (optional `-NexoJar`, `-ReferenceWork`).

## Nexo's own converter on a local test server (reference check, any Nexo version)

Nexo's converter classes need a running server (NexoPlugin instance, Bukkit BlockData, the vanilla resource pack
Nexo downloads at runtime, Kotlin/Configurate libraries Paper loads for it), so they cannot be called from a plain
JVM. The reference check (`Core/Reference`) instead starts an offline Paper test server with the given nexo.jar,
lets Nexo convert `plugins/Nexo/converter/<Plugin>` while it enables, stops the server and collects every new or
changed file of `plugins/Nexo`. The app's `--literal` output of the same root is then compared file by file.

- App: Settings › "Compare with Nexo's own converter" (needs a loaded nexo.jar and the EULA tick box; asks before
  downloading Java / Paper).
- CLI:

  ```powershell
  nexoconv --reference C:\path\to\plugins\ItemsAdder --jar ..\nexo\nexo-1.19.1.jar --accept-eula [--work <dir>] [--download-java]
  ```

  Exit code 0 = no real differences, 4 = differences (listed), 1 = error.

`--accept-eula` / the tick box mean you accept the Minecraft EULA (https://aka.ms/MinecraftEULA). Java 21+ is
taken from the app's download, `JAVA_HOME` or `PATH` (or downloaded from Adoptium); Paper comes from
fill.papermc.io (SHA-256 checked). Downloads and the test server live in `%LOCALAPPDATA%\NexoConverter\reference`
(next to the data of a portable copy). The first start takes about a minute, later ones about 15 s.

Differences that come from running on a server, not from the converter, are "known" when the Nexo version's profile
(`Core/Profiles/nexo-<version>.json`) lists them:

| id | what |
|---|---|
| `converter-yml-merged` | Nexo merges the converter's `converter.yml` into its full default file; the sections the app writes must be equal |
| `nexo-own-files` | Nexo's own files (`settings.yml`, `sounds.yml` ...) outside `items/ glyphs/ recipes/ pack/external_packs/` |
| `skipped-existing` | "Skipping copying of ... as it already exists", e.g. an Oraxen `settings.yml` |
| `load-time-item-rewrite` | item YAML Nexo rewrites while loading (key order, a `textures` list of identical entries becoming `texture`) |

Equippable auto-assign is switched off on the test server so armor items are not edited at load.

Result for Nexo 1.19.1 (PixelMine): ItemsAdder 57 identical + `converter.yml` merged; Oraxen 55 identical + 4 known.
No real differences.

## Nexo version profiles

`Core/Profiles/nexo-<version>.json` (embedded) holds, per Nexo version: the SHA-256 of its converter fingerprint
(class names + string constants of `com/nexomc/nexo/converter`, see `nexoconv --jar-info`), the fixups that apply,
the Paper version for the reference check and the known reference differences. It contains nothing extracted from
the jar itself, so it is published; the detailed fingerprint (`Core/nexo-1.19.1-converter.txt`, listing the changed
strings) stays local. A loaded jar uses the profile with the same fingerprint, else the newest older one.

To add a Nexo version: `nexoconv --jar-info <new nexo.jar>` prints its fingerprint hash; run the reference check on
the sample packs; copy the profile JSON with the new version and hash once the output matches (or after porting the
converter changes).

## Pack checks and the server log (acceptance)

`nexoconv check <Nexo folder> [--lang en]` runs the pack checker (rule codes such as `model.texture-missing`,
`item.duplicate-id`; exit 5 when there are errors).

`nexoconv log` reads Nexo's problems from a server log, starting at the last `[Nexo] Enabling Nexo` or `/nexo reload`
line, and sorts them with the output manifest (`Nexo/.nexoconverter/manifest.json`):

- **made by the app**: the model / item / file is in the manifest;
- **old file from an earlier run**: same pack folder and namespace as the app's files but not in the current output
  (SFTP cannot delete files: remove them on the panel);
- **not made by the app**: other packs, Nexo's own atlas (`missingno`), vanilla. Ignored.

```
nexoconv log latest.log --nexo "<output>\Nexo"
nexoconv log --site <NixSCP site> --nexo "<output>\Nexo" [--save latest.log]   # fetches /logs/latest.log first
```

Exit 0 = no problem from files the app made (acceptance criterion), 5 = some. The message patterns live in the
Nexo profile (`Core/Profiles/nexo-<version>.json`, `log.patterns`); unknown Nexo warnings and errors are still listed
through a generic rule.
