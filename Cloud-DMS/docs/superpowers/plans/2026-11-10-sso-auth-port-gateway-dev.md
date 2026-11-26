# Plan 2 — Kong và môi trường dev chạy dữ liệu thật — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Trình duyệt đi qua một cổng Kong duy nhất (`https://localhost:8443`) tới Auth API và DMS API chạy bằng `dotnet run`, dùng MySQL/Redis thật trong Docker, và DMS không còn cấp quyền giả ở Development.

**Architecture:** Port `Gateway/` từ nhánh SSO (`.worktrees/sso-auth-redis`, commit `9de10d9`), mở rộng route theo mục 7.4 của spec (mặc định chặn mọi `/api/*`, route vé tải file hẹp, route frontend). Docker chỉ chạy Kong, hai MySQL, Redis TLS. Auth và DMS chạy trên máy dev, nhận bí mật qua user-secrets do một script sinh. Gỡ toàn bộ nhánh `IsDevelopment()` trong đường xác thực DMS mà hai commit `d67fd59`, `d4cb25e` đã thêm.

**Tech Stack:** .NET 8, Kong OSS 3.9.3 (DB-less), MySQL 8.0.36, Redis 7.4.6 (TLS + ACL), Docker Compose, PowerShell 5.1, xUnit.

**Spec:** `docs/superpowers/specs/2026-11-08-sso-auth-port-design.md` (mục 4, 5, 7.2, 7.4, 7.6, 8). Chủ dự án xác nhận ngày 10/11/2026: không đổi gì trong spec.

**Nhánh:** tạo `feature/sso-auth-gateway-dev` từ HEAD hiện tại `fix/folder-tree-creation-storage` (đã chứa `main` + bản sửa storage `cbdbd74` + hai commit bypass cần gỡ).

## Global Constraints

- Kiến trúc đích: `Trình duyệt ──HTTPS──▶ Kong ├─ /api/auth/* ──mTLS──▶ Auth API ├─ /api/* ──mTLS──▶ DMS API └─ /* ──▶ FE`.
- "Gọi thẳng được DMS hoặc Auth mà không qua Kong" là thất bại.
- "Bất kỳ endpoint DMS nào quyết định quyền chỉ bằng claim trong JWT, hoặc đọc bảng quyền trong DB khi Redis lỗi" là thất bại.
- "Bí mật (khoá ký, mật khẩu DB, chứng chỉ) bị commit vào repo hoặc nằm trong `appsettings*.json`" là thất bại. Bí mật dev nằm trong user-secrets hoặc `deploy/.local/` (đã gitignore).
- Access token RS256, sống 5 phút, claim `iss, aud, sub, sid, jti, iat, nbf, exp, auth_key`, `aud = cloud-dms-api`.
- Kong: route DMS mặc định từ chối; chỉ ngoại lệ `GET /api/files/{id}/download?ticket=`; xoá header danh tính do client gửi; rate limit `login` và `google/start` theo IP.
- Mã lỗi: 401 token/phiên sai, 403 policy từ chối, 429 khoá/rate limit kèm `Retry-After`, 503 Redis/snapshot chưa sẵn sàng.
- Pin Kong `kong:3.9.3@sha256:92035d16d7ff86b7bc12fb1d0090d29357d924238b1880f78735f3f2fea6b631`, MySQL `mysql:8.0.36`, Redis `redis:7.4.6`.
- Không thêm microservice, không đổi Clean Architecture/MediatR. Tài liệu tiếng Việt.
- Không động tới MySQL cục bộ cổng 3306 đang có (`CloudDms`). Môi trường mới dùng container riêng.

## Quyết định của Claude (chủ dự án cần đọc)

