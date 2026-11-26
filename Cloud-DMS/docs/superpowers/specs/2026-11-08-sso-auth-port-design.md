# Thiết kế: Đưa kiến trúc xác thực SSO vào nhánh nghiệp vụ hiện tại

Ngày: 08/11/2026 · Nhánh đích: `anhThanh_testAuth` · Nguồn xác thực: `origin/codex/sso-auth-redis` (commit `9de10d9`)

## 1. Mục đích và lý do

Cloud DMS sẽ lên server thật trên internet, có người dùng và dữ liệu thật. Chủ dự án muốn hệ thống xác thực và phân quyền đủ an toàn để chống người ngoài đột nhập (đoán mật khẩu, trộm token, giả token) và chống người trong vượt quyền (nhân viên đã bị khoá hoặc bị giáng quyền nhưng vẫn cố truy cập).

Hiện có hai nhánh lệch nhau:

- `anhThanh_testAuth` có toàn bộ nghiệp vụ mới nhất (đến 07/11): quota nhiều storage provider, drive, Kho chung, TenantAdmin tạm quản lý phòng khuyết trưởng phòng (interim), bàn giao khi nghỉ việc, uỷ quyền (`DelegationAssignment`), truyền file lớn, liên kết tệp vào Kho chung. Phần xác thực của nhánh này có lỗ hổng đã kiểm chứng (mục 3).
- `codex/sso-auth-redis` có kiến trúc xác thực hoàn chỉnh: Auth service riêng, Kong, RS256, phân quyền chỉ qua Redis, khoá mật khẩu, client trình duyệt giữ token trong RAM. Nhánh này dừng ở 10/10, và nghiệp vụ của nó đã cũ.

Không merge trực tiếp được: thử merge cho ra 113 file conflict, vì SSO từng được squash vào nhánh hiện tại (`d86f6c5`) rồi hai bên phát triển riêng. Vì vậy cách làm là **port** kiến trúc xác thực của SSO vào nhánh hiện tại, dùng code SSO làm nguồn tham chiếu. Không dùng `git merge`.

## 2. Mục tiêu, không làm, và thế nào là thất bại

**Mục tiêu**
- Kiến trúc đích đúng như `sdd/spec/sso-auth-spec.md` và `ARCHITECTURE.md` trên nhánh SSO (mục 5).
- Giữ nguyên toàn bộ nghiệp vụ và hành vi phân quyền nghiệp vụ của nhánh hiện tại.
- Bịt hết các lỗ hổng ở mục 3, mỗi lỗ hổng có test chứng minh.
- Đủ điều kiện triển khai lần đầu lên một server internet bằng Docker Compose, một tên miền, HTTPS.

**Không làm**
- Không sửa lỗi tạo cây thư mục trên OneDrive/Google Drive, không thử nghiệm thêm tài khoản storage. Đó là dự án sau.
- Không thêm tính năng nghiệp vụ mới.
- Không triển khai Redis Cluster/HA. Bản đầu dùng một Redis primary, như spec SSO.
- Không đăng ký tài khoản công khai. Tài khoản chỉ được tạo qua quản trị hoặc lời mời.
- Không đụng tới `Cloud-DMS-FE/clouddms---sysadmin-portal` (quyết định của Claude). Đây là bản mẫu giao diện: không gọi API nào, không được tham chiếu hay triển khai.

**Thất bại dù vẫn "chạy được"**
- Bất kỳ endpoint DMS nào quyết định quyền chỉ bằng claim trong JWT, hoặc đọc bảng quyền trong DB khi Redis lỗi.
- Token (access hoặc refresh) nằm ở `localStorage`, `sessionStorage`, IndexedDB hay trong URL. Ngoại lệ duy nhất là vé tải file (mục 7.4). Vé không phải token đăng nhập.
- Gọi thẳng được DMS hoặc Auth mà không qua Kong.
- Một quy tắc nghiệp vụ hiện có bị đổi hành vi một cách âm thầm, ví dụ TenantAdmin mất quyền tạm quản lý Kho chung.
- Bí mật (khoá ký, mật khẩu DB, chứng chỉ) bị commit vào repo hoặc nằm trong `appsettings*.json`.

