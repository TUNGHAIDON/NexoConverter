# Nexo Converter

Chuyển ItemsAdder / Oraxen / resource pack sang định dạng của plugin **Nexo** (Minecraft) — ứng dụng Windows (WPF, .NET 8) kèm công cụ dòng lệnh.
Convert ItemsAdder / Oraxen / resource packs to the **Nexo** plugin format (Minecraft) — a Windows app (WPF, .NET 8) plus a command-line tool.

Tác giả / Author: **Tùng Hài Dón** — [youtube.com/@TungHaiDon](https://www.youtube.com/@TungHaiDon) · License: [MIT](LICENSE) · [Third-party notices](THIRD-PARTY-NOTICES.md)

> Nexo Converter là công cụ độc lập, không liên kết với NexoMC, ItemsAdder hay Oraxen.
> Nexo Converter is an independent tool, not affiliated with NexoMC, ItemsAdder or Oraxen.

---

## Tiếng Việt

### Ứng dụng làm gì
- Đọc thư mục hoặc file .zip chứa cấu hình ItemsAdder, Oraxen hoặc resource pack và xuất ra thư mục Nexo: item, glyph, công thức chế tạo, resource pack, cài đặt.
- Resource pack thuần (không kèm plugin) chọn được 3 kiểu: **dạng ItemsAdder** (vào `items/itemsadder/<pack>` + `pack/external_packs/ItemsAdder`, giữ custom_model_data), **dạng Nexo** (`items/<pack>.yml` + `pack/assets`, giữ custom_model_data) hoặc **gói bên thứ ba** (chép nguyên vào `pack/external_packs/<pack>`, không tạo item).
- Dọn resource pack (bỏ file không dùng, sửa lỗi đã biết), kiểm tra pack Nexo sau khi chuyển, lưu lịch sử chuyển đổi.
- Đẩy kết quả lên server qua NixSCP, rồi đọc log server (`/logs/latest.log`) sau `/nexo reload all`: lỗi được chia thành do app tạo / file cũ cần xoá / không liên quan.
- Tab **Convert Mob Pack**: tìm các pack MythicMobs + ModelEngine trong file nén hoặc thư mục rồi cài pack được chọn vào thư mục trên máy hoặc lên server qua NixSCP.
- Tab **Convert MMOItems**: thêm item của pack vào MMOItems, tự chia theo loại (Sword, Ring, Tool…). Chọn được loại và từng item, item có sẵn được giữ nguyên.
- Trang **Tiện ích**: cài PackSquash (nén pack), LobFile (link tải pack) và Text Effects by Akis (hiệu ứng chữ) vào server qua NixSCP hoặc vào thư mục Nexo; chỉ sửa đúng khoá cần thiết trong `settings.yml` và lưu bản cũ trước khi sửa.
- Tuỳ chọn: đối chiếu với bộ chuyển đổi gốc của Nexo bằng một server Paper thử trên máy (cần đồng ý EULA Minecraft).
- Logic chuyển đổi được chuyển thể từ bộ chuyển đổi tích hợp của Nexo 1.19.1.

### Tải về
Vào trang [Releases](https://github.com/TungHaiDon/NexoConverter/releases), tải `NexoConverter-Setup-<phiên bản>.exe` rồi chạy. Bộ cài cài theo người dùng (không cần quyền admin), không cần cài .NET.
Có thể kiểm tra file bằng `NexoConverter-Setup-<phiên bản>.exe.sha256`:
```powershell
(Get-FileHash .\NexoConverter-Setup-1.2.0.exe -Algorithm SHA256).Hash.ToLower()
```
**Bản portable:** tải `NexoConverter-Portable-<phiên bản>.exe`, chạy trực tiếp không cần cài. Cài đặt và lịch sử được lưu cạnh file exe trong thư mục `NexoConverter-Data\`; tự cập nhật sẽ thay file exe bằng bản portable mới.

Bộ cài hỗ trợ: `/S` (im lặng), `/NOSHORTCUT`, `/NOLAUNCH`, `/UPDATE` (dùng bởi trình tự cập nhật), `/D=<thư mục>` (đặt cuối cùng).

### Tự build
Cần Windows 10/11 x64 và [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).
```powershell
dotnet build NexoConverter.sln -c Release   # build tất cả
.\publish.ps1                               # publish\ (cần .NET Desktop Runtime) và publish-standalone\ (tự chứa)
.\build-installer.ps1                       # dist\NexoConverter-Setup-<ver>.exe, NexoConverter-Portable-<ver>.exe + .sha256
```
Bộ cài được biên dịch bằng `csc.exe` của .NET Framework 4.x có sẵn trong Windows, không cần công cụ bên thứ ba.

Mỗi phiên bản Nexo có một hồ sơ (`Core/Profiles/nexo-<phiên bản>.json`): mã băm dấu vân tay bộ chuyển đổi, các bản sửa áp dụng và mẫu nhận diện lỗi trong log. Khi nạp nexo.jar, app so mã băm để biết bộ chuyển đổi của Nexo có thay đổi không. Danh sách chi tiết các chuỗi thay đổi chỉ có khi build cục bộ kèm `Core/nexo-1.19.1-converter.txt` (không có trong repo).

### Dòng lệnh (CLI)
Xem phần [CLI usage](#cli-usage) bên dưới (giống nhau cho cả hai ngôn ngữ).

---

## English

### What it does
- Reads a folder or .zip with ItemsAdder, Oraxen or resource-pack content and writes a Nexo folder: items, glyphs, recipes, resource pack and settings.
- Plain resource packs (no plugin) can be converted **as ItemsAdder** (`items/itemsadder/<pack>` + `pack/external_packs/ItemsAdder`, custom_model_data kept), **as Nexo** (`items/<pack>.yml` + `pack/assets`, custom_model_data kept) or as a **third-party pack** (copied unchanged to `pack/external_packs/<pack>`, no items).
- Cleans the resource pack (drops unused files, fixes known bugs), validates the converted Nexo pack and keeps a conversion history.
- Uploads the result through NixSCP, then reads the server log (`/logs/latest.log`) after `/nexo reload all` and sorts problems into made by the app / old files to delete / unrelated.
- **Convert Mob Pack** tab: finds MythicMobs + ModelEngine packs in an archive or folder and installs the chosen ones into a local folder or on the server through NixSCP.
- **Convert MMOItems** tab: adds a pack's items to MMOItems, sorted by type (Sword, Ring, Tool…). You choose the types and items, existing ones are kept.
- **Utilities** page: installs PackSquash (smaller pack), LobFile (pack download link) and Text Effects by Akis (animated text) on the server through NixSCP or into a Nexo folder; only the needed `settings.yml` keys are changed and the old file is saved first.
- Optional: compares with Nexo's own converter on a local Paper test server (requires accepting the Minecraft EULA).
- The conversion logic is adapted from the built-in converter of Nexo 1.19.1.

### Download
Get `NexoConverter-Setup-<version>.exe` from [Releases](https://github.com/TungHaiDon/NexoConverter/releases) and run it. It installs per user (no admin rights) and bundles the .NET runtime.
Verify it against `NexoConverter-Setup-<version>.exe.sha256` (see the PowerShell line above).
**Portable:** get `NexoConverter-Portable-<version>.exe` and run it without installing. Settings and history are kept next to the exe in `NexoConverter-Data\`; the self-updater replaces it with the new portable exe.

Installer switches: `/S` (silent), `/NOSHORTCUT`, `/NOLAUNCH`, `/UPDATE` (used by the self-updater), `/D=<folder>` (must be last).

### Build from source
Requires Windows 10/11 x64 and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).
```powershell
dotnet build NexoConverter.sln -c Release   # build everything
.\publish.ps1                               # publish\ (needs .NET Desktop Runtime) and publish-standalone\ (self-contained)
.\build-installer.ps1                       # dist\NexoConverter-Setup-<ver>.exe, NexoConverter-Portable-<ver>.exe + .sha256
```
The installer is compiled with the .NET Framework 4.x `csc.exe` that ships with Windows; no third-party tool is needed.

Each Nexo version has a profile (`Core/Profiles/nexo-<version>.json`): the hash of its converter fingerprint, the fixes that apply and the log message patterns. When a nexo.jar is loaded the app compares the hash to tell whether Nexo's converter changed. The detailed list of changed strings is only available in local builds that include `Core/nexo-1.19.1-converter.txt` (not part of this repository).

### CLI usage
```text
nexoconv <input folder|zip> <output folder> [options]

  --mode auto|oraxen|itemsadder   which source format to convert (default: auto)
  --prefer <name>                 preferred source when several are found (default: ItemsAdder)
  --no-items --no-plain-items --no-furniture --no-blocks --no-glyphs --no-recipes --no-pack --no-settings
  --sounds ia|nexo                custom sounds: keep sounds.json (default) or write Nexo's sounds.yml + pack/assets/<ns>/sounds
  --plain-pack ia|nexo|external   plain resource packs: as ItemsAdder (default), Nexo items or third-party pack
  --loose off|nexo|ia             loose model .json + .png folders (no assets/): leave out (default) or build a pack
                                  skip a part of the conversion
  --literal                       convert literally: no known-bug fixes, no pack sanitizing
  --no-sanitize                   do not clean the resource pack
  --server-jar <jar>               server jar players join: vanilla item definitions copied from the client of its version
  --no-pow2-textures              keep flat item textures whose sides are not powers of two (default: resized, Nexo "bad resolution-ratio")
  --zip                           write a .zip instead of a folder
  --mmoitems                      also add the converted items to <output>/MMOItems/item (existing entries are kept)
  --overwrite | --rename          what to do with files that already exist in the output

nexoconv --jar-info <nexo.jar>              Nexo version and converter changes compared with 1.19.1
nexoconv --jar-baseline <nexo.jar> <out>    write the converter fingerprint file
nexoconv --list-fixes                       fix ids for --skip-fix <id>
nexoconv check <Nexo folder>                pack checker
nexoconv client-check <pack.zip> --server-jar <server.jar>   the pack Nexo built against the client of the server's Minecraft version (downloaded from Mojang once)
nexoconv client-check --site <NixSCP site> --server-jar <server.jar>   same, fetching /plugins/Nexo/pack/pack.zip first
nexoconv log <latest.log> --nexo <Nexo>     server log: problems from files the app made
nexoconv log --site <NixSCP site> --nexo <Nexo>   same, fetching /logs/latest.log first
nexoconv push <Nexo folder> --site <NixSCP site> [--remote /plugins/Nexo]   upload, converter.yml and sounds.yml merged
nexoconv --reference <input> --jar <nexo.jar> --accept-eula   compare with Nexo's own converter
```
Run it from source with `dotnet run --project Cli -- <input> <output> [options]`.
Exit codes: 0 ok, 1 error, 2 unknown option, 3 conversion finished with errors, 4 reference differences, 5 check/log problems, 6 upload failures.
From Git Bash set `MSYS_NO_PATHCONV=1`, otherwise `/plugins/Nexo` is rewritten to a Windows path (the CLI refuses such server paths).

---

## Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

- Release binaries (`NexoConverter.exe` and `NexoConverter-Setup-<version>.exe`) are built from this repository by the GitHub Actions workflow [`.github/workflows/release.yml`](.github/workflows/release.yml) and signed through SignPath. Nothing is signed from a developer machine.
- Only artifacts built from the source code in this repository are signed.

### Team roles
| Role | Member |
|---|---|
| Committer / reviewer | [Tùng Hài Dón](https://github.com/TungHaiDon) (repository owner) |
| Approver (signing requests) | [Tùng Hài Dón](https://github.com/TungHaiDon) (repository owner) |

### Privacy statement
This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

Nexo Converter makes network requests only for these purposes: `api.github.com` / `github.com` (release download hosts) to check for and download updates of Nexo Converter itself, when automatic update checking is enabled (on by default, at most every few hours; it can be turned off in Settings) or when the user starts a check; and, only when the user presses the matching button on the Utilities page or in the reference check, the download of PackSquash (GitHub), Text Effects by Akis (`api.modrinth.com` / `cdn.modrinth.com`), a Java runtime (Adoptium) or Paper (`fill.papermc.io`); and, only after the user chose a server jar (Pack check), the Minecraft client jar of that jar's version from Mojang (`piston-meta.mojang.com` / `piston-data.mojang.com`, once per version, cached). No telemetry, analytics or personal data is collected or sent. (GitHub may redirect release downloads to its own download host, e.g. `objects.githubusercontent.com`.)
The optional "Push to server" feature does not connect anywhere by itself: when the user starts it, it hands files to the separately installed NixSCP program, which uses the server connections the user configured there.
Chương trình chỉ gửi yêu cầu mạng tới `api.github.com` / `github.com` để kiểm tra và tải bản cập nhật (khi tính năng tự kiểm tra cập nhật đang bật, mặc định bật, có thể tắt trong Cài đặt, hoặc khi người dùng bấm kiểm tra), và chỉ khi người dùng bấm nút tương ứng ở trang Tiện ích hoặc phần đối chiếu: tải PackSquash (GitHub), Text Effects by Akis (Modrinth), Java (Adoptium) hoặc Paper (papermc.io); và chỉ sau khi người dùng chọn jar server (Kiểm tra pack), jar client cùng phiên bản từ Mojang (mỗi phiên bản một lần, lưu lại). Không có telemetry, không thu thập dữ liệu cá nhân.