1. Origin dev duy nhất là `https://localhost:8443` (Kong). Kong chuyển `/` sang Vite tại `http://host.docker.internal:3000`.
2. Auth nghe `https://0.0.0.0:7443` (Program.cs bắt buộc cổng này), DMS nghe **chỉ** `https://0.0.0.0:7444`, cả hai bắt client certificate. Bind `0.0.0.0` vì container Kong gọi vào máy qua `host.docker.internal`; Windows Firewall có thể hỏi một lần.
3. Chứng chỉ dev có hạn 90 ngày (fixture SSO là 2 ngày), lưu ở `deploy/.local/dev`. CA dev được import vào `Cert:\CurrentUser\Root` để .NET tin Redis TLS và Chrome/Edge tin Kong.
4. `iss = https://localhost:8443`, `aud = cloud-dms-api` (giá trị Auth đang viết cứng).
5. MySQL dev mới ở `127.0.0.1:3307` (DMS) và `127.0.0.1:3308` (Auth), volume bền vững. Không dump/drop DB cũ cổng 3306 nữa vì không còn dùng tới; bước "xoá dữ liệu cũ" ở spec 7.6 thành không cần thiết.
6. Vấn đề "DMS tự parse JWT" (báo cáo review, mục 8): bổ sung test biên còn thiếu thay vì thay parser. Kong đã kiểm chữ ký/`exp`/`nbf` trước DMS.
7. Xoá migration `20261106175551_SeedLocalSystemAdmin` (spec 7.6: "không được commit") và `deploy/dev-certs/dev-signing.pub.pem`; `scripts/Connect-GoogleDrive.ps1` chuyển sang đăng nhập thật qua Kong.

## Review Focus

- Gọi thẳng `https://localhost:7444` hoặc `:7443` không có client certificate của Kong → bắt tay TLS thất bại. Kiểm ở Task 6, dòng 1–2 của ma trận.
- Biến thể hoa/thường `/API/AUTH/LOGIN` → vẫn dính rate limit. Kiểm ở Task 6, dòng 9.
- `POST /api/files/{id}/download` (sai phương thức) hoặc `/api/files/{id}/download/x` → phải đi route có JWT (401), không lọt route vé. Kiểm ở Task 3 (`DownloadTicketRoute_IsGetOnlyWithoutPlugins`) và Task 6, dòng 6.
- Route nghiệp vụ không nằm trong danh sách cũ của SSO (`/api/notifications`, `/api/me`) → bắt buộc JWT. Kiểm ở Task 6, dòng 4–5.
- Redis dừng giữa chừng → DMS trả 503, không đọc DB thay thế và không cấp quyền mặc định. Kiểm ở Task 6, bước 3.

---

### Task 1: Gỡ chế độ cấp quyền giả trong DMS

**Files:**
- Modify: `src/CleanArchCqrs.API/Authentication/KongTokenAuthenticationHandler.cs` (bỏ tham số `IWebHostEnvironment env`, bỏ khối `if (!env.IsDevelopment())` dòng 34–42 để luôn kiểm HTTPS + chứng chỉ, bỏ nhánh `if (env.IsDevelopment())` dòng 157–169 để luôn đọc snapshot Redis)
- Modify: `src/CleanArchCqrs.API/Authentication/GatewayCertificateValidator.cs` (constructor về lại `GatewayCertificateValidator(IOptions<GatewayIdentityOptions> options)`, bỏ `if (env.IsDevelopment()) return;`)
- Modify: `src/CleanArchCqrs.API/Program.cs` (bỏ khối `BackgroundServiceExceptionBehavior.Ignore` dòng 39–45; Rs256KeyCache về lại `new Rs256KeyCache(sp.GetRequiredService<IOptions<GatewayIdentityOptions>>().Value)`; khối mTLS dòng 136–157 chạy ở **mọi** môi trường và ném `ArgumentException("DMS upstream TLS certificate is required.")` khi `UpstreamTls:CertificatePath` rỗng)
- Delete: `src/CleanArchCqrs.Infrastructure/Migrations/20261106175551_SeedLocalSystemAdmin.cs`, `...SeedLocalSystemAdmin.Designer.cs`
- Test: `tests/CloudDms.UnitTests/Authentication/KongTokenAuthenticationHandlerTests.cs`, `tests/CleanArchCqrs.Tests/Migrations/ForbiddenMigrationTests.cs` (tạo mới)

