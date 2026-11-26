# Cloud-DMS — Enterprise Multi-Tenant Cloud Document Management System

> Hệ thống Quản lý Tài liệu Đám mây Đa Doanh nghiệp (Multi-Tenant Document Management System) xây dựng theo kiến trúc **Clean Architecture** kết hợp mô hình **CQRS (Command Query Responsibility Segregation)**, hỗ trợ phân cấp hạn mức lưu trữ 4 tầng và đa nhà cung cấp đám mây (Google Drive, Microsoft OneDrive, S3/MinIO, Local Storage).
>
> Hệ thống gồm **hai service .NET 8 đứng sau Kong Gateway**: Auth Service sở hữu credential, danh tính Google, phiên và token; DMS API sở hữu hồ sơ người dùng, tổ chức, quyền và nghiệp vụ tài liệu. Mỗi service có database riêng, `UserId` là định danh chung. Kong xác thực access token RS256 trước khi chuyển request vào DMS qua mTLS.

---

## 🌟 Tính Năng Nổi Bật

- **Kiến trúc Multi-Tenant & RBAC 4 Cấp Độ:**
  - **System Admin**: Quản trị toàn hệ thống, đăng ký và cấu hình các Cloud Storage Provider, tạo Tenant mới, cấp hạn mức lưu trữ (Quota) cho Tenant và giám sát Audit Logs.
  - **Tenant Admin**: Quản trị tổ chức doanh nghiệp, quản lý các phòng ban, chỉ định Trưởng phòng (Department Admin) và phân bổ Quota tổng cho từng phòng ban.
  - **Department Admin**: Thiết lập phòng ban, mời/tạo nhân viên trong phòng ban và phân bổ hạn mức lưu trữ cá nhân cho từng nhân viên.
  - **Employee**: Tải lên, tải xuống, tìm kiếm phân trang và quản lý tài liệu cá nhân trong phạm vi dung lượng được cấp.

- **Mô Hình Quản Lý Hạn Mức Lưu Trữ 4 Tầng (Hierarchical Quota Management):**
  `Storage Provider (Pool Tổng) ➔ Tenant Quota (Gói Doanh Nghiệp) ➔ Department Quota (Phòng Ban) ➔ User Storage Quota (Cá Nhân)`
  Đảm bảo kiểm soát chặt chẽ dung lượng không vượt trần ở bất kỳ cấp độ nào.

- **Bảo Mật & Kiểm Soát Rủi Ro Mức Doanh Nghiệp:**
  - **Chống Race Condition Quota Overcommit**: Áp dụng cơ chế **Hai Pha (Two-Phase Verification)** kết hợp Transaction mức cô lập `IsolationLevel.Serializable` và `ExecutionStrategy.ExecuteAsync`. Tự động bồi hoàn dọn dẹp file Cloud nếu phát hiện vi phạm dung lượng khi upload đồng thời.
  - **Chống Brute-force & DoS (Rate Limiting)**: Kong giới hạn 30 requests/phút theo IP cho `/api/auth/login` và Google SSO; DMS API giới hạn theo process 30/phút cho tìm kiếm, 10/phút cho auth và 10/phút cho upload. Giới hạn theo process chưa bảo đảm global khi chạy nhiều replica.
  - **Access Token RS256 5 Phút + Refresh Token Rotation**: Access Token hạn 5 phút, giữ trong RAM trình duyệt (không ghi localStorage); Refresh Token là cookie HttpOnly/Secure có rotation, phiên tối đa 7 ngày; tự động thu hồi session khi đổi mật khẩu/khóa tài khoản. Khoá private chỉ nằm ở Auth Service, Kong chỉ giữ public key.
  - **Phân Quyền Fail-Closed Qua Redis**: Mọi quyết định phân quyền đọc từ snapshot trong Redis và revalidate version/stamp. Redis lỗi thì từ chối, không fallback về claim cũ hay query DB. Đăng nhập trả 503 nghĩa là tầng bảo mật chưa sẵn sàng, không phải sai mật khẩu.
  - **mTLS Gateway → Upstream**: DMS API bắt buộc client certificate của Kong ở mọi môi trường và tự kiểm RS256 bằng public key; Kong xoá sạch các header danh tính do client gửi (`X-User-Id`, `X-Role`, `X-Permissions`).
  - **Quét Mã Độc Tự Động (ClamAV)**: Kiểm tra virus theo giao thức TCP INSTREAM trước khi lưu trữ, áp dụng cơ chế **Fail-Closed** ở môi trường Production.
  - **Security Headers & CORS**: Bảo vệ chống XSS, Clickjacking, MIME-sniffing (`X-Content-Type-Options`, `X-Frame-Options`, `Referrer-Policy`) và cấu hình CORS chặt chẽ theo `Cors:AllowedOrigins`.

