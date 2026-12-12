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