**Interfaces:**
- Produces: `KongTokenAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions>, ILoggerFactory, UrlEncoder, GatewayCertificateValidator, IOptions<GatewayIdentityOptions>, Rs256KeyCache, IAccessSnapshotStore)` (đúng chữ ký test đang dùng ở dòng 139). `GatewayCertificateValidator(IOptions<GatewayIdentityOptions>)`.

- [ ] **Step 1: Xác nhận test hiện không biên dịch** (chưa kiểm chứng lúc viết plan vì API đang chạy giữ file DLL)

Dừng mọi `dotnet run` của DMS, rồi chạy: `dotnet build tests/CloudDms.UnitTests`
Expected: FAIL, lỗi thiếu tham số `env` ở `KongTokenAuthenticationHandlerTests.cs:71` và `:139`. Nếu build xanh, ghi lại và tiếp tục.

- [ ] **Step 2: Viết test chặn cấp quyền giả**

Trong `KongTokenAuthenticationHandlerTests`:

```csharp
[Fact]
public async Task ValidToken_NeverGrantsSystemAdminBeyondSnapshot()
{
    var store = BuildDefaultSnapshotStore(roles: new HashSet<string> { "Employee" }, permissions: new HashSet<string> { "file.download" });
    var (handler, _) = BuildHandler(snapshotStore: store, bearerToken: BuildToken());
    var result = await handler.AuthenticateAsync();
    result.Succeeded.Should().BeTrue();
    result.Principal!.FindAll(ClaimTypes.Role).Select(c => c.Value).Should().BeEquivalentTo(["Employee"]);
    result.Principal!.FindAll("permission").Select(c => c.Value).Should().BeEquivalentTo(["file.download"]);
}
```

(`BuildToken()` = helper tạo token hợp lệ mà các test hiện có đang dùng; giữ đúng tên helper trong file.)

Tạo `ForbiddenMigrationTests`:

```csharp
[Fact]
public void SeedLocalSystemAdminMigration_IsNotShipped() =>
    typeof(AppDbContext).Assembly.GetTypes().Should().NotContain(t => t.Name == "SeedLocalSystemAdmin");
```

- [ ] **Step 3: Chạy test để thấy fail**

Run: `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~ForbiddenMigrationTests"`
Expected: FAIL (migration còn tồn tại). `CloudDms.UnitTests` vẫn chưa biên dịch.

- [ ] **Step 4: Sửa handler, validator, Program.cs; xoá hai file migration**

Theo mục Files ở trên. Không sửa `AppDbContextModelSnapshot.cs`: migration này chỉ chèn dữ liệu.

- [ ] **Step 5: Chạy lại toàn bộ test liên quan**

Run: `dotnet test tests/CloudDms.UnitTests` và `dotnet test tests/CleanArchCqrs.Tests` (không dùng `--no-build`)
Expected: PASS hết, gồm `NoClientCertificate_Fails`, `ValidToken_SetsSnapshotAndRoleClaimsFromRedis` và hai test mới.

- [ ] **Step 6: Commit**

```bash
git add -A src/CleanArchCqrs.API src/CleanArchCqrs.Infrastructure/Migrations tests/CloudDms.UnitTests tests/CleanArchCqrs.Tests
git commit -m "fix(security): go che do cap quyen gia o Development, bo migration seed admin"
```

---

### Task 2: Bổ sung test biên cho bộ kiểm tra JWT của DMS

**Files:**
- Test: `tests/CloudDms.UnitTests/Authentication/KongTokenAuthenticationHandlerTests.cs`
- Modify (chỉ khi test fail): `src/CleanArchCqrs.API/Authentication/KongTokenAuthenticationHandler.cs`

**Interfaces:** dùng `BuildHandler(...)` và helper tạo token sẵn có; có thể thêm tham số tuỳ chọn vào helper tạo token để ghi đè từng claim/header.

- [ ] **Step 1: Viết bốn test**

