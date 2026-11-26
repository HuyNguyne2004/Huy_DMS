# Hướng dẫn chạy môi trường phát triển (Dev)

> Cập nhật: 2026-11-10

## Yêu cầu

- Docker Desktop đang chạy
- .NET 8 SDK
- Node.js 20+
- PowerShell 5.1+ (hoặc PowerShell 7)
- `openssl` không cần cài thêm — script dùng Docker image `mcr.microsoft.com/dotnet/sdk:8.0` để sinh chứng chỉ

---

## Các bước khởi động (thứ tự quan trọng)

### Bước 1 — Tạo secrets dev (chỉ làm một lần)

```powershell
.\scripts\New-DevSecrets.ps1
```

Script sinh ra:
- `deploy/.local/dev/.env` — biến môi trường cho các container
- `deploy/.local/dev/bootstrap.env` — biến để chạy bootstrap tool
- Chứng chỉ TLS tự ký cho Kong (`deploy/.local/dev/certs/`)

> Nếu chứng chỉ hết hạn sau này, chạy lại với `-Force` để tái sinh chứng chỉ TLS
> (mật khẩu DB được giữ nguyên nếu đã tồn tại):
> ```powershell
> .\scripts\New-DevSecrets.ps1 -Force
> ```
> Nếu cần đổi mật khẩu DB, chạy `docker compose -p cloud-dms-dev down -v` trước.

### Bước 2 — Khởi động các container

```powershell
docker compose -f deploy/compose.dev.yml --env-file deploy/.local/dev/.env up -d
```

Các container: MySQL (DMS DB), MySQL (Auth DB), Redis (TLS+ACL), Kong gateway.

### Bước 3 — Chạy EF migrations

**DMS database:**

Trước khi chạy, đặt biến connection string (thay giá trị từ `deploy/.local/dev/bootstrap.env`):

```powershell
$env:CLOUD_DMS_MIGRATION_CONNECTION = "Server=127.0.0.1;Port=3307;Database=cloud_dms;User=dms_service;Password=<DMS_MYSQL_PASSWORD>;SslMode=Required;CharSet=utf8mb4"
```

```bash
dotnet ef database update \
  --project src/CleanArchCqrs.Infrastructure \
  --startup-project src/CleanArchCqrs.API
```

**Auth database:**

`DesignTimeAuthDbContextFactory` hardcode port 3306 — phải truyền `--connection` để override:

```bash
dotnet ef database update \
  --project src/CloudDms.Auth.Infrastructure \
  --startup-project src/CloudDms.Auth.API \
  --connection "Server=127.0.0.1;Port=3308;Database=cloud_dms_auth;User=auth_service;Password=<AUTH_MYSQL_PASSWORD>;SslMode=Required"
```

### Bước 4 — Bootstrap tài khoản SystemAdmin

Trước khi chạy, đặt các biến môi trường sau trong cùng phiên (thay giá trị thực):

```powershell
$env:BOOTSTRAP_ADMIN_EMAIL      = "admin@example.com"
$env:BOOTSTRAP_ADMIN_PASSWORD   = "MatKhauManhO@123"
$env:BOOTSTRAP_ADMIN_FIRST_NAME = "Admin"
$env:BOOTSTRAP_ADMIN_LAST_NAME  = "System"
```

Các biến `ConnectionStrings__DMS`, `ConnectionStrings__Auth`, `PasswordHashOptions__WorkFactor`
đã được sinh tự động vào `deploy/.local/dev/bootstrap.env` ở Bước 1.

Nạp `bootstrap.env` vào phiên hiện tại, sau đó chạy bootstrap tool:

**PowerShell:**
```powershell
Get-Content deploy\.local\dev\bootstrap.env | ForEach-Object {
    if ($_ -match '^\s*([^#][^=]*)=(.*)$') {
        [System.Environment]::SetEnvironmentVariable($Matches[1].Trim(), $Matches[2].Trim(), 'Process')
    }
}
dotnet run --project tools/CloudDms.Bootstrap -- --system-admin
```

**Bash:**
```bash
set -a; source deploy/.local/dev/bootstrap.env; set +a
dotnet run --project tools/CloudDms.Bootstrap -- --system-admin
```

Kết quả mong đợi:
```
SystemAdmin account created. UserId=<guid>
```

> Bootstrap ghi thẳng vào DB. Redis vẫn còn trống — `SecurityRecoveryWorker` sẽ dựng snapshot
> (bao gồm admin) khi Auth API và DMS API khởi động lần đầu.

### Bước 5 — Khởi động các API

Mở hai terminal riêng:

```bash
# Terminal 1 — Auth API
dotnet run --project src/CloudDms.Auth.API

# Terminal 2 — DMS API
dotnet run --project src/CleanArchCqrs.API
```

Log DMS cần có dòng:
```
Security recovery generation ...
```

### Bước 6 — Khởi động Frontend

```bash
cd Cloud-DMS-FE
npm run dev
```

Mở trình duyệt tại: **https://localhost:8443**

---

## Khắc phục sự cố

| Triệu chứng | Nguyên nhân | Cách xử lý |
|---|---|---|
| Trình duyệt báo chứng chỉ hết hạn | Chứng chỉ dev đã quá hạn | Chạy `New-DevSecrets.ps1 -Force`, khởi động lại container |
| Đăng nhập trả về 503 | `SecurityRecoveryWorker` chưa dựng xong snapshot | Xem log DMS/Auth, đợi thêm hoặc restart Auth API |
| Login trả về 401/CSRF error | Cookie session chưa được thiết lập đúng | Xoá cookie trình duyệt, thử lại |

---

## Lưu ý quan trọng cho nhóm

### Token không còn chứa quyền (permissions)

Kể từ phiên bản này, JWT **không còn nhúng danh sách permission** vào payload.
Mọi kiểm tra quyền xảy ra server-side. Endpoint mới **bắt buộc** phải implement
`IAuthorizedRequest` (MediatR pipeline) để được kiểm tra quyền đúng cách.

### Swagger không gọi trực tiếp API được nữa

Swagger UI của DMS (`/swagger`) chỉ chạy ở chế độ development. Truy cập qua Kong: **https://localhost:8443/swagger**. Do Swagger chạy sau Kong, JWT phải được lấy qua Kong mới hợp lệ; không thể dùng Swagger để tự lấy token.
Kong là điểm duy nhất phát token hợp lệ, do đó:
- Swagger UI tại https://localhost:8443/swagger có thể test endpoint yêu cầu xác thực nếu nhập Bearer token lấy từ `/api/auth/login`.
- Nếu gặp lỗi CSRF hoặc CORS trong Swagger, dùng `curl`, Postman, hoặc script PowerShell qua `https://localhost:8443`.

### Script kết nối Google Drive

Dùng `scripts/Connect-GoogleDrive.ps1` (đã cập nhật) để gắn Google Drive làm storage provider.
Script đăng nhập qua Kong (`https://localhost:8443`) bằng tài khoản SystemAdmin, không còn tự ký JWT nữa.

```powershell
$cfg = Get-Content .\gdrive-credentials.json -Raw
.\scripts\Connect-GoogleDrive.ps1 -ConfigJson $cfg
```