## 3. Lỗ hổng đã kiểm chứng trên nhánh hiện tại

| # | Lỗ hổng | Bằng chứng |
|---|---|---|
| L1 | Logout, khoá tài khoản, đổi role chỉ có hiệu lực sau khi token hết hạn (tối đa 15 phút) với 52 endpoint | `PermissionPolicyProvider` chỉ kiểm tra claim `permission`/`role` (SystemAdmin bỏ qua mọi policy). Không có `OnTokenValidated` hay MediatR behavior kiểm tra phiên. Chỉ 15 handler file đi qua `IFileAccessService` mới đọc phiên trên Redis. |
| L2 | Không khoá tài khoản theo số lần sai mật khẩu | Không có code lockout. Chỉ có rate limit 10 request/phút theo IP. |
| L3 | Refresh token gia hạn vô hạn | `RefreshTokenCommand`: mỗi lần refresh đặt hạn mới `UtcNow.AddDays(7)`. |
| L4 | Dùng lại refresh token cũ không thu hồi cả phiên | Token cũ chỉ bị từ chối, không phát hiện trộm. |
| L5 | Refresh token lộ cho JavaScript | Login/refresh trả refresh token trong JSON, FE lưu vào `localStorage` (`AuthContext.tsx`, `axiosClient.ts`). Cookie HttpOnly vì thế mất tác dụng. |
| L6 | Không có CSRF/Origin check cho các route dùng cookie | Không có bộ lọc CSRF. |
| L7 | JWT HS256 mang quyền và tenant | Token cũ vẫn mang quyền cũ. Khoá đối xứng nằm cùng chỗ với API. |
| L8 | Bí mật nằm trong file cấu hình | Connection string kèm mật khẩu trong `appsettings.json` ở máy dev. |

## 4. Ràng buộc

- **Database sạch (chủ dự án chốt):** dữ liệu cũ trong MySQL `CloudDms` trên máy dev là dữ liệu không chuẩn và sẽ bị xoá. Hệ thống mới khởi tạo cả DMS DB lẫn Auth DB từ đầu bằng migration, chỉ kèm tài khoản test (mục 7.6). Không viết công cụ import credential.
- **Từ lúc khởi tạo sạch trở đi, dữ liệu được đối xử như dữ liệu thật.** Mọi migration sau đó phải không phá dữ liệu: có backup trước, không xoá cột hay bảng đang chứa dữ liệu trong cùng bước với việc ngừng dùng chúng.
- **Ngày lên server:** chủ dự án đã lùi mốc 10/11 để làm trọn kiến trúc. Không có hạn cứng mới.
- **Một người làm** trên nhánh này. Các thành viên khác code trên nhánh riêng và merge vào `main` (mục 8).
- **Ngăn xếp công nghệ giữ nguyên:** .NET 8, Clean Architecture 4 tầng + MediatR, MySQL 8, Redis 7, React/Vite (FE), Docker Compose.
- **CI hiện tại:** GitHub Actions trên `ubuntu-latest` (`.github/workflows/ci.yml`), có gitleaks.
- **FE và API hiện ở hai origin khác nhau** (3052 và 7001). Kiến trúc đích yêu cầu cùng origin.

## 5. Kiến trúc đích (chủ dự án đã chốt: đúng như nhánh SSO)

```
Trình duyệt ──HTTPS──▶ Kong OSS (một tên miền)
                        ├─ /api/auth/*  ──mTLS──▶ Auth API ──▶ Auth MySQL
                        ├─ /api/*       ──mTLS──▶ DMS API  ──▶ DMS MySQL
                        │                  (JWT plugin RS256: exp/nbf)
                        └─ /*           ──────▶ FE tĩnh
Auth ◀──mTLS nội bộ──▶ DMS   (provisioning, reset mật khẩu, trạng thái phiên)
Auth, DMS ──▶ Redis bảo mật  (phiên, khoá mật khẩu, snapshot quyền, readiness)
```

