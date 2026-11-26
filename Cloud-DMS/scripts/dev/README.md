# Chạy Cloud-DMS trên máy dev

Một lệnh bật toàn bộ: các dịch vụ phụ trong Docker (Redis, ClamAV, embedding, preview, Qdrant), backend và frontend.

## Yêu cầu

- Docker Desktop (Compose 2.24.4 trở lên), .NET SDK 8 trở lên, Node.js LTS kèm npm.
- **Không cần MySQL cài trên máy** — MySQL chạy trong Docker (cổng 3307 cho DMS, 3308 cho Auth).
- Visual Studio 2022 nếu dùng chế độ `-Debug`.
- EF Core CLI: `dotnet tool install --global dotnet-ef`
- Nếu PowerShell báo `running scripts is disabled on this system`:
  `Set-ExecutionPolicy -Scope CurrentUser RemoteSigned`

> **Mọi lệnh dưới đây chạy từ thư mục gốc repo `Cloud-DMS`** (thư mục chứa `scripts\`),
> trừ khi ghi rõ khác. Đừng chạy từ `scripts\` hay `scripts\dev\`.

## Cài đặt một lần

**0. Clone hai repo nằm cạnh nhau** trong cùng một thư mục cha — `start.ps1` tìm frontend
theo đường dẫn tương đối `..\Cloud-DMS-FE`:

```
<thư mục cha>\
├─ Cloud-DMS\      (backend — chạy script ở đây)
└─ Cloud-DMS-FE\   (frontend)
```

**1. Sinh dev secrets (cert + Kong config + mật khẩu DB).** Cần Docker Desktop đang chạy
(script dùng container để sinh chứng chỉ). Chạy **một lần duy nhất**:

```powershell
.\scripts\New-DevSecrets.ps1
```

Script sẽ:
- Sinh chứng chỉ TLS/mTLS cho Kong, Auth API, DMS API, Redis.
- Sinh mật khẩu ngẫu nhiên cho MySQL và Redis, lưu vào `deploy/.local/dev/` (gitignored).
- Đặt User Secrets cho cả Auth API và DMS API (kết nối DB, Redis, cert, signing key).
- Import CA vào Windows certificate store — **Windows sẽ hiện hộp thoại, bấm Yes**.
  Không bấm thì trình duyệt sẽ báo chứng chỉ không tin cậy ở `https://localhost:8443`.

Script cố tình báo lỗi nếu secrets đã tồn tại. Chỉ dùng `-Force` khi chứng chỉ hết hạn
(sau 90 ngày) — xem mục *Khắc phục sự cố* bên dưới.

**2. Bật hạ tầng để có MySQL cho migration:**

```powershell
.\scripts\dev\start.ps1
```

Lần đầu mất vài phút (build image, tải model embedding ~470MB, tải ClamAV). Auth API và
DMS API ở hai cửa sổ mới sẽ báo lỗi kết nối DB — bình thường, vì database còn trống.

**3. Chạy EF migration.** Cả hai context **đều cần truyền connection string tường minh** —
`dotnet ef database update --project ...` trần sẽ fail:
`DesignTimeAppDbContextFactory` throw nếu thiếu biến môi trường, còn
`DesignTimeAuthDbContextFactory` hardcode connection giả trỏ cổng 3306.

Đoạn dưới tự đọc mật khẩu từ `deploy\.local\dev\.env` nên không phải sửa tay:

```powershell
$dev = @{}
Get-Content .\deploy\.local\dev\.env | ForEach-Object {
    if ($_ -match '^\s*([^#=\s][^=]*)=(.*)$') { $dev[$Matches[1].Trim()] = $Matches[2].Trim() }
}

# DMS database (cổng 3307)
$env:CLOUD_DMS_MIGRATION_CONNECTION = "Server=127.0.0.1;Port=3307;Database=cloud_dms;User=dms_service;Password=$($dev['DMS_MYSQL_PASSWORD']);SslMode=Required;CharSet=utf8mb4"
dotnet ef database update --project src/CleanArchCqrs.Infrastructure --startup-project src/CleanArchCqrs.API

# Auth database (cổng 3308)
dotnet ef database update --project src/CloudDms.Auth.Infrastructure --startup-project src/CloudDms.Auth.API `
    --connection "Server=127.0.0.1;Port=3308;Database=cloud_dms_auth;User=auth_service;Password=$($dev['AUTH_MYSQL_PASSWORD']);SslMode=Required"
```

**4. Tạo tài khoản SystemAdmin.** Bỏ bước này thì **không có tài khoản nào để đăng nhập**.
Đổi email/mật khẩu theo ý bạn (mật khẩu phải đủ mạnh):

```powershell
Get-Content .\deploy\.local\dev\bootstrap.env | ForEach-Object {
    if ($_ -match '^\s*([^#][^=]*)=(.*)$') {
        [Environment]::SetEnvironmentVariable($Matches[1].Trim(), $Matches[2].Trim(), 'Process')
    }
}
$env:BOOTSTRAP_ADMIN_EMAIL      = "admin@example.com"
$env:BOOTSTRAP_ADMIN_PASSWORD   = "MatKhauManhO@123"
$env:BOOTSTRAP_ADMIN_FIRST_NAME = "Admin"
$env:BOOTSTRAP_ADMIN_LAST_NAME  = "System"
dotnet run --project tools/CloudDms.Bootstrap -- --system-admin
```

Kết quả mong đợi: `SystemAdmin account created. UserId=<guid>`

**5. Khởi động lại để API nạp database đã có dữ liệu:**

```powershell
.\scripts\dev\stop.ps1
.\scripts\dev\start.ps1
```

Vào <https://localhost:8443> và đăng nhập bằng tài khoản vừa tạo ở bước 4.

## Chạy

Từ thư mục gốc repo `Cloud-DMS`:

```powershell
.\scripts\dev\start.ps1          # Auth API + DMS API chạy bằng dotnet run
.\scripts\dev\start.ps1 -Debug   # mở Visual Studio và bắt đầu debug
```

- **Vào ứng dụng:** <https://localhost:8443> (qua Kong gateway)
- Auth API: `https://localhost:7443`, DMS API: `https://localhost:7444`, Frontend dev: `http://localhost:3000`
- Auth API, DMS API và frontend chạy trong ba cửa sổ PowerShell riêng.
- Lần đầu chạy lâu: tải model embedding (~470MB), build image, tải ClamAV.
- ClamAV cần 1-2 phút sau khi bật mới quét được file upload.
- Chạy lại `start.ps1` khi đã bật thì phần đang chạy được giữ nguyên.

## Không đăng nhập được ("hệ thống xác thực chưa sẵn sàng")

Lỗi này là HTTP 503 từ tầng bảo mật và có nhiều nguyên nhân khác nhau cùng hiện ra một
thông báo. Đừng đoán — chạy:

```powershell
.\scripts\dev\Test-DevReady.ps1
```

Script chỉ đọc, không sửa gì. Nó kiểm tra lần lượt: dev secrets, container, migration của
**cả hai** database (Auth API không tự migrate như DMS API — đây là bẫy hay gặp nhất khi mới
clone), user secrets, vân tay chứng chỉ mTLS giữa DMS và Auth, cổng dịch vụ, rồi tới
`security:meta`. Nếu recovery chưa mở, nó chỉ ra nguyên nhân cụ thể kèm lệnh chữa.

Thoát với mã 0 khi mọi thứ đạt, mã 1 kèm danh sách việc cần làm khi có vấn đề.

## Tắt

```powershell
.\scripts\dev\stop.ps1
```

Tắt Auth API, DMS API, frontend và dừng tất cả container (cả Kong lẫn dịch vụ phụ); dữ liệu, volume và image được giữ nguyên.

## Script tự làm gì

- Kiểm tra `deploy/.local/dev/.env` tồn tại (nếu không → báo chạy `New-DevSecrets.ps1`).
- Đọc `DEV_SECRET_DIR` từ `.env` để truyền cho Docker Compose.
- Bật Kong gateway + MySQL (3307, 3308) + security Redis (6380) qua `deploy/compose.dev.yml`.
- Bật ClamAV, embedding, preview, Qdrant, app Redis qua compose cũ.
- Chờ MySQL container mở cổng trước khi bật API.
- Lần đầu trên mỗi máy: sinh secret nội bộ `Embedding:SharedSecret`, `Preview:SharedSecret`.
- Tự mở Docker Desktop nếu chưa chạy; tự `npm install` nếu frontend chưa có `node_modules`.

**Luôn bật bằng `start.ps1`.** Bật tay sẽ thiếu `DEV_SECRET_DIR` và Kong container sẽ không khởi động được.
