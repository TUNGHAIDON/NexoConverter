# Ký số Nexo Converter miễn phí với SignPath Foundation

Tài liệu cho chủ repo `TungHaiDon/NexoConverter`. Mục tiêu: file `.exe` phát hành trên GitHub Releases được ký
Authenticode bằng chứng chỉ của **SignPath Foundation** (miễn phí cho dự án mã nguồn mở), ký hoàn toàn trên
GitHub Actions — không có chứng chỉ hay khoá bí mật nào nằm trên máy cá nhân.

Workflow `.github/workflows/release.yml` đã sẵn sàng. Khi **chưa** cấu hình SignPath, nó vẫn chạy và tạo bản
phát hành **chưa ký** (bỏ qua các bước ký). Sau khi làm xong các bước dưới đây, các bản phát hành sau sẽ được ký.

---

## 1. Chuẩn bị repo

1. Cài Git và GitHub CLI (`gh`), đăng nhập: `gh auth login`.
2. Đẩy mã nguồn lên GitHub (thư mục `dotnet\` là gốc của repo):
   ```powershell
   cd <đường dẫn>\dotnet
   git init -b main
   git add .
   git status          # kiểm tra lại: không có bin/, obj/, publish*/, dist/, file .pfx/.env, settings.json,
                       # Core/nexo-1.19.1-converter.txt (đã nằm trong .gitignore)
   git commit -m "Nexo Converter 1.2.0"
   gh repo create TungHaiDon/NexoConverter --public --source . --push
   ```
3. Repo phải **public**. SignPath Foundation chỉ nhận dự án mã nguồn mở công khai.
4. Tạo ít nhất một bản phát hành trước khi nộp đơn (SignPath yêu cầu dự án "đã được phát hành"): đẩy tag
   `v1.2.0` (mục 6) — workflow sẽ tạo bản phát hành chưa ký.

## 2. Điều kiện của SignPath Foundation

Trước khi nộp đơn, kiểm tra dự án đáp ứng:

- **Giấy phép OSI**: repo dùng MIT (`LICENSE`) — đạt. Không được có thành phần độc quyền trong mã nguồn hay bản
  phát hành (vì thế file dấu vân tay trích từ jar Nexo `Core/nexo-1.19.1-converter.txt` **không** được đưa lên repo).
- **Không có mã độc / PUA**: phần mềm không làm gì ngoài mô tả, không thu thập dữ liệu ngầm.
- **Dự án đã được phát hành** và đang được duy trì (có Releases, có lịch sử commit).
- **Trang "Code signing policy"**: chính là mục *Code signing policy* trong `README.md`, có câu
  "Free code signing provided by SignPath.io, certificate by SignPath Foundation", vai trò của các thành viên
  (committer/approver = chủ repo) và *Privacy statement*. Giữ mục này luôn đúng sự thật.
- Bản phát hành được build từ mã nguồn trên hệ thống build tin cậy (GitHub Actions) — workflow đã làm vậy.
- Chủ repo nên bật xác thực 2 bước (2FA) cho GitHub và SignPath.

## 3. Nộp đơn

1. Vào **https://signpath.org/apply** và điền đơn (OSS / Foundation program).
2. Thông tin cần chuẩn bị: link repo, link trang Releases, link mục Code signing policy
   (`https://github.com/TungHaiDon/NexoConverter#code-signing-policy`), mô tả ngắn về ứng dụng, giấy phép MIT,
   tên/email liên hệ.
3. Chờ SignPath Foundation duyệt (có thể mất vài ngày đến vài tuần). Khi được duyệt, bạn nhận được một
   **organization** trên https://app.signpath.io.

## 4. Cấu hình trên SignPath (app.signpath.io)

1. **Cài SignPath GitHub App** cho repo (SignPath sẽ gửi link, hoặc trong SignPath: *Trusted Build Systems* →
   *GitHub.com*). Bảo đảm trusted build system "GitHub.com" đã được thêm vào organization và liên kết với project.
2. **Project**: tạo (hoặc nhờ SignPath tạo) project có **slug** đúng là `NexoConverter`, gắn với repository
   `https://github.com/TungHaiDon/NexoConverter`.
3. **Signing policy**: slug `release-signing`, dùng chứng chỉ release của SignPath Foundation, yêu cầu **duyệt thủ
   công** (approver = chủ repo). Có thể thêm policy `test-signing` nếu muốn thử, nhưng workflow chỉ dùng `release-signing`.
4. **Artifact configurations** — GitHub luôn nén artifact thành .zip, nên gốc phải là `<zip-file>`:

   Slug `app` (file `NexoConverter.exe` nằm ở gốc artifact `app-unsigned`):
   ```xml
   <?xml version="1.0" encoding="utf-8"?>
   <artifact-configuration xmlns="http://signpath.io/artifact-configuration/v1">
     <zip-file>
       <pe-file path="NexoConverter.exe">
         <authenticode-sign/>
       </pe-file>
     </zip-file>
   </artifact-configuration>
   ```

   Slug `installer` (workflow đổi tên tạm thành `NexoConverter-Setup.exe` để đường dẫn cố định):
   ```xml
   <?xml version="1.0" encoding="utf-8"?>
   <artifact-configuration xmlns="http://signpath.io/artifact-configuration/v1">
     <zip-file>
       <pe-file path="NexoConverter-Setup.exe">
         <authenticode-sign/>
       </pe-file>
     </zip-file>
   </artifact-configuration>
   ```
   Có thể thêm thông tin metadata (product name, version) theo hướng dẫn của SignPath nếu Foundation yêu cầu;
   `NexoConverter.exe` và bộ cài đều đã có ProductName "Nexo Converter" và phiên bản trong thông tin file.
5. **API token**: tạo một *CI user* (hoặc dùng user của bạn) có quyền **Submitter** trong project/policy, tạo API
   token cho user đó.
6. Ghi lại **Organization ID** (trong *Settings* của organization, dạng GUID).

## 5. Cấu hình trên GitHub

Trong repo: *Settings → Secrets and variables → Actions*:

- Tab **Secrets** → *New repository secret*: `SIGNPATH_API_TOKEN` = API token ở bước 4.5.
- Tab **Variables** → *New repository variable*: `SIGNPATH_ORGANIZATION_ID` = Organization ID ở bước 4.6
  (workflow cũng chấp nhận nếu bạn để nó ở dạng secret cùng tên).

Hoặc bằng `gh`:
```powershell
gh secret set SIGNPATH_API_TOKEN
gh variable set SIGNPATH_ORGANIZATION_ID --body "<organization-id>"
```
Không bao giờ ghi token vào file trong repo.

## 6. Phát hành một phiên bản

1. Tăng `<Version>` trong `App/NexoConverter.App.csproj` (ví dụ `1.2.0`), commit và push.
2. Tạo tag trùng phiên bản và đẩy lên:
   ```powershell
   git tag v1.2.0
   git push --tags
   ```
3. Workflow **Release** chạy trên `windows-latest`:
   publish app → (ký `NexoConverter.exe` qua SignPath) → build bộ cài từ exe đã ký → (ký bộ cài qua SignPath)
   → tính SHA-256 → tạo GitHub Release đính kèm `NexoConverter-Setup-1.2.0.exe` và `.sha256`.
4. Khi workflow chờ ký, vào SignPath và **Approve** hai signing request (app rồi installer). Workflow chờ tối đa
   60 phút cho mỗi request.
5. Nếu tag không khớp `<Version>` trong csproj, workflow dừng với thông báo lỗi.
6. Chạy tay (*Actions → Release → Run workflow*) sẽ tạo bản **draft**, để kiểm tra trước khi công bố.

Trình tự cập nhật trong app đọc Release mới nhất của `TungHaiDon/NexoConverter`, tải
`NexoConverter-Setup-<ver>.exe` (kiểm tra với `.sha256`) và chạy với `/S /UPDATE`.

## 7. Lưu ý trung thực về SmartScreen

- Chứng chỉ của SignPath Foundation là loại **OV** (Organization Validation). Ký số giúp Windows hiển thị đúng
  nhà phát hành và chứng minh file không bị sửa, **nhưng không làm cảnh báo SmartScreen biến mất ngay**.
- SmartScreen xây dựng "danh tiếng" (reputation) dần theo số lượt tải/cài của file và chứng chỉ ký. Những bản đầu
  tiên vẫn có thể hiện "Windows protected your PC" cho đến khi đủ lượt tải.
- Chứng chỉ **EV** cũng **không còn** cho danh tiếng tức thì (Microsoft đã bỏ ưu đãi này từ 2024), nên không cần
  mua EV chỉ vì lý do đó.
- Luôn ký cả `NexoConverter.exe` lẫn bộ cài bằng cùng một chứng chỉ để danh tiếng được cộng dồn qua các phiên bản.
- Có thể gửi file cho Microsoft phân tích tại https://www.microsoft.com/wdsi/filesubmission nếu bị chặn nhầm.