Các quyết định của chủ dự án, lấy nguyên từ spec SSO:

- **Kong OSS** là cổng duy nhất. DMS và Auth chỉ nhận kết nối mTLS từ Kong, kèm kênh mTLS nội bộ giữa hai service.
- **Auth service riêng**, sở hữu credential, liên kết Google (issuer + sub), phiên, refresh token dạng băm, outbox. **DMS** sở hữu hồ sơ, tổ chức, role/permission, quota, file, share, bin, audit, cùng toàn bộ nghiệp vụ.
- **Access token** JWT RS256, sống 5 phút, chỉ nằm trong RAM của trình duyệt. Token gồm `iss, aud, sub, sid, jti, iat, nbf, exp, auth_key` và **không** chứa quyền hay tenant.
- **Refresh token** nằm trong cookie HttpOnly/Secure/SameSite=Lax, có rotation, hết hạn tuyệt đối sau 7 ngày. Dùng lại token cũ thì thu hồi cả family.
- **Khoá mật khẩu:** sai 5 lần trong cửa sổ trượt 30 phút thì khoá 30 phút. Google vẫn dùng được nếu tài khoản còn hoạt động.
- **Google:** OIDC Authorization Code + PKCE S256, state/nonce dùng một lần. Chỉ liên kết với tài khoản đã tồn tại. Callback không đưa token lên URL. Quy tắc liên kết theo nhánh hiện tại (mục 6), không theo cơ chế tự liên kết của SSO.
- **Phân quyền:** RBAC + PBAC + ReBAC, đánh giá **chỉ bằng dữ liệu Redis** cho mọi endpoint DMS. Thiếu snapshot hoặc Redis lỗi thì trả 503, không đọc DB thay thế.
- **Thay đổi quyền:** chặn phạm vi bị ảnh hưởng, ghi DB kèm outbox, worker publish lên Redis, rồi mới báo thành công. Trong lúc chờ thì trả 202 pending kèm `operationId`.
- **CSRF/Origin** cho mọi route dùng cookie. CORS chỉ cho phép origin đã cấu hình. HTTPS ở mọi kết nối public.
- **Mã lỗi:** 401 (token/phiên không hợp lệ), 403 (bị policy từ chối), 429 (khoá hoặc rate limit, kèm `Retry-After`), 503 (Redis hoặc snapshot chưa sẵn sàng).

## 6. Quy tắc nghiệp vụ: nhánh hiện tại thắng

Khi spec SSO khác với nghiệp vụ đã có trên nhánh hiện tại, **giữ hành vi của nhánh hiện tại** và đưa nó vào cơ chế đánh giá qua Redis. Các điểm đã biết:

- **TenantAdmin tạm quản lý phòng khuyết (interim):** được đọc/sửa/xoá trong Kho chung và đọc tệp của trưởng phòng cũ, không được chia sẻ. Spec SSO cấm TenantAdmin mọi quyền nội dung; ở đây giữ ngoại lệ interim. Đã có cờ `ShareGrant.IsInterim` (commit `afba113`). TenantAdmin không bao giờ được dùng share thật.
- **Uỷ quyền** (`DelegationAssignment`, migration `AddDelegationAssignments`), **bàn giao khi nghỉ việc, đổi phòng ban, liên kết tệp vào Kho chung, drive Personal/DepartmentShared:** giữ nguyên.
- **Tổ hợp role** (ví dụ `Employee` + `TenantAdmin` trên cùng user): giữ như nhánh hiện tại. Không áp hạn chế "không gán đồng thời" mà spec SSO mới chỉ đề xuất.
- **Quota:** dùng mô hình `QuotaAllocation` theo provider của nhánh hiện tại, không dùng mô hình quota của SSO. `QuotaBudgetService` (mô hình cũ, chưa ai gọi) nằm ngoài phạm vi.
- **Đăng nhập Google (chủ dự án chốt: giữ hành vi của nhánh hiện tại, theo `GoogleAuthService.cs` và `AuthController`):**
  - Liên kết **chủ động** từ trang hồ sơ khi đã đăng nhập; email Google phải trùng email tài khoản. Giữ trạng thái liên kết (tương đương `google/status`, `google/link` hiện tại).
  - Đăng nhập Google **chấp nhận được lời mời đang chờ**: kích hoạt tài khoản và đánh dấu lời mời đã dùng.
  - Giữ giới hạn tên miền email (`AllowedDomains`).
  - **Không** tự liên kết lần đầu theo Gmail/Workspace như SSO. Vì vậy bỏ luồng `google/pending|confirm|resend`.
  - Áp các lớp bảo vệ của SSO lên các hành vi trên: PKCE, state/nonce một lần, kiểm tra chữ ký/iss/aud/exp/`email_verified`, ràng buộc unique issuer + sub, callback chỉ đặt cookie rồi redirect.