---

## 🛠️ Công Nghệ Sử Dụng

### Backend
- **Framework**: .NET 8 (C# 12), ASP.NET Core Web API — **hai service**: Auth API (`CloudDms.Auth.*`) và DMS API (`CleanArchCqrs.*`)
- **Gateway**: Kong OSS 3.9.3 DB-less, xác thực JWT RS256 và định tuyến `/api/auth` → Auth, `/api/` → DMS
- **Kiến trúc**: Clean Architecture (Domain, Application, Infrastructure, API) cho từng service
- **Design Pattern**: CQRS với **MediatR**, FluentValidation
- **ORM & Database**: Entity Framework Core 8, MySQL (Pomelo provider) — **DB riêng cho mỗi service**, `UserId` là định danh chung
- **Bảo mật & Token**: JWT RS256 do Auth Service phát, BCrypt.Net, Redis (session + snapshot phân quyền), Data Protection key ring
- **Tìm kiếm**: MySQL full-text + semantic E5 (sidecar Python) qua Qdrant, hợp nhất bằng RRF
- **Cloud Integrations**: Google Drive API v3, Microsoft Graph API, S3/MinIO, Local Storage, MailKit (SMTP), ClamAV

### Frontend
- **Framework**: React 19, TypeScript
- **Tooling**: Vite, TailwindCSS, Lucide Icons
- **HTTP Client**: Axios với Interceptor tự động Refresh Token và xử lý lỗi đồng bộ

---

## 🏛️ Cấu Trúc Dự Án (Clean Architecture)

```
Cloud-DMS/
├── src/
│   ├── CleanArchCqrs.Domain/           # Entity nghiệp vụ (Tenant, User, Department, FileEntry, Quota...)
│   ├── CleanArchCqrs.Application/      # CQRS Commands & Queries, DTOs, Behaviors, Interfaces
│   ├── CleanArchCqrs.Infrastructure/   # EF Core, storage adapter, Redis, search, 14 background worker
│   ├── CleanArchCqrs.API/              # Controllers, Middleware, Rate Limiter, mTLS Kestrel, Program.cs
│   ├── CloudDms.Auth.Domain/           # Credential, Google identity, session, refresh token
│   ├── CloudDms.Auth.Application/      # Use case đăng nhập/refresh/logout/invitation
│   ├── CloudDms.Auth.Infrastructure/   # Auth DB, Redis bảo mật, Google OIDC, phát JWT RS256
│   └── CloudDms.Auth.API/              # AuthController, GoogleAuthController, endpoint nội bộ mTLS
├── Gateway/                            # Kong DB-less: kong.yml.template + render-config.ps1
├── services/                           # Sidecar Python: embedding (E5), preview (LibreOffice)
├── tools/CloudDms.Bootstrap/           # Tạo tài khoản SystemAdmin đầu tiên
├── scripts/dev/                        # start.ps1 / stop.ps1 / Test-DevReady.ps1 cho máy dev
├── deploy/                             # Compose cho dev, integration và search/read
├── tests/                              # 5 project test .NET + benchmark k6
├── docs/                               # Đặc tả phân quyền, runbook, báo cáo kiểm chứng
├── sdd/ và .sdd/features/              # Spec, plan, design theo tính năng
└── ../Cloud-DMS-FE/                    # Checkout Frontend React Vite cùng cấp (repo Git riêng)
    └── src/
        ├── features/                   # auth, system-admin, tenants, department-admin, user, quota...
        ├── api/                        # axiosClient, authClient, refresh token interceptor
        └── layouts/                    # MainLayout, Sidebar, Navbar
```

Hai thư mục `Cloud-DMS` và `Cloud-DMS-FE` là **hai repository Git độc lập** và phải nằm cạnh nhau: `scripts/dev/start.ps1` tìm frontend theo đường dẫn tương đối `..\Cloud-DMS-FE`.

---

## 🚀 Hướng Dẫn Cài Đặt & Khởi Chạy

### 1. Yêu Cầu Môi Trường
- Docker Desktop (Compose 2.24.4 trở lên) — **bắt buộc**, hạ tầng chạy trong container
- .NET 8.0 SDK trở lên, EF Core CLI (`dotnet tool install --global dotnet-ef`)
- Node.js LTS & npm
- **Không cần cài MySQL, Redis hay ClamAV trên máy** — tất cả chạy trong Docker
- Visual Studio 2022 nếu muốn debug bằng `start.ps1 -Debug`
- Nếu PowerShell báo `running scripts is disabled`: `Set-ExecutionPolicy -Scope CurrentUser RemoteSigned`

### 2. Sinh Dev Secrets (chạy một lần duy nhất)

Không sửa connection string hay secret vào `appsettings.json`. Toàn bộ chứng chỉ, mật khẩu DB và signing key được sinh ra ngoài mã nguồn và nạp qua User Secrets:

```powershell
.\scripts\New-DevSecrets.ps1
```

Script sinh chứng chỉ TLS/mTLS cho Kong, Auth API, DMS API và Redis; sinh mật khẩu ngẫu nhiên cho MySQL/Redis vào `deploy/.local/dev/` (đã gitignore); đặt User Secrets cho cả hai API; rồi import CA vào Windows certificate store — **Windows sẽ hiện hộp thoại, phải bấm Yes**, nếu không trình duyệt sẽ báo chứng chỉ không tin cậy ở `https://localhost:8443`.

Script cố tình báo lỗi nếu secrets đã tồn tại. Chỉ dùng `-Force` khi chứng chỉ hết hạn (sau 90 ngày).

> `dotnet run --project src/CleanArchCqrs.API` **không còn chạy được một mình**: DMS API bắt buộc có `UpstreamTls:CertificatePath` và sẽ throw khi khởi động nếu thiếu. Luôn khởi động bằng `scripts/dev/start.ps1`.

### 3. Khởi Tạo Database và Tài Khoản Quản Trị

Startup **không** tự migrate hay seed (`Database:InitializeOnStartup` mặc định `false`). Phải làm thủ công, và **cả hai database đều cần migration** — Auth API không tự migrate như DMS API, đây là nguyên nhân 503 hay gặp nhất sau khi clone mới.

```powershell
.\scripts\dev\start.ps1   # bật hạ tầng để có MySQL; hai API sẽ báo lỗi kết nối DB vì database còn trống
```

Cả hai EF context **bắt buộc truyền connection string tường minh** (`DesignTimeAppDbContextFactory` throw nếu thiếu biến môi trường, `DesignTimeAuthDbContextFactory` hardcode cổng 3306 sai). Lệnh đầy đủ tự đọc mật khẩu từ `deploy\.local\dev\.env`: xem [scripts/dev/README.md](scripts/dev/README.md).

Sau migration, tạo tài khoản SystemAdmin đầu tiên — **bỏ bước này thì không có tài khoản nào để đăng nhập**:

```powershell
$env:BOOTSTRAP_ADMIN_EMAIL    = "admin@example.com"
$env:BOOTSTRAP_ADMIN_PASSWORD = "<mật khẩu đủ mạnh>"
dotnet run --project tools/CloudDms.Bootstrap -- --system-admin
```

Kết quả mong đợi: `SystemAdmin account created. UserId=<guid>`. Tài khoản demo `admin@clouddms.com` trong `DbInitializer` chỉ được seed khi bật `Database:InitializeOnStartup=true`, nên không dùng cho luồng chuẩn.

### 4. Khởi Chạy Full-stack trên Máy Dev

Mọi lệnh chạy từ thư mục gốc repo `Cloud-DMS`:

```powershell
.\scripts\dev\start.ps1          # Auth API + DMS API chạy bằng dotnet run
.\scripts\dev\start.ps1 -Debug   # mở Visual Studio và bắt đầu debug
.\scripts\dev\stop.ps1           # dừng tất cả, giữ nguyên dữ liệu/volume/image
```

`start.ps1` bật Kong + hai MySQL + Redis bảo mật, kèm ClamAV, embedding, preview, Qdrant, rồi chạy Auth API, DMS API và frontend trong ba cửa sổ PowerShell riêng.

**Vào ứng dụng ở <https://localhost:8443>** (qua Kong). Không gọi trực tiếp API.

| Thành phần | Cổng |
|---|---|
| Kong Gateway | 8443 |
| Auth API | 7443 |
| DMS API | 7444 |
| Frontend dev | 3000 |
| MySQL DMS / Auth | 3307 / 3308 |
| Redis bảo mật / Redis app | 6380 / 6379 |
| ClamAV / embedding / preview / Qdrant | 3310 / 8001 / 8002 / 6333 |

**Luôn bật bằng `start.ps1`.** Bật compose tay sẽ thiếu `DEV_SECRET_DIR` và Kong không khởi động được. Lần đầu chạy lâu: tải model embedding (~470MB), build image, tải ClamAV; ClamAV cần 1–2 phút mới quét được file upload.

Swagger của DMS API chỉ bật ở môi trường `Development` và nằm ở gốc service, nhưng Kestrel bắt buộc client certificate của Kong nên **không mở được bằng trình duyệt thường**. Health check: Auth API có `GET /health/live` và `GET /health/ready`; DMS API hiện không có endpoint health.

#### Không đăng nhập được ("hệ thống xác thực chưa sẵn sàng")

Đây là HTTP 503 từ tầng bảo mật và có nhiều nguyên nhân khác nhau cùng hiện một thông báo. Đừng đoán — chạy script chẩn đoán chỉ-đọc:

```powershell
.\scripts\dev\Test-DevReady.ps1
```

Script kiểm tra lần lượt dev secrets, container, migration của **cả hai** database, user secrets, vân tay chứng chỉ mTLS giữa DMS và Auth, cổng dịch vụ, rồi `security:meta`; thoát mã 0 khi mọi thứ đạt, mã 1 kèm danh sách việc cần làm.

> `deploy/Start-Local.ps1`, `deploy/Stop-Local.ps1` và `deploy/compose.local.yml` là đường chạy **cũ, có trước khi tách Auth Service** — chúng không biết Kong lẫn Auth API. Không dùng cho kiến trúc hiện tại. Triển khai search/read dùng `deploy/compose.search-read.yml` và [runbook riêng](docs/search-read-runbook.md).

### 5. Chạy Kiểm Thử Tự Động (Automated Testing)

Năm project test .NET:

```bash
dotnet build dotnet-clean-architecture-cqrs-starter.sln
dotnet test tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj        # gồm guardrail kiến trúc
dotnet test tests/CloudDms.SecurityTests/CloudDms.SecurityTests.csproj
dotnet test tests/AuthService.UnitTests/AuthService.UnitTests.csproj
dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj
dotnet test tests/CloudDms.IntegrationTests/CloudDms.IntegrationTests.csproj  # cần MySQL thật
dotnet test --filter "FullyQualifiedName~LayerDependencyTests"         # chạy một class
```

`tests/CloudDms.UnitTests/Architecture/` là guardrail làm fail build khi vi phạm: `LayerDependencyTests` (chiều phụ thuộc Clean Architecture), `EndpointAuthorizationCoverageTests` (mọi action phải authenticated hoặc nằm trong allowlist anonymous — thêm/bớt endpoint anonymous phải sửa cả `AnonymousAllowlist` và `ExpectedAllowlistCount`), `NoLegacyAuthTests`.

### 6. Chạy Frontend Thủ Công

`start.ps1` đã tự chạy frontend. Nếu cần chạy riêng, từ checkout cùng cấp `../Cloud-DMS-FE` (dùng `npm.cmd` để PowerShell không chặn `npm.ps1`):

```powershell
npm.cmd ci
npm.cmd run dev            # Vite cổng 3000, nhưng truy cập qua Kong 8443
npm.cmd run lint           # = tsc --noEmit; build production không thay thế được bước này
npm.cmd test               # Vitest
npm.cmd run test:e2e:all   # Playwright qua https://localhost:8443, cần stack đang chạy
```

---

## 📚 Tài Liệu Đặc Tả & Báo Cáo Dự Án

- **Đặc tả Phân hệ & Nghiệp vụ:**
  - [00. Tổng quan hệ thống và Quota](./docs/00_TONG_QUAN_HE_THONG_VA_QUOTA.md)
  - [01. Phân hệ System Admin](./docs/01_ROLE_SYSTEM_ADMIN.md)
  - [02. Phân hệ Tenant Admin](./docs/02_ROLE_TENANT_ADMIN.md)
  - [03. Phân hệ Department Admin](./docs/03_ROLE_DEPARTMENT_ADMIN.md)
  - [04. Phân hệ Nhân viên (Employee)](./docs/04_ROLE_EMPLOYEE.md)
- **Kiến trúc & Bảo mật:**
  - [ARCHITECTURE.md](./ARCHITECTURE.md) — bốn tầng, phụ thuộc và phần đã triển khai trong mã
  - [SECURITY.md](./SECURITY.md) — hành vi bảo mật thật và các giới hạn chưa kiểm chứng
  - [Gateway/README.md](./Gateway/README.md) — route Kong, plugin và cách render cấu hình
- **Vận hành & Kiểm chứng:**
  - [scripts/dev/README.md](./scripts/dev/README.md) — chạy trên máy dev, lệnh migration đầy đủ, khắc phục sự cố
  - [Kế hoạch kiểm thử release](./docs/05_KE_HOACH_KIEM_THU_RELEASE_PRODUCTION.md)
  - [Runbook search/read](./docs/search-read-runbook.md) và [kết quả kiểm chứng](./docs/search-read-validation.md)
- **Quy tắc đóng góp:** [AGENTS.md](./AGENTS.md), [CONSTITUTION.md](./CONSTITUTION.md), [hướng dẫn điều hướng mã nguồn](./docs/claude-code-project-guide.md)

---
© 2026 Cloud-DMS Engineering Team. All rights reserved.