Mỗi test chỉ assert `result.Succeeded.Should().BeFalse()`:
- `NotBeforeInFuture_Fails`: `nbf = now + 120`.
- `IssuedAtInFuture_Fails`: `iat = now + 120`.
- `DuplicateClaimName_Fails`: payload JSON viết tay chứa hai khoá `"sub"`.
- `SubjectNotGuid_Fails`: `sub = "admin"`.
- `OversizedAuthorizationHeader_Fails`: header dài 16 400 ký tự.

- [ ] **Step 2: Chạy test**

Run: `dotnet test tests/CloudDms.UnitTests --filter "FullyQualifiedName~KongTokenAuthenticationHandlerTests"`
Expected: PASS. Nếu test nào fail, sửa handler đúng chỗ kiểm tra tương ứng rồi chạy lại đến khi PASS.

- [ ] **Step 3: Commit**

```bash
git add tests/CloudDms.UnitTests
git commit -m "test(security): them test bien cho kiem tra JWT tai DMS"
```

---

### Task 3: Port cấu hình Kong và mở rộng route

**Files:**
- Create: `Gateway/kong.yml.template`, `Gateway/render-config.ps1`, `Gateway/README.md` (port từ `.worktrees/sso-auth-redis/Gateway/`, README viết lại ngắn cho route mới)
- Test: `tests/CloudDms.UnitTests/Gateway/KongTemplateTests.cs` (tạo mới; đọc file template từ repo root)

**Interfaces:**
- Produces: `render-config.ps1 -PublicKeyPath <pem> -CredentialSelector <sel> -UpstreamCaPath <crt> -DmsUrl <https origin> -AuthUrl <https origin> -FrontendUrl <http(s) origin> -OutputPath <.../.local/...>`. Các tham số đổi khoá (`-Previous*`, `-RotationStartedAt`) giữ nguyên như bản SSO.

Template khác bản SSO ở đúng các điểm sau:

| Service | Route | Paths | Ghi chú |
|---|---|---|---|
| `dms` | `dms-api` | `["/api/"]` (prefix) | Plugin `jwt` giữ nguyên config SSO (`key_claim_name: auth_key`, `claims_to_verify: [exp, nbf]`, `maximum_expiration: 300`). Thay regex danh sách tiền tố cũ. |
| `dms-download-ticket` | `dms-download-ticket` | `["~/api/files/[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}/download$"]`, `methods: ["GET"]`, `regex_priority: 10` | Cùng `__DMS_URL__` và TLS như `dms`, **không** có plugin. |
| `auth` | `auth-login`, `auth-google-start`, `auth-public` | giữ nguyên SSO; `auth-public` đổi thành prefix `["/api/auth"]` | Prefix dài hơn `/api/` nên thắng `dms-api`. |
| `frontend` | `frontend` | `["/"]` | `url: __FRONTEND_URL__`, không TLS verify với `http`. |

Plugin global `request-transformer` xoá header giữ nguyên SSO.

- [ ] **Step 1: Viết test cho template**

```csharp
[Fact] public void DmsApiRoute_IsCatchAllPrefixWithJwt() { /* service "dms": routes[0].paths == ["/api/"]; plugins chứa "jwt" với key_claim_name "auth_key", maximum_expiration 300 */ }
[Fact] public void DownloadTicketRoute_IsGetOnlyWithoutPlugins() { /* methods == ["GET"], plugins rỗng/không có, path regex khớp "/api/files/3f2504e0-4f89-11d3-9a0c-0305e82c3301/download" và không khớp ".../download/x" */ }
[Fact] public void NoRouteExposesInternalPaths() { /* không path nào bắt đầu bằng "/internal" hoặc "~/internal" */ }
[Fact] public void GlobalPluginStripsIdentityHeaders() { /* request-transformer.remove.headers chứa X-User-Id, X-Role, X-Permissions, X-Client-Cert */ }
```

Test thay các placeholder `__X__` bằng `"x"` (chuỗi JSON) trước khi `JsonDocument.Parse`.

- [ ] **Step 2: Chạy test, thấy fail**

Run: `dotnet test tests/CloudDms.UnitTests --filter "FullyQualifiedName~KongTemplateTests"`
Expected: FAIL (file template chưa có).

- [ ] **Step 3: Tạo template, renderer, README**