- **User nhiều role (quyết định của Claude):** `ICurrentUserService.Role` và role FE dùng để chọn cổng giao diện lấy theo thứ tự cố định **SystemAdmin > TenantAdmin > DepartmentAdmin > Employee**. Hiện tại role bị lấy ngẫu nhiên (`GetRoleAsync` dùng `FirstOrDefaultAsync` không có `ORDER BY`). Các chỗ so sánh `Role` với một giá trị phải có test cho user nhiều role: `AllocateDepartmentStorageQuota`, `QuotaFeatureGate`, `GetUsersWithPagination`, `TransferEmployeeDepartment`, `RetryFolderProvisioning`, bộ lọc tenant trong `AppDbContext`. Quyết định quyền thật vẫn dựa trên tập role đầy đủ trong snapshot Redis, không dựa trên một role đại diện.

## 7. Công việc theo hạng mục

### 7.1 Auth service (port từ SSO)
- Mang sang `src/CloudDms.Auth.{API,Application,Domain,Infrastructure}`, các migration Auth và `tests/AuthService.UnitTests`. Thêm tất cả vào `.sln`.
- Endpoint public: `GET csrf`, `POST login|refresh|logout`, `google/start|callback`, trạng thái và liên kết Google khi đã đăng nhập (mục 6), `invitations/validate|accept`, `health/live|ready`. Không port `google/pending|confirm|resend`.
- Endpoint nội bộ: `internal/identities/provision|reset-password|operations/{id}`, `internal/sessions/*`, `internal/security-recovery/*`.
- **Lời mời:** Auth sở hữu phần đặt mật khẩu, DMS sở hữu hồ sơ. Luồng lời mời hiện có của DMS (`ValidateInvitation`, `AcceptInvitation`) chuyển sang Auth theo đúng ranh giới này. Nội dung email và các trường hồ sơ giữ như DMS hiện tại.

### 7.2 DMS: nhận danh tính từ Kong
- Thay JWT Bearer HS256 bằng `KongTokenAuthenticationHandler` của SSO: chỉ nhận qua mTLS từ Kong, kiểm tra `iss/aud/alg/exp/nbf` và các claim bắt buộc, đọc `sub/sid`, nạp snapshot Redis.
- **Giữ nguyên interface `ICurrentUserService`.** Dữ liệu lấy từ snapshot Redis. Hai điểm cần xử lý so với bản SSO:
  - `Email`: SSO trả `null`, nhánh hiện tại có 1 chỗ dùng. Phải có giá trị đúng, lấy từ snapshot hoặc hồ sơ DMS.
  - `Role`: SSO trả `null` khi user có nhiều role, nhánh hiện tại có 8 chỗ dùng. Phải giữ hành vi hiện tại cho user nhiều role.
