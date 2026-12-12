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

## Nexo's own converter on a local test server (any Nexo version)

Nexo's converter classes need a running server (NexoPlugin instance, Bukkit BlockData, the vanilla resource pack
Nexo downloads at runtime, Kotlin/Configurate libraries Paper loads for it), so they cannot be called from a plain
JVM. `tools/nexo-harness.ps1` instead starts an offline Paper server with the given nexo.jar, lets Nexo convert
`plugins/Nexo/converter/<Plugin>` while it enables, stops the server and copies every new or changed file of
`plugins/Nexo` to `<Out>/Nexo`.

```powershell
powershell -File tools\nexo-harness.ps1 -NexoJar ..\nexo\nexo-1.19.1.jar -Plugin ItemsAdder `
  -Source C:\path\to\plugins\ItemsAdder -Out C:\temp\nexo-ref -AcceptEula
```

`-AcceptEula` means you accept the Minecraft EULA (https://aka.ms/MinecraftEULA). The first run downloads Paper
(~55 MB, SHA-256 checked), the Mojang server (~55 MB) and Nexo's libraries; later runs take about 15 s per start.

What the server output contains besides the converter's own files (expected, not app bugs):
- `converter.yml` is Nexo's full default file with the converter's section merged in;
- files Nexo rewrites while loading after the conversion: item YAML (e.g. a `textures` list of identical entries
  becomes `texture`), `sounds.yml`, `settings.yml`. Equippable auto-assign is switched off by the script so armor
  items are not edited too;
- an Oraxen `settings.yml` is not copied when Nexo's own exists ("Skipping copying ... as it already exists").

Result for Nexo 1.19.1 (PixelMine): ItemsAdder 57/57 data files byte-identical to `nexoconv --literal`;
Oraxen 55/57, the two others only differ by the load-time rewrites above.