Renderer thêm `-FrontendUrl` (chấp nhận `http` hoặc `https`, không có path/credentials), thay `__FRONTEND_URL__`. Giữ nguyên kiểm tra `.local` của output và kiểm tra PEM public.

- [ ] **Step 4: Chạy test**

Run: như Step 2. Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add Gateway tests/CloudDms.UnitTests/Gateway
git commit -m "feat(gateway): port Kong, mac dinh chan moi /api, route ve tai file va frontend"
```

---

### Task 4: Docker Compose dev và script sinh bí mật

**Files:**
- Create: `deploy/compose.dev.yml`, `deploy/redis/redis.conf` (copy nguyên từ `.worktrees/sso-auth-redis/deploy/redis/redis.conf`), `scripts/New-DevSecrets.ps1`
- Modify: `src/CloudDms.Auth.API/CloudDms.Auth.API.csproj` (thêm `<UserSecretsId>cloud-dms-auth-<guid mới>`)
- Create/track: `src/CloudDms.Auth.API/appsettings.json` (hiện untracked, không có bí mật), `src/CloudDms.Auth.API/appsettings.Development.json`, `src/CloudDms.Auth.API/Properties/launchSettings.json`
- Modify: `src/CleanArchCqrs.API/appsettings.Development.json`, `src/CleanArchCqrs.API/Properties/launchSettings.json`

**Interfaces:**
- Produces: `scripts/New-DevSecrets.ps1 [-OutputDirectory deploy/.local/dev] [-Force]`. Kết quả: `deploy/.local/dev/{.env, kong.yml, bootstrap.env, certs/*, runtime/{kong,redis}/*}`, user-secrets của hai project, CA trong `Cert:\CurrentUser\Root`.

`compose.dev.yml` (project `cloud-dms-dev`):
- `kong`: image pin ở Global Constraints; env như `compose.security.yml` của SSO (`KONG_DATABASE: 'off'`, `KONG_PROXY_LISTEN: '0.0.0.0:8443 ssl'`, `KONG_CLIENT_SSL: 'on'`, access log off); `ports: ['127.0.0.1:8443:8443']`; `extra_hosts: ['host.docker.internal:host-gateway']`; mount `${DEV_SECRET_DIR}/kong.yml` và `${DEV_SECRET_DIR}/runtime/kong` read-only.
- `dms-mysql`: `127.0.0.1:3307:3306`, DB `cloud_dms`, user `dms_service`, volume `dms_mysql_data`.
- `auth-mysql`: `127.0.0.1:3308:3306`, DB `cloud_dms_auth`, user `auth_service`, volume `auth_mysql_data`.
- `redis`: `command: ['redis-server', '/usr/local/etc/redis/redis.conf', '--tls-auth-clients', 'no']`, `127.0.0.1:6380:6379`, volume `security_redis_data`.

`New-DevSecrets.ps1`: dựa trên `New-TestSecrets.ps1 -IncludeGateway` của SSO, khác ở:
- `-days 90`; dừng với thông báo rõ nếu thư mục đã có `certs/ca.crt` mà không có `-Force`.
- Không sinh `recovery-client`. DMS dùng một chứng chỉ `dms-client` cho cả provisioning lẫn recovery, vì cả hai đọc `AuthService:ClientCertificatePath`.
- Render `kong.yml` với `-DmsUrl https://host.docker.internal:7444 -AuthUrl https://host.docker.internal:7443 -FrontendUrl http://host.docker.internal:3000`.
- Ghi user-secrets bằng `dotnet user-secrets set --project <csproj> <key> <value>`:

| Project | Key | Giá trị |
|---|---|---|
| Auth | `ConnectionStrings:Auth` | `Server=127.0.0.1;Port=3308;Database=cloud_dms_auth;User=auth_service;Password=<random>;SslMode=Required` |
| Auth, DMS | `SecurityRedis:ConnectionString` | `127.0.0.1:6380,user=security,password=<random>,ssl=true,sslHost=localhost,abortConnect=false` |
| Auth | `Passwords:LoginKeySecret`, `Passwords:MutationKeySecret` | random 32 byte hex |
| Auth | `AccessTokens:CredentialSelector` / `AccessTokens:PrivateKeyPem` | `dev-<16 hex>` / nội dung `certs/access.key` |
| Auth | `InternalTls:CertificatePath` | `<abs>/certs/auth.pfx` |
| Auth | `ServiceCertificates:TrustedRootPaths:0`, `ServiceCertificates:AllowedClients:<kongPin>`=`kong`, `ServiceCertificates:AllowedClients:<dmsPin>`=`dms`, `ServiceCertificates:RecoveryServices:0`=`dms`, `ServiceCertificates:CheckRevocation`=`false` | |
| DMS | `ConnectionStrings:DefaultConnection` | `Server=127.0.0.1;Port=3307;Database=cloud_dms;User=dms_service;Password=<random>;SslMode=Required;CharSet=utf8mb4` |
| DMS | `UpstreamTls:CertificatePath` | `<abs>/certs/dms.pfx` |
| DMS | `GatewayIdentity:TrustedRootPaths:0`, `GatewayIdentity:KongCertificateFingerprints:0`=`<kongPin>`, `GatewayIdentity:SigningKeyPaths:0`=`<abs>/certs/access.pub` | |
| DMS | `AuthService:BaseUrl`=`https://localhost:7443`, `AuthService:ClientCertificatePath`=`<abs>/certs/dms-client.pfx`, `AuthService:TrustedRootPaths:0`, `AuthService:CheckRevocation`=`false` | |

- Ghi `bootstrap.env` (dạng `KEY=VALUE`): `ConnectionStrings__DMS`, `ConnectionStrings__Auth` (cùng chuỗi trên), `PasswordHashOptions__WorkFactor=12`. Không ghi email/mật khẩu admin.
- `Import-Certificate -FilePath certs/ca.crt -CertStoreLocation Cert:\CurrentUser\Root` (Windows hiện hộp thoại xác nhận).
- In ra ngày hết hạn chứng chỉ. Không in bí mật.

File cấu hình không bí mật:
- Auth `appsettings.Development.json`: `AllowedHosts: "localhost;host.docker.internal"`, `BrowserSecurity:AllowedOrigins: ["https://localhost:8443"]`, `AccessTokens:Issuer: "https://localhost:8443"`, `Passwords:BCryptWorkFactor: 12`, `GoogleOidc:RedirectUri: "https://localhost:8443/api/auth/google/callback"`, `GoogleOidc:FrontendCallback: "https://localhost:8443/auth/google/callback"`.
- Auth `launchSettings.json`: một profile `CloudDms.Auth.API`, `commandName: Project`, `launchBrowser: false`, `ASPNETCORE_ENVIRONMENT=Development`, **không** có `applicationUrl` (Kestrel lấy từ `Kestrel:Endpoints:Internal`).
- DMS `appsettings.Development.json`: bỏ `ConnectionStrings` (chuyển sang user-secrets), `SecurityRedis.ConnectionString` (giữ các timeout), `GatewayIdentity.SigningKeyPaths/TrustedRootPaths/KongCertificateFingerprints`; đặt `GatewayIdentity.Issuer: "https://localhost:8443"`, `Audience: "cloud-dms-api"`; thêm `Kestrel:Endpoints:Upstream:Url: "https://0.0.0.0:7444"`, `ReadAccess:PublicApiOrigin: "https://localhost:8443"`.
- DMS `launchSettings.json`: profile dev bỏ `applicationUrl` http/https cũ để chỉ còn endpoint Kestrel ở trên.

- [ ] **Step 1: Kiểm tra compose hợp lệ trước khi có bí mật**

Run: `docker compose -f deploy/compose.dev.yml config --quiet`
Expected: FAIL báo thiếu `DEV_SECRET_DIR` (biến bắt buộc dạng `${DEV_SECRET_DIR:?Run scripts/New-DevSecrets.ps1}`).

- [ ] **Step 2: Viết compose, redis.conf, script, cấu hình; chạy script**

Run: `powershell -ExecutionPolicy Bypass -File scripts/New-DevSecrets.ps1`
Expected: tạo `deploy/.local/dev/kong.yml`; `dotnet user-secrets list --project src/CloudDms.Auth.API` liệt kê đủ các key ở bảng trên; chạy lại không `-Force` thì dừng với thông báo.

- [ ] **Step 3: Dựng container**

Run: `docker compose --project-name cloud-dms-dev --env-file deploy/.local/dev/.env -f deploy/compose.dev.yml up -d` rồi `docker compose --project-name cloud-dms-dev -f deploy/compose.dev.yml ps`
Expected: bốn service `running`; `docker logs cloud-dms-dev-kong-1` không có lỗi parse config.

- [ ] **Step 4: Kiểm tra không có bí mật nào bị stage**

Run: `git status --short` và `git diff --cached | Select-String -Pattern "PRIVATE KEY|Password=[^;<]"`
Expected: không có file nào dưới `deploy/.local/`; lệnh tìm không trả dòng nào.

- [ ] **Step 5: Commit**

```bash
git add deploy/compose.dev.yml deploy/redis scripts/New-DevSecrets.ps1 src/CloudDms.Auth.API/CloudDms.Auth.API.csproj src/CloudDms.Auth.API/appsettings.json src/CloudDms.Auth.API/appsettings.Development.json src/CloudDms.Auth.API/Properties/launchSettings.json src/CleanArchCqrs.API/appsettings.Development.json src/CleanArchCqrs.API/Properties/launchSettings.json
git commit -m "feat(dev): compose Kong/MySQL/Redis va script sinh bi mat dev qua user-secrets"
```

---

### Task 5: Dựng schema, tài khoản SystemAdmin, bỏ khoá ký dev cũ

**Files:**
- Delete: `deploy/dev-certs/dev-signing.pub.pem`; bỏ dòng `deploy/dev-certs/dev-signing.pem` khỏi `.gitignore`
- Modify: `scripts/Connect-GoogleDrive.ps1` (bỏ tự ký JWT; đăng nhập qua Kong: `GET https://localhost:8443/api/auth/csrf` với `WebSession`, `POST /api/auth/login` kèm `X-CSRF-TOKEN` và header `Origin: https://localhost:8443`, lấy `accessToken`; email/mật khẩu nhận qua `Read-Host`/`-AsSecureString`, `$ApiBase` mặc định `https://localhost:8443`)
- Create: `docs/dev-environment.md`

**Interfaces:** Consumes Task 4 (user-secrets, `bootstrap.env`, compose). Consumes `tools/CloudDms.Bootstrap` hiện có (không sửa).

`docs/dev-environment.md` ghi đúng thứ tự (thứ tự này quan trọng: bootstrap ghi thẳng DB, Redis còn trống nên khi Auth/DMS khởi động, `SecurityRecoveryWorker` sẽ dựng snapshot gồm cả admin):
1. `scripts/New-DevSecrets.ps1` (một lần).
2. `docker compose ... up -d`.
3. `dotnet ef database update --project src/CleanArchCqrs.Infrastructure --startup-project src/CleanArchCqrs.API` và tương tự với `src/CloudDms.Auth.Infrastructure` / `src/CloudDms.Auth.API`.
4. Nạp `bootstrap.env` vào biến môi trường của phiên, đặt `BOOTSTRAP_ADMIN_*`, chạy `dotnet run --project tools/CloudDms.Bootstrap -- --system-admin`.
5. `dotnet run --project src/CloudDms.Auth.API`, `dotnet run --project src/CleanArchCqrs.API`.
6. Ở `Cloud-DMS-FE`: `npm run dev`, mở `https://localhost:8443`.
7. Sửa sự cố: chứng chỉ hết hạn → `New-DevSecrets.ps1 -Force`; login trả 503 → xem log `SecurityRecoveryWorker`, Redis có thể chưa dựng xong.

Ghi thêm cho nhóm (spec mục 8): token không còn chứa quyền; endpoint mới phải đi qua `IAuthorizedRequest`; Swagger của DMS không gọi trực tiếp được nữa (phải qua Kong).

- [ ] **Step 1: Chạy bước 3–5 của tài liệu**

Expected: bootstrap in `SystemAdmin account created. UserId=...`; Auth và DMS khởi động không lỗi; log DMS có dòng `Security recovery generation ...`.

- [ ] **Step 2: Kiểm tra `rg "dev-signing" -g "!docs/**"`**

Expected: không còn kết quả.

- [ ] **Step 3: Commit**

```bash
git add -A deploy/dev-certs .gitignore scripts/Connect-GoogleDrive.ps1 docs/dev-environment.md
git commit -m "docs(dev): huong dan chay moi truong dev qua Kong, bo khoa ky dev"
```

---

### Task 6: Kiểm chứng đầu-cuối qua Kong

**Files:**
- Create: `scripts/Test-DevGateway.ps1` (PowerShell 5.1 không có `-SkipHttpErrorCheck`, nên đọc mã lỗi bằng `try/catch` và `$_.Exception.Response.StatusCode`; in bảng PASS/FAIL; exit 1 nếu có FAIL)
- Modify: `docs/superpowers/plans/2026-11-08-sso-auth-port-backend-verification.md` (thêm mục "Plan 2" ghi kết quả)

**Interfaces:** Consumes môi trường đang chạy từ Task 5; tài khoản admin nhập qua tham số `-Email` và `Read-Host -AsSecureString`.

- [ ] **Step 1: Viết script với ma trận mong đợi**

| # | Yêu cầu | Mong đợi |
|---|---|---|
| 1 | `GET https://localhost:7444/api/me` không client cert | lỗi bắt tay TLS |
| 2 | `GET https://localhost:7443/api/auth/csrf` không client cert | lỗi bắt tay TLS |
| 3 | `GET https://localhost:8443/api/auth/csrf` | 200, có `requestToken` |
| 4 | `GET https://localhost:8443/api/me` không token | 401 |
| 5 | `GET https://localhost:8443/api/notifications/unread-count` không token | 401 |
| 6 | `POST https://localhost:8443/api/files/3f2504e0-4f89-11d3-9a0c-0305e82c3301/download` không token | 401 |
| 7 | `GET https://localhost:8443/api/files/3f2504e0-4f89-11d3-9a0c-0305e82c3301/download?ticket=x` không token | không phải 401 của Kong (DMS trả 4xx về vé) |
| 8 | `GET https://localhost:8443/internal/identities/operations/x` | 404 |
| 9 | 31 lần `POST /API/AUTH/LOGIN` trong 1 phút | lần thứ 31 trả 429 |
| 10 | Login hợp lệ (CSRF + Origin) rồi `GET /api/me` với Bearer | 200, `roles` chứa `SystemAdmin` |
| 11 | Login rồi gửi `X-Role: SystemAdmin` + token của user thường | không ảnh hưởng (header bị xoá) — chạy khi đã có user thường |

- [ ] **Step 2: Chạy script**

Run: `powershell -ExecutionPolicy Bypass -File scripts/Test-DevGateway.ps1 -Email <admin>`
Expected: mọi dòng PASS. Nếu dòng 6 hoặc 7 sai, chỉnh `regex_priority`/kiểu path trong template (thứ tự ưu tiên regex/prefix của router Kong 3.9 phải được xác nhận bằng chính ma trận này), chạy lại Task 3 test và script.

- [ ] **Step 3: Kiểm tra Redis mất**

Run: `docker stop cloud-dms-dev-redis-1`, gọi lại dòng 10, rồi `docker start cloud-dms-dev-redis-1`.
Expected: trong lúc dừng, `/api/me` trả 503 (không 200, không 500); sau khi bật lại và recovery chạy xong, trả 200.

- [ ] **Step 4: Ghi kết quả vào bảng kiểm chứng và commit**

```bash
git add scripts/Test-DevGateway.ps1 docs/superpowers/plans/2026-11-08-sso-auth-port-backend-verification.md
git commit -m "test(gateway): kiem chung dau-cuoi qua Kong cho moi truong dev"
```