- Bỏ khỏi DMS: phát token (`JwtTokenService`), `AuthController`, login/refresh/logout/Google, bảng `RefreshTokens` và các trường credential trong DMS DB (`PasswordHash`, `GoogleSubject`, `GoogleIssuer`, `EmailVerificationTokens` nếu chỉ phục vụ xác thực). Vì khởi tạo database sạch, được phép drop bằng migration ngay trong dự án này.
- **Các handler đụng tới tài khoản** phải gọi API nội bộ của Auth thay vì ghi credential vào DMS: `CreateUser`, `CreateEmployee`, `CreateDepartmentAdmin`, `ResetUserPassword`, `ChangeUserStatus`, `DeleteUser`, `OffboardEmployee`, `OffboardDepartmentAdmin`, `AssignVacantDepartmentLead`. Tạo user theo spec SSO §3: DMS tạo hồ sơ ở trạng thái chưa sẵn sàng, provision sang Auth một cách idempotent, chỉ mở đăng nhập khi đồng bộ xong. Khoá hoặc xoá user: chặn ở Redis trước, sau đó ghi DMS, rồi đồng bộ để Auth thu hồi phiên.

### 7.3 DMS: mọi endpoint kiểm tra quyền qua Redis
- Thay `PermissionPolicyProvider` dựa trên claim bằng `DmsEndpointRequirement` và `AuthorizationBehavior` (`IAuthorizedRequest`) của SSO. **Giữ nguyên tên policy** đang dùng trong `[Authorize(Policy = ...)]` để controller của các nhánh khác vẫn biên dịch được. Bỏ đường tắt "SystemAdmin qua mọi policy".
- **Nền tảng projection Redis lấy từ nhánh hiện tại**, vì nó đã mang nghiệp vụ drive, interim và uỷ quyền: `RedisAccessSnapshotStore`, `AccessPolicyEvaluator`, `FileAclQuery`, `AuthorizationMutationCoordinator`, outbox worker, `SecurityProjectionBootstrapper`. Bổ sung từ SSO những phần liên quan tới Auth: trạng thái phiên do Auth publish, fence/lease khi recovery, `SecurityRebuilder` và các bộ hoà giải recovery.
- Mọi mutation đổi quyền (role, phòng ban, share, lifecycle, uỷ quyền, interim/bàn giao) đi qua protocol chặn scope → outbox → publish → ACK, trả 202 khi còn pending.

### 7.4 Kong
- Cấu hình declarative (`Gateway/kong.yml.template` + `render-config`), pin phiên bản Kong.
- **Route DMS phải mặc định từ chối.** Danh sách tiền tố của SSO (`files|personnel|quota|audit|bin|operations|admin|tenant|User`) không phủ hết route hiện tại: còn `department`, `tenants`, `users`, `notifications`, `folders`, `file-access`, `drive`, cùng các controller dùng `[controller]`. Mọi `/api/*` không phải `/api/auth/*` đều phải bắt JWT. Không được để route nghiệp vụ nào đi qua mà không kiểm tra.
- **Ngoại lệ duy nhất (quyết định của Claude): tải file bằng vé.** `GET /api/files/{id}/download?ticket=` (`FilesController.cs`, `[AllowAnonymous]`) được đi qua Kong bằng một route hẹp, không bắt JWT, để trình duyệt tải trực tiếp file lớn (FE `linkDownloadCore.ts`). Vé là capability, không phải token đăng nhập, và phải:
  - được phát qua `POST /files/{id}/download-link`, endpoint có JWT và kiểm tra quyền qua Redis;
  - dùng một lần, sống tối đa 5 phút, gắn với file, user và `sid`;
  - bị từ chối khi phiên đã thu hồi hoặc quyền đọc file đã mất (kiểm tra lại qua Redis lúc tải);
  - không ghi vào log;
  - route Kong chỉ khớp đúng mẫu đường dẫn này và chỉ cho phương thức `GET`.
- Xoá các header danh tính do client gửi, như SSO. Rate limit `login` và `google/start` theo IP.
- Xoay khoá: claim `auth_key` chọn credential, khoá cũ giữ lại trong thời hạn token cũ.

### 7.5 FE (`Cloud-DMS-FE`)
- **Nhánh nền (chủ dự án chốt):** tạo nhánh FE mới từ `feature/large-file-transfer`, rồi merge `origin/main` của FE vào trước khi sửa phần đăng nhập.
  - `feature/large-file-transfer` chứa trọn `feature/department-admin-handover` và có thêm 16 commit. **Nhánh này chưa được push**, nên phải push để có bản sao lưu trước khi bắt đầu.
  - `origin/main` có 7 commit mà nhánh đó chưa có ("off board tenant admin", sửa quota tenant, merge `thanh_authentication`).
- Port `clients/browser` của SSO: access token chỉ trong RAM, refresh qua cookie, gom refresh giữa các tab bằng Web Locks/BroadcastChannel, không refresh lặp khi gặp 401/503.
- Bỏ mọi `localStorage`/`sessionStorage` chứa token (`AuthContext.tsx`, `axiosClient.ts`). Bỏ việc tự giải mã `departmentId` từ JWT.
- Lấy hồ sơ (role, tenant, phòng ban, quyền hiển thị) qua một endpoint DMS kiểu `/api/me`, vì token không còn chứa các thông tin này.
- Luồng Google: `start` → `callback` (Auth đặt cookie rồi redirect) → FE gọi `refresh`. Bỏ luồng `google/exchange`.
- Gửi CSRF token cho login/refresh/logout. Xử lý 202 pending (`operationId`), 429 (`Retry-After`) và 503.
- Xoá `pm2.json` copy nhầm từ dự án khác (`kyc-client`, IP `139.162.72.164`).

### 7.6 Triển khai
- Compose production gồm Kong, auth, dms, auth-mysql, dms-mysql, security-redis (persistence, `noeviction`), cùng các dịch vụ đang có trong `deploy/compose.local.yml` (clamav, embedding, preview, qdrant, search). FE tĩnh do Kong hoặc một web server đứng sau Kong phục vụ.
- Một tên miền, HTTPS public, chứng chỉ tự gia hạn.
- **Dịch vụ nội bộ** (embedding, preview, qdrant, search, clamav, các MySQL, Redis) không mở cổng ra internet và không có route trên Kong. DMS gọi tới chúng bằng `INTERNAL_SHARED_SECRET`. Ở production, `PREVIEW_SHARED_SECRET` phải **bắt buộc**; hiện `compose.local.yml` cho phép để trống (quyết định của Claude).
- **Test và công cụ đang tự sinh JWT HS256** (ví dụ `tests/CloudDms.SecurityTests/Helpers/TestSessionInjector.cs`) phải chuyển sang đăng nhập thật qua Auth hoặc fixture của SSO.
- Bí mật (khoá RS256, chứng chỉ mTLS/CA, mật khẩu DB, Google client secret, SMTP) cấp qua biến môi trường hoặc Docker secrets. Không commit. Có script sinh khoá và chứng chỉ.
- Backup định kỳ cho cả hai MySQL và Redis, có hướng dẫn khôi phục. Readiness đóng sau khi khôi phục, như spec SSO §10.
- **Tài khoản test SystemAdmin (chủ dự án chốt: database sạch chỉ có tài khoản này):**
  - Tạo bằng một lệnh bootstrap riêng, chạy được ở cả máy dev lẫn server. Có thể dựa trên `FreshDatabaseBootstrapper` trong `tools/CloudDms.Migration` của SSO.
  - Lệnh tạo hồ sơ SystemAdmin ở DMS, provision danh tính sang Auth qua đúng luồng nội bộ (mục 7.2), rồi publish snapshot Redis. Chạy lại nhiều lần vẫn an toàn: tài khoản đã có thì không tạo trùng.
  - Email và mật khẩu lấy từ biến môi trường hoặc secret, không ghi cứng trong code hay migration.
  - Sau bootstrap, đăng nhập được ngay qua Kong → Auth.
  - Migration `20261106175551_SeedLocalSystemAdmin` (chưa track, chỉ có ở máy dev, ghi cứng mã băm mật khẩu vào DMS) **không được commit** và bị bỏ khi khởi tạo lại database.
- **Quy trình xoá dữ liệu cũ ở máy dev:** dump database `CloudDms` hiện tại ra một file để phòng hờ. File này để ngoài repo và không commit (quyết định của Claude). Sau đó drop database và khởi tạo lại DMS DB + Auth DB bằng migration, rồi chạy bootstrap tài khoản test.

### 7.7 Kiểm thử
- Toàn bộ test hiện có phải xanh: `CloudDms.UnitTests`, và `CleanArchCqrs.Tests` (project này **không nằm trong `.sln`**; chạy bằng `dotnet test tests/CleanArchCqrs.Tests`, không dùng `--no-build`).
- Port các bộ test SSO: `AuthService.UnitTests`, integration với Docker MySQL/Redis/Kong, `CloudDms.BrowserTests`, gate `Test-SecurityFlow.ps1`.
- Mỗi lỗ hổng L1–L8 có ít nhất một test chứng minh đã bịt.
- Thực hiện đủ danh mục kiểm chứng của spec SSO §13: token giả/hết hạn/sai thuật toán/sai aud/sai iss, header giả, bypass Kong, khoá mật khẩu đồng thời, replay refresh, nhiều tab, Redis mất hoặc khởi động lại.
- Thêm test cho các quy tắc nghiệp vụ ở mục 6 chạy qua đường Kong → DMS → Redis.

## 8. Chiến lược nhánh và merge (quyết định của Claude)

- Làm toàn bộ trên `anhThanh_testAuth`. Không merge `codex/sso-auth-redis`; chỉ đọc code từ worktree `.worktrees/sso-auth-redis` để port.
- Giữ ổn định API nội bộ mà code nghiệp vụ dùng (`ICurrentUserService`, tên policy, `IFileAccessService`), để nhánh của thành viên khác merge vào `main` ít vỡ.
- Trước khi merge vào `main`: kéo `main` về nhánh này, xử lý conflict tại đây, chạy lại toàn bộ test. Viết một trang hướng dẫn ngắn cho nhóm về những gì đã đổi: không còn claim quyền trong token, endpoint mới cần `IAuthorizedRequest`, cách chạy môi trường dev.

## 9. Các quyết định của Claude

1. Port thay vì merge (mục 1, 8).
2. Nền projection Redis lấy từ nhánh hiện tại, bổ sung phần Auth/recovery từ SSO (7.3).
3. Giữ interface `ICurrentUserService` và tên policy; sửa `Email`/`Role` cho đúng hành vi hiện tại (7.2, 7.3).
4. Kong mặc định từ chối mọi `/api/*` không phải auth (7.4).
5. Drop credential và refresh token khỏi DMS DB bằng migration. Được phép vì chủ dự án chốt khởi tạo database sạch (mục 4, 7.2).
6. Tài khoản test SystemAdmin tạo qua lệnh bootstrap idempotent, credential lấy từ biến môi trường (7.6). Dump database cũ ra file ngoài repo trước khi xoá.
7. Thêm endpoint `/api/me` cho FE (7.5).
8. Giữ tải file bằng vé qua một route Kong hẹp, với các ràng buộc ở 7.4.
9. Role đại diện cho user nhiều role theo thứ tự SystemAdmin > TenantAdmin > DepartmentAdmin > Employee (mục 6).

## 10. Để lại cho người thực hiện

- Thứ tự port và cách chia commit, miễn là mỗi bước build xanh và test xanh.
- Lệnh bootstrap đặt trong `tools/CloudDms.Migration` (bỏ phần import credential) hay trong một project/command khác.
- Kong tự terminate TLS hay đặt một reverse proxy (nginx/Caddy) phía trước; cách cấp chứng chỉ public.
- Script sinh bí mật viết bằng PowerShell, bash hay cả hai, tuỳ hệ điều hành server.
- Cách cập nhật CI: gate bảo mật của SSO cần Docker Linux. CI hiện chạy Ubuntu.
- Chi tiết schema Auth DB, key Redis và thông điệp lỗi, miễn là đúng mục 5.
