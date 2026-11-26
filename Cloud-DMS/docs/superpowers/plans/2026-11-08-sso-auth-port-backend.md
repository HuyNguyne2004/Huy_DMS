# Port xác thực SSO — Plan 1: Backend (Auth service + DMS) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Đưa Auth service của nhánh SSO vào nhánh `feature/sso-auth-port`. DMS nhận danh tính từ JWT đã qua Kong, mọi endpoint kiểm tra phiên và quyền qua Redis, tài khoản/lời mời/Google chuyển sang Auth. Toàn bộ nghiệp vụ hiện tại được giữ nguyên.

**Architecture:** Auth service (4 project) được lấy gần nguyên từ `origin/codex/sso-auth-redis` và đóng vai trò bên ghi phiên vào Redis. Hợp đồng Redis dùng chung (`security:meta` dạng chuỗi JSON, `auth:session:*`, `auth:identity:*`, giao thức recovery có lease của Auth) theo SSO. Phần projection và nghiệp vụ phân quyền của DMS giữ nguyên của nhánh hiện tại (`AuthorizationProjectionBuilder`, `FileAclQuery`, `AccessPolicyEvaluator`). DMS dựng `ClaimsPrincipal` từ snapshot Redis ở mỗi request, nên các attribute `[Authorize(Policy/Roles)]` hiện có vẫn dùng được, nhưng dữ liệu luôn mới.

**Tech Stack:** .NET 8, MediatR 12, EF Core 8 + Pomelo MySQL, StackExchange.Redis 2.8 + Lua, BCrypt.Net-Next 4.2, System.IdentityModel.Tokens.Jwt 8, xUnit, Moq, FluentAssertions, Docker (test tích hợp).

**Spec:** `docs/superpowers/specs/2026-11-08-sso-auth-port-design.md`

**Lộ trình 3 plan:** Plan 1 (file này) gồm backend Auth và DMS, test bằng unit test và integration test (Docker MySQL/Redis, khoá và chứng chỉ test). Plan 2 gồm Kong, mTLS, compose production, khởi tạo database sạch, bootstrap tài khoản test trên stack thật, và chuyển `CloudDms.SecurityTests`. Plan 3 gồm viết lại phần đăng nhập ở FE. Plan 2 và 3 sẽ được viết sau khi Plan 1 xong, dựa trên interface thực tế.

**Nguồn tham chiếu SSO:** worktree `C:\Users\KayT\Documents\Đồ án\Cloud-DMS\.worktrees\sso-auth-redis` (commit `9de10d9`). "Lấy từ SSO" nghĩa là `git checkout origin/codex/sso-auth-redis -- <path>` hoặc đọc file trong worktree đó rồi chỉnh. Không `git merge` nhánh SSO.

## Global Constraints

- Access token: JWT **RS256**, sống **5 phút**, claim `iss, aud, sub, sid, jti, iat, nbf, exp, auth_key`, **không** chứa quyền hay tenant.
- Refresh token: cookie HttpOnly/Secure/SameSite=Lax, có rotation, hết hạn **tuyệt đối 7 ngày** (rotation không kéo dài mốc này). Dùng lại token cũ thì thu hồi cả family. Không trả refresh token trong JSON.
- Khoá mật khẩu: sai **5** lần trong cửa sổ trượt **30 phút** thì khoá **30 phút**. Google vẫn dùng được nếu tài khoản còn hoạt động. Google thất bại không tăng bộ đếm.
- Mã lỗi: 401 (token/phiên không hợp lệ), 403 (snapshot đầy đủ nhưng policy từ chối), 429 (khoá hoặc rate limit, kèm `Retry-After`), 503 (Redis/snapshot/readiness chưa sẵn sàng). Thiếu snapshot thì không đọc DB thay thế.
- Giữ nguyên interface `ICurrentUserService`, các tên policy trong `[Authorize(Policy = ...)]`, và `IFileAccessService`.
- Role đại diện cho user nhiều role theo thứ tự **SystemAdmin > TenantAdmin > DepartmentAdmin > Employee**. Quyết định quyền dựa trên tập role và permission đầy đủ trong snapshot.
- Nghiệp vụ hiện tại thắng: interim TenantAdmin (`ShareGrant.IsInterim`), uỷ quyền, bàn giao, drive, quota `QuotaAllocation` giữ nguyên hành vi.
- Google: liên kết chủ động khi đã đăng nhập (email phải trùng), đăng nhập Google chấp nhận được lời mời, giới hạn `AllowedDomains`. Không tự liên kết. Không port `google/pending|confirm|resend`.
- Vé tải file `GET /api/files/{id}/download?ticket=`: dùng một lần, tối đa 5 phút, gắn với file + user + `sid`, kiểm tra lại phiên và quyền đọc qua Redis lúc tải, không ghi log.
- Bí mật (khoá RS256, chứng chỉ, mật khẩu) không commit và không nằm trong `appsettings*.json`. Test dùng khoá/chứng chỉ sinh tại chỗ.
- `tests/CleanArchCqrs.Tests` luôn chạy **có build** (`dotnet test tests/CleanArchCqrs.Tests`, không `--no-build`).
- Không commit `src/CleanArchCqrs.API/appsettings.json` (đang chứa mật khẩu DB máy dev) và migration `20261106175551_SeedLocalSystemAdmin*`.
- Test tích hợp cần Docker Desktop đang chạy.

## Review Focus

1. User có cả `Employee` và `TenantAdmin` đi vào các chỗ so sánh `Role` một giá trị phải được coi là TenantAdmin ở mọi lần gọi, không đổi giữa các request. Test thuộc Task 6.
2. Redis khởi động lại hoặc `security:meta` chuyển `closed` khi người dùng đang đăng nhập: sau khi recovery xong, phiên đang có vẫn dùng được, và trong lúc recovery chỉ trả 503, không cho qua. Test thuộc Task 5.
3. Admin khoá tài khoản hoặc reset mật khẩu trong lúc user đang mở trang ở tab khác: request kế tiếp của user bị 401 ngay, không đợi token hết hạn. Test thuộc Task 8.
4. Auth không gọi được (sập hoặc timeout) khi đang tạo user: user ở trạng thái chưa sẵn sàng, không đăng nhập được, worker gửi lại, và Auth không tạo trùng danh tính. Test thuộc Task 8.
5. Link lời mời đã dùng, đã hết hạn, hoặc thuộc user đã bị khoá: bị từ chối với thông báo chung, không đặt được mật khẩu. Test thuộc Task 9.

---

### Task 1: Baseline và đưa toàn bộ test vào solution

**Files:**
- Modify: `dotnet-clean-architecture-cqrs-starter.sln`

**Interfaces:**
- Produces: `dotnet build dotnet-clean-architecture-cqrs-starter.sln` build cả `tests/CleanArchCqrs.Tests`.

- [ ] **Step 1: Ghi nhận baseline**

Run: `dotnet test tests/CloudDms.UnitTests` rồi `dotnet test tests/CleanArchCqrs.Tests`
Expected: `Passed: 74` và `Passed: 913`, không có test fail.

- [ ] **Step 2: Thêm project test vào solution**

Run: `dotnet sln dotnet-clean-architecture-cqrs-starter.sln add tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj`

- [ ] **Step 3: Xác nhận build solution có cả project này**

Run: `dotnet build dotnet-clean-architecture-cqrs-starter.sln` rồi `dotnet test tests/CleanArchCqrs.Tests --no-build`
Expected: `Build succeeded`, `Passed: 913`.

- [ ] **Step 4: Commit**

```bash
git add dotnet-clean-architecture-cqrs-starter.sln
git commit -m "chore: dua CleanArchCqrs.Tests vao solution"
```

### Task 2: Nhập Auth service từ nhánh SSO

**Files:**
- Create (lấy từ SSO): `src/CloudDms.Auth.Domain/**`, `src/CloudDms.Auth.Application/**`, `src/CloudDms.Auth.Infrastructure/**` (kèm `Migrations/`), `src/CloudDms.Auth.API/**`, `tests/AuthService.UnitTests/**`
- Modify: `dotnet-clean-architecture-cqrs-starter.sln`
- Delete (chỉ ở máy local, không tracked): thư mục rác `src/AuthService/` (chỉ còn `bin/obj`)

**Interfaces:**
- Produces: các project `CloudDms.Auth.*` build được trong solution. Endpoint public như SSO (`/api/auth/csrf|login|refresh|logout`, `google/start|callback`, `invitations/validate|accept`, `health`) và endpoint nội bộ `internal/identities/provision|reset-password|operations/{id}`, `internal/sessions/*`, `internal/security-recovery/*`. Task 9 và 10 sẽ đổi phần lời mời và Google.

- [ ] **Step 1: Lấy mã nguồn**

Run: `git checkout origin/codex/sso-auth-redis -- src/CloudDms.Auth.Domain src/CloudDms.Auth.Application src/CloudDms.Auth.Infrastructure src/CloudDms.Auth.API tests/AuthService.UnitTests`

- [ ] **Step 2: Thêm 5 project vào solution, xoá thư mục rác `src/AuthService`**

Run: `dotnet sln dotnet-clean-architecture-cqrs-starter.sln add src/CloudDms.Auth.Domain/CloudDms.Auth.Domain.csproj src/CloudDms.Auth.Application/CloudDms.Auth.Application.csproj src/CloudDms.Auth.Infrastructure/CloudDms.Auth.Infrastructure.csproj src/CloudDms.Auth.API/CloudDms.Auth.API.csproj tests/AuthService.UnitTests/AuthService.UnitTests.csproj`

- [ ] **Step 3: Build và chạy test Auth**

Run: `dotnet build dotnet-clean-architecture-cqrs-starter.sln` rồi `dotnet test tests/AuthService.UnitTests --no-build`
Expected: `Build succeeded`, `Passed: 55`.

- [ ] **Step 4: Đối chiếu test với Global Constraints**

Run: `dotnet test tests/AuthService.UnitTests --no-build --list-tests`
Đối chiếu danh sách với các ràng buộc: khoá ở lần sai thứ 5 trong 30 phút, request trong lúc khoá không kéo dài TTL, refresh không kéo dài mốc 7 ngày, dùng lại refresh cũ thu hồi family, thiếu CSRF/Origin thì từ chối login/refresh/logout. Ràng buộc nào chưa có test thì viết test vào `tests/AuthService.UnitTests` theo đúng mẫu fixture hiện có, chạy cho thấy pass trên code SSO, rồi mới đi tiếp.

- [ ] **Step 5: Chạy lại toàn bộ test DMS**

Run: `dotnet test tests/CloudDms.UnitTests --no-build` rồi `dotnet test tests/CleanArchCqrs.Tests --no-build`
Expected: `Passed: 74`, `Passed: 913`.

- [ ] **Step 6: Commit**

```bash
git add src/CloudDms.Auth.* tests/AuthService.UnitTests dotnet-clean-architecture-cqrs-starter.sln
git commit -m "feat(auth): nhap Auth service tu nhanh SSO"
```

### Task 3: Hợp đồng `security:meta` chung (chuỗi JSON theo SSO)

DMS hiện lưu `security:meta` dạng HASH (`HMGET/HSET`), còn Auth đọc bằng `GET` rồi `cjson.decode`. Chạy chung một Redis sẽ báo `WRONGTYPE`. Task này đổi phía DMS sang chuỗi JSON với các trường `generation, state, serverRunId, schemaVersion` (cộng các trường recovery do Task 5 thêm).

**Files:**
- Modify: `src/CleanArchCqrs.Infrastructure/Security/Scripts/begin-change.lua`, `cancel-change.lua`, `evaluate-access.lua`, `publish-change.lua`, `list-scope-projections.lua`, `remove-scope-projection.lua`, `set-scope-projection.lua`, `get-readiness.lua`, `set-readiness.lua` (các script bootstrap sẽ bị Task 5 xoá, không cần sửa)
- Modify: `src/CleanArchCqrs.Infrastructure/Security/RedisReadiness.cs`, `AuthorizationMutationCoordinator.cs`, `RedisAccessSnapshotStore.cs`
- Test: `tests/CloudDms.IntegrationTests/Security/SecurityMetaContractTests.cs` (mới)

**Interfaces:**
- Produces: `security:meta` = chuỗi JSON `{"generation":string,"state":"ready"|"closed"|"rebuilding","serverRunId":string,"schemaVersion":int,...}`. Các script DMS đọc bằng `GET` + `cjson.decode`, coi parse lỗi hoặc thiếu `generation` là `unavailable`.

- [ ] **Step 1: Viết test tích hợp (thất bại)**

Trong `SecurityMetaContractTests` (dùng fixture Redis Docker sẵn có của `CloudDms.IntegrationTests`):
- `DmsReadiness_ReadsMetaWrittenAsJsonString`: `SET security:meta '{"generation":"g1","state":"ready","serverRunId":"<run_id hiện tại>","schemaVersion":1}'`, rồi `RedisReadiness` của DMS báo sẵn sàng với generation `"g1"`.
- `AuthReadiness_AcceptsMetaWrittenByDms`: sau khi DMS đặt trạng thái sẵn sàng qua `set-readiness`, `RedisSecurityClient.AssertReadyAsync` của Auth trả `"g1"` và không ném `WRONGTYPE`.
- `DmsScripts_TreatHashMetaAsUnavailable`: `HSET security:meta state ready` thì `evaluate-access` trả kết quả Unavailable, không ném exception.

- [ ] **Step 2: Chạy test và xác nhận fail**

Run: `dotnet test tests/CloudDms.IntegrationTests --filter FullyQualifiedName~SecurityMetaContractTests`
Expected: FAIL (`WRONGTYPE` hoặc readiness sai).

- [ ] **Step 3: Đổi các script và 3 file C# đã liệt kê sang đọc/ghi chuỗi JSON**

Ghi bằng `SET security:meta cjson.encode(meta)`. Khi đọc, giữ nguyên ngữ nghĩa so khớp `generation`, `state`, `serverRunId`, `schemaVersion` như phiên bản HASH hiện tại.

- [ ] **Step 4: Chạy lại test**

Run: `dotnet test tests/CloudDms.IntegrationTests --filter "FullyQualifiedName~SecurityMetaContractTests|FullyQualifiedName~RedisAuthorizationTests|FullyQualifiedName~RedisAvailabilityTests"` rồi `dotnet test tests/CleanArchCqrs.Tests`
Expected: tất cả PASS.

- [ ] **Step 5: Commit**

```bash
git add src/CleanArchCqrs.Infrastructure/Security tests/CloudDms.IntegrationTests/Security/SecurityMetaContractTests.cs
git commit -m "refactor(security): security:meta dang chuoi JSON dung chung voi Auth"
```

### Task 4: DMS đọc phiên và danh tính do Auth ghi

Auth ghi `auth:session:{sid:N}` và `auth:identity:{userId:N}` theo định dạng SSO. DMS phải ngừng tự ghi phiên từ bảng `RefreshTokens`.

**Files:**
- Modify: `src/CleanArchCqrs.Application/Common/Authorization/AuthorizationModels.cs` (thêm record, thêm property)
- Modify: `src/CleanArchCqrs.Infrastructure/Security/RedisAccessSnapshotStore.cs` (đọc session/identity theo wire SSO)
- Modify: `src/CleanArchCqrs.Infrastructure/Security/AuthorizationProjectionBuilder.cs` (bỏ phần ghi `auth:session`)
- Delete: `src/CleanArchCqrs.Infrastructure/Security/AuthSessionService.cs`, `Scripts/block-session.lua` (kèm đăng ký DI và chỗ gọi; việc chặn phiên do Auth đảm nhiệm)
- Test: `tests/CloudDms.IntegrationTests/Security/AuthSessionSnapshotTests.cs` (mới)

**Interfaces:**
- Produces, trong `AuthorizationModels.cs`:
  - `public sealed record IdentityAccessSnapshot(bool Active, bool Ready, long Version);`
  - Thêm vào `AccessEvaluationInput` property init `public IdentityAccessSnapshot? Identity { get; init; }`. Không đổi constructor positional.
- Wire đọc (theo `RedisAccessSnapshotStore.cs` của SSO):
  - `auth:session:*` = `{schemaVersion, complete, userId, active, blocked, absoluteExpiresAt, version, sessionGeneration}`
  - `auth:identity:*` = `{schemaVersion, active, ready, identityVersion, sessionGeneration}`
- Ánh xạ vào `SessionAccessSnapshot(SessionId, UserId, IsActive, ExpiresAt, Version, Complete)` hiện có:
  - `IsActive = active && !blocked && session.sessionGeneration == identity.sessionGeneration`
  - `ExpiresAt = absoluteExpiresAt`

- [ ] **Step 1: Viết test tích hợp (thất bại)**

Trong `AuthSessionSnapshotTests`, seed `security:meta` sẵn sàng, `dms:user:*` hợp lệ, cùng các key session và identity theo wire SSO, rồi gọi `IAccessSnapshotStore.ReadAsync` và đưa kết quả qua `AccessPolicyEvaluator.Evaluate(input, "context.validate")`:
- `ActiveSession_IsAuthenticated`: kết quả không phải `Unauthenticated` hay `Unavailable`.
- `BlockedSession_IsUnauthenticated`: `blocked=true` thì `Unauthenticated`.
- `SessionGenerationBehindIdentity_IsUnauthenticated`: identity có `sessionGeneration=2`, session có `1`, thì `Unauthenticated`.
- `AbsoluteExpiryPassed_IsUnauthenticated`: `absoluteExpiresAt` ở quá khứ thì `Unauthenticated`.
- `IdentityNotReady_IsUnavailable`: `ready=false` thì `Unavailable`.
- `MissingSessionKey_IsUnavailable`: không có key session thì `Unavailable`.

- [ ] **Step 2: Chạy test và xác nhận fail**

Run: `dotnet test tests/CloudDms.IntegrationTests --filter FullyQualifiedName~AuthSessionSnapshotTests`
Expected: FAIL (wire cũ không đọc được `active`/`absoluteExpiresAt`).

- [ ] **Step 3: Cài đặt theo Interfaces, xoá `AuthSessionService` và `block-session.lua`, bỏ phần ghi phiên trong `AuthorizationProjectionBuilder`**

`AccessPolicyEvaluator` trả `Unavailable` khi `Identity` null hoặc `!Identity.Ready`, và `Unauthenticated` khi `!Identity.Active`. Test hiện có không đặt `Identity` thì cần một giá trị mặc định hợp lệ trong helper test (`CreateInput`, các fixture `FileReadFixture`/`FileMutationFixture` và test interim của Task trước). Chỉ sửa helper, không sửa assertion.

- [ ] **Step 4: Chạy lại test**

Run: `dotnet test tests/CloudDms.IntegrationTests --filter FullyQualifiedName~AuthSessionSnapshotTests`, rồi `dotnet test tests/CloudDms.UnitTests`, rồi `dotnet test tests/CleanArchCqrs.Tests`
Expected: tất cả PASS (74 + 913 cộng các test mới).

- [ ] **Step 5: Commit**

```bash
git add -A src/CleanArchCqrs.Application src/CleanArchCqrs.Infrastructure tests
git commit -m "feat(security): DMS doc phien va danh tinh do Auth ghi tren Redis"
```

### Task 5: Giao thức recovery của SSO thay cho bootstrap lúc khởi động

Hiện DMS rebuild Redis và đổi `generation` mỗi lần khởi động (`Program.cs`, `SecurityProjectionBootstrapper`), làm mọi phiên của Auth mất hiệu lực. Task này thay bằng giao thức của SSO: chỉ rebuild khi `security:meta` không `ready`, do worker chạy, có lease phối hợp với Auth. Nội dung projection vẫn lấy từ `AuthorizationProjectionBuilder` của nhánh hiện tại.

**Files:**
- Create (lấy từ SSO, chỉnh namespace/DI): `src/CleanArchCqrs.Application/Common/Interfaces/ISecurityRebuilder.cs`, `ISecurityRedisMaintenance.cs`; `src/CleanArchCqrs.Infrastructure/Security/SecurityRebuilder.cs`, `SecurityRecoveryBatchLimiter.cs`, `SecurityRecoveryJoinVerifier.cs`, `SecurityRecoveryKeyReconciler.cs`, `SecurityRecoveryProjectionBuilder.cs`, `ProjectionManifest.cs`, `HttpAuthSecurityRecoveryParticipant.cs`; `Scripts/recover-security.lua`, `verify-recovery.lua`, `read-recovery-meta.lua`, `read-recovery-markers.lua`, `read-projection-manifest.lua`, `stage-manifest.lua`; `src/CleanArchCqrs.Infrastructure/Workers/SecurityRecoveryWorker.cs`
- Modify: `SecurityRecoveryProjectionBuilder.cs` (lấy projection từ `AuthorizationProjectionBuilder` của nhánh hiện tại, không lấy từ builder của SSO), `RedisSecurityClient.cs` (thêm `ExecuteRecoveryAsync` như SSO), `src/CleanArchCqrs.Infrastructure/DependencyInjection/DependencyInjection.cs`, `src/CleanArchCqrs.API/Program.cs` (xoá vòng lặp `SecurityProjectionBootstrapper.RebuildAsync` lúc khởi động)
- Delete: `SecurityProjectionBootstrapper.cs`, `Scripts/begin-bootstrap.lua`, `finish-bootstrap.lua`, `abort-bootstrap.lua`
- Test: `tests/CloudDms.IntegrationTests/Security/SecurityRecoveryTests.cs` (mới; có thể dựa trên test recovery của SSO trong `tests/CloudDms.IntegrationTests` ở worktree SSO)

**Interfaces:**
- Consumes: `AuthorizationProjectionBuilder` (nhánh hiện tại), `meta` JSON (Task 3), wire session/identity (Task 4).
- Produces:
  - `ISecurityRebuilder.RebuildAsync(CancellationToken) -> Task<string>` trả generation mới.
  - `IAuthSecurityRecoveryParticipant` (HTTP mTLS tới `internal/security-recovery/*` của Auth) với `PrepareAsync`/`VerifyExistingAsync`, đúng như SSO.
  - Cấu hình `AuthService:BaseUrl` và chứng chỉ client nội bộ (`AuthService:ClientCertificatePath`, `AuthService:ClientCertificatePassword`, `AuthService:TrustedRootPaths`).

- [ ] **Step 1: Viết test tích hợp (thất bại)**

Trong `SecurityRecoveryTests`, dùng Redis + MySQL Docker và một `IAuthSecurityRecoveryParticipant` giả ghi nhận lời gọi:
- `Startup_WithReadyMeta_DoesNotChangeGeneration`: meta `ready` với `g1`, khởi động host DMS (hoặc chạy hosted service), meta vẫn là `g1`.
- `ClosedMeta_WorkerRebuildsWithAuthLease`: meta `closed`, worker chạy một vòng: participant nhận `PrepareAsync` đúng một lần, meta chuyển `ready` với generation mới, các key `dms:user:*` của user trong DB tồn tại.
- `DuringRecovery_RequestsAreUnavailable`: trong lúc meta `rebuilding`, `ReadAsync` + `Evaluate` trả `Unavailable`.
- `SessionSurvivesRecovery` (Review Focus 2): sau `ClosedMeta_WorkerRebuildsWithAuthLease`, khi participant giả đã ghi lại phiên với generation mới (mô phỏng Auth `AuthSecurityRecoveryService`), phiên đó được `Evaluate` cho qua.

- [ ] **Step 2: Chạy test và xác nhận fail**

Run: `dotnet test tests/CloudDms.IntegrationTests --filter FullyQualifiedName~SecurityRecoveryTests`
Expected: FAIL (chưa có `SecurityRebuilder`/worker).

- [ ] **Step 3: Port các file SSO đã liệt kê, nối với `AuthorizationProjectionBuilder`, xoá bootstrap cũ và vòng lặp khởi động trong `Program.cs`**

- [ ] **Step 4: Chạy lại test**

Run: `dotnet test tests/CloudDms.IntegrationTests --filter "FullyQualifiedName~Security"`, rồi `dotnet test tests/AuthService.UnitTests`, rồi `dotnet test tests/CleanArchCqrs.Tests`
Expected: tất cả PASS.

- [ ] **Step 5: Commit**

```bash
git add -A src/CleanArchCqrs.Application src/CleanArchCqrs.Infrastructure src/CleanArchCqrs.API/Program.cs tests/CloudDms.IntegrationTests
git commit -m "feat(security): giao thuc recovery co lease voi Auth thay cho bootstrap luc khoi dong"
```

### Task 6: DMS nhận danh tính từ Kong, `ICurrentUserService` lấy từ snapshot

**Files:**
- Create (lấy từ SSO): `src/CleanArchCqrs.API/Authentication/GatewayIdentityOptions.cs`, `GatewayCertificateValidator.cs`, `KongTokenAuthenticationHandler.cs`; `src/CleanArchCqrs.Application/Common/Authorization/CurrentSecuritySnapshot.cs`
- Modify: `src/CleanArchCqrs.API/Program.cs` (Kestrel bắt chứng chỉ client như SSO `Program.cs` dòng 20–40; scheme mặc định = `KongTokenAuthenticationHandler.SchemeName`; bỏ `AddJwtBearer` HS256), `src/CleanArchCqrs.API/Services/CurrentUserService.cs`
- Modify: `src/CleanArchCqrs.Application/Common/Authorization/AuthorizationModels.cs` (thêm `string? Email = null` làm tham số cuối của `UserAccessSnapshot`), `AuthorizationProjectionBuilder.cs` + reader `dms:user:*` (thêm `email`)
- Create: `src/CleanArchCqrs.Application/Common/Authorization/RolePrecedence.cs`
- Test: `tests/CloudDms.UnitTests/Authentication/KongTokenAuthenticationHandlerTests.cs`, `tests/CloudDms.UnitTests/Authorization/RolePrecedenceTests.cs`, `tests/CleanArchCqrs.Tests/Security/MultiRoleCallSiteTests.cs` (mới)

**Interfaces:**
- Consumes: `IAccessSnapshotStore.ReadAsync(ActorIdentity, AuthorizationTarget, CancellationToken)`, `AccessEvaluationInput.Identity` (Task 4).
- Produces:
  - `KongTokenAuthenticationHandler.SchemeName`, `KongTokenAuthenticationHandler.SnapshotItem` (key trong `HttpContext.Items` chứa `AccessEvaluationInput`).
  - `ClaimsPrincipal` dựng từ snapshot ở mỗi request: `NameIdentifier`/`sub`, `sid`, `tenantId`, `departmentId`, `email`, một claim `ClaimTypes.Role` cho **mỗi** role, một claim `permission` cho mỗi permission.
  - `public static class RolePrecedence { public static string? Primary(IReadOnlySet<string> roles); }` theo thứ tự SystemAdmin > TenantAdmin > DepartmentAdmin > Employee, role lạ đứng sau cùng theo thứ tự chữ cái.
  - `CurrentUserService`: `UserId`, `SessionId`, `TenantId`, `DepartmentId`, `Email` lấy từ snapshot; `Role = RolePrecedence.Primary(snapshot.User.Roles)`; `IsAuthenticated` chỉ đúng khi scheme là Kong và snapshot hoàn chỉnh.
  - Cấu hình `GatewayIdentity:{Issuer,Audience,Algorithm="RS256",TrustedRootPaths,KongCertificateFingerprints,CheckRevocation}`.

- [ ] **Step 1: Viết test (thất bại)**

`KongTokenAuthenticationHandlerTests` (dùng khoá RSA và chứng chỉ tự sinh trong test, snapshot store giả):
- `NoClientCertificate_Fails`
- `UntrustedClientCertificate_Fails`
- `WrongAlgorithm_Fails`: token HS256 bị từ chối.
- `WrongIssuer_Fails`, `WrongAudience_Fails`, `MissingSid_Fails`, `Expired_Fails`
- `ValidToken_SetsSnapshotAndRoleClaimsFromRedis`: snapshot có roles `{Employee, TenantAdmin}` và permission `quota.allocate` thì principal có cả hai `ClaimTypes.Role` và `permission=quota.allocate`, dù token không chứa những thông tin này.
- `BlockedSession_FailsWith401`

`RolePrecedenceTests`: `{Employee, TenantAdmin}` thì `TenantAdmin`; `{DepartmentAdmin, SystemAdmin}` thì `SystemAdmin`; `{}` thì `null`.

`MultiRoleCallSiteTests` (Review Focus 1): user `{Employee, TenantAdmin}` gọi `AllocateDepartmentStorageQuota`, `QuotaFeatureGate`, `GetUsersWithPagination`, `TransferEmployeeDepartment`, `RetryFolderProvisioning`, và bộ lọc tenant trong `AppDbContext`. Mỗi chỗ cho kết quả giống hệt user chỉ có `TenantAdmin`.

- [ ] **Step 2: Chạy test và xác nhận fail**

Run: `dotnet test tests/CloudDms.UnitTests --filter "FullyQualifiedName~KongTokenAuthenticationHandlerTests|FullyQualifiedName~RolePrecedenceTests"` rồi `dotnet test tests/CleanArchCqrs.Tests --filter FullyQualifiedName~MultiRoleCallSiteTests`
Expected: FAIL (chưa có type).

- [ ] **Step 3: Cài đặt theo Interfaces, đổi `Program.cs` và `CurrentUserService.cs`**

- [ ] **Step 4: Chạy lại test**

Run: `dotnet test tests/CloudDms.UnitTests`, rồi `dotnet test tests/CleanArchCqrs.Tests`
Expected: tất cả PASS.

- [ ] **Step 5: Commit**

```bash
git add -A src/CleanArchCqrs.API src/CleanArchCqrs.Application src/CleanArchCqrs.Infrastructure tests
git commit -m "feat(api): DMS nhan danh tinh tu Kong, ICurrentUserService lay tu snapshot Redis"
```

### Task 7: Mọi endpoint kiểm tra quyền qua Redis

Vì principal được dựng lại từ Redis ở mỗi request (Task 6), `PermissionPolicyProvider` và `[Authorize(Roles=...)]` hiện có tự nhiên đọc dữ liệu mới. Task này bỏ đường tắt SystemAdmin, khoá chặt danh sách endpoint ẩn danh, và chứng minh lỗ hổng L1 đã được bịt.

**Files:**
- Modify: `src/CleanArchCqrs.API/Authorization/PermissionPolicyProvider.cs` (bỏ `HasClaim(Role, "SystemAdmin")` và `HasClaim("role","SystemAdmin")`, chỉ kiểm tra `permission`)
- Modify: `src/CleanArchCqrs.Infrastructure/Persistence/DbInitializer.cs` (role `SystemAdmin` được seed **mọi** hằng trong `PermissionNames` cùng mọi tên policy đang dùng trong controller)
- Modify: `src/CleanArchCqrs.API/Controllers/FilesController.cs` (ticket download: kiểm tra lại phiên và quyền đọc qua Redis, gắn `sid`)
- Modify: lớp lưu vé tải file hiện tại (`DownloadTicketStore`): vé gắn với `sid`
- Test: `tests/CloudDms.UnitTests/Architecture/EndpointAuthorizationCoverageTests.cs`, `tests/CleanArchCqrs.Tests/Security/DownloadTicketTests.cs`, `tests/CloudDms.IntegrationTests/Security/RevocationTakesEffectTests.cs` (mới)

**Interfaces:**
- Consumes: principal và snapshot từ Task 6.
- Produces: `EndpointAuthorizationCoverageTests.AnonymousAllowlist` = đúng 3 mục: `FilesController` action tải bằng vé, health live/ready, và `GET /api/me` (**không** ẩn danh; Task 11 thêm, chỉ liệt kê để test biết nó dùng fallback policy).

- [ ] **Step 1: Viết test (thất bại)**

- `EndpointAuthorizationCoverageTests.EveryActionIsProtectedOrAllowlisted`: duyệt bằng reflection mọi action của mọi controller trong assembly API. Mỗi action phải có `[Authorize(Policy|Roles)]` (ở action hoặc controller) hoặc dựa vào fallback policy (yêu cầu đăng nhập). `[AllowAnonymous]` chỉ được xuất hiện ở các mục trong allowlist.
- `EndpointAuthorizationCoverageTests.SystemAdminSeedCoversEveryPolicy`: tập tên policy dùng trong mọi `[Authorize(Policy=...)]` là tập con của permission seed cho `SystemAdmin`.
- `PolicyProvider_DoesNotBypassForSystemAdminRole`: principal có role `SystemAdmin` nhưng không có claim `permission=X` thì policy `X` thất bại.
- `DownloadTicketTests`: `Ticket_ReusedTwice_SecondRejected`; `Ticket_After5Minutes_Rejected`; `Ticket_AfterSessionBlocked_Rejected`; `Ticket_AfterReadAccessRevoked_Rejected`; `Ticket_ForOtherFile_Rejected`.
- `RevocationTakesEffectTests` (L1): user gọi được một endpoint admin; đổi `dms:user:*` trên Redis (bỏ permission) hoặc chặn phiên; request kế tiếp cùng token bị 403 hoặc 401.

- [ ] **Step 2: Chạy test và xác nhận fail**

Run: `dotnet test tests/CloudDms.UnitTests --filter FullyQualifiedName~EndpointAuthorizationCoverageTests`, `dotnet test tests/CleanArchCqrs.Tests --filter FullyQualifiedName~DownloadTicketTests`, `dotnet test tests/CloudDms.IntegrationTests --filter FullyQualifiedName~RevocationTakesEffectTests`
Expected: FAIL.

- [ ] **Step 3: Sửa `PermissionPolicyProvider`, seed `SystemAdmin`, ràng buộc vé tải file theo Global Constraints**

- [ ] **Step 4: Chạy lại test**

Run: cả 3 lệnh ở Step 2, rồi `dotnet test tests/CloudDms.UnitTests` và `dotnet test tests/CleanArchCqrs.Tests`
Expected: tất cả PASS.

- [ ] **Step 5: Commit**

```bash
git add -A src/CleanArchCqrs.API src/CleanArchCqrs.Infrastructure tests
git commit -m "feat(authz): moi endpoint kiem tra quyen qua Redis, bo duong tat SystemAdmin, rang buoc ve tai file"
```

### Task 8: DMS đồng bộ tài khoản sang Auth (tạo, khoá, reset mật khẩu)

**Files:**
- Create (lấy từ SSO): `src/CleanArchCqrs.Application/Common/Interfaces/IAuthIdentityClient.cs`, `src/CleanArchCqrs.Infrastructure/Workers/IdentityProvisioningWorker.cs`, cùng HTTP client mTLS cài đặt `IAuthIdentityClient` (lấy theo SSO `InfrastructureServiceExtensions.cs`)
- Create: `src/CleanArchCqrs.Application/Common/Services/IdentitySync.cs`
- Modify: `CreateUserCommandHandler.cs`, `CreateEmployeeCommandHandler.cs`, `CreateDepartmentAdminCommandHandler.cs`, `ResetUserPasswordCommandHandler.cs`, `ChangeUserStatusCommandHandler.cs`, `DeleteUserCommandHandler.cs`, `OffboardEmployeeCommandHandler.cs`, `OffboardDepartmentAdminCommandHandler.cs`, `AssignVacantDepartmentLeadCommandHandler.cs` (tất cả dưới `src/CleanArchCqrs.Application/Features/**`)
- Test: `tests/CleanArchCqrs.Tests/Identity/IdentitySyncTests.cs`, `tests/CloudDms.IntegrationTests/Auth/ProvisioningEndToEndTests.cs` (mới)

**Interfaces:**
- Consumes: Auth `POST internal/identities/provision` với `ProvisionIdentityCommand(OperationId, UserId, NormalizedEmail, IsActive, Version)`, `POST internal/identities/reset-password`, `GET internal/identities/operations/{id}`.
- Produces:
  - `IAuthIdentityClient.ProvisionAsync(Guid operationId, Guid userId, string email, bool active, long version, CancellationToken)`, `ResetPasswordAsync(Guid operationId, Guid userId, string newPassword, CancellationToken)`, `IsAppliedAsync(Guid operationId, Guid userId, CancellationToken) -> Task<bool>` (như SSO).
  - `IAuthIdentityClient.ProvisionAsync` thêm tham số cuối `PendingInvitation? invitation = null`. Task 8 luôn truyền `null`; Task 9 truyền lời mời và HTTP client ánh xạ nó sang `InvitationGrant` của Auth.
  - `IIdentitySync` trong `IdentitySync.cs`:
    - `public sealed record PendingInvitation(Guid Id, string TokenHash, string Type, DateTimeOffset ExpiresAt);` (type phía DMS, không tham chiếu project Auth; Task 9 dùng).
    - `Task EnqueueProvisionAsync(User user, CancellationToken ct, PendingInvitation? invitation = null)`: ghi outbox trong cùng transaction với thay đổi DMS, đặt `User.ProvisioningState = UserProvisioningState.Pending` (enum hiện có: `Ready, Pending, Failed`).
    - `Task ResetPasswordAsync(Guid userId, string newPassword, CancellationToken ct)`: gọi trực tiếp Auth; lỗi thì ném `SecurityUnavailableException`.
  - `IdentityProvisioningWorker` gửi outbox, đặt `ProvisioningState = Ready` khi `IsAppliedAsync` trả true, có backoff khi lỗi.
  - Khoá hoặc xoá user: chặn ở Redis trước (đường `AuthorizationMutationCoordinator` hiện có), ghi DMS, rồi gửi `active=false` để Auth thu hồi phiên.
  - Handler không còn ghi `PasswordHash`.

- [ ] **Step 1: Viết test (thất bại)**

`IdentitySyncTests` (EF in-memory, `IAuthIdentityClient` giả):
- `CreateEmployee_EnqueuesProvision_AndUserNotReady`
- `ChangeUserStatus_Disable_SendsActiveFalse`
- `ResetUserPassword_CallsAuth_AndDoesNotWritePasswordHash`
- `AuthDown_UserStaysPending_WorkerRetries_NoDuplicate` (Review Focus 4): client giả ném lỗi 2 lần rồi thành công; worker chạy 3 vòng thì `ProvisionAsync` được gọi với **cùng** `operationId`, và `ProvisioningState` cuối cùng là `Ready`.
- Mỗi handler trong danh sách Files có ít nhất một test xác nhận nó gọi `IIdentitySync` và không chạm `PasswordHash`.

`ProvisioningEndToEndTests` (Docker MySQL x2 + Redis, Auth và DMS host trong test):
- `CreatedUser_CanLogInThroughAuth`
- `DisableUser_ExistingSessionRejectedOnNextRequest` (Review Focus 3, L1)
- `ResetPassword_OldSessionsRevoked_NewPasswordWorks`

- [ ] **Step 2: Chạy test và xác nhận fail**

Run: `dotnet test tests/CleanArchCqrs.Tests --filter FullyQualifiedName~IdentitySyncTests` rồi `dotnet test tests/CloudDms.IntegrationTests --filter FullyQualifiedName~ProvisioningEndToEndTests`
Expected: FAIL.

- [ ] **Step 3: Cài đặt theo Interfaces, sửa 9 handler**

- [ ] **Step 4: Chạy lại test**

Run: hai lệnh ở Step 2, rồi `dotnet test tests/CleanArchCqrs.Tests` và `dotnet test tests/AuthService.UnitTests`
Expected: tất cả PASS.

- [ ] **Step 5: Commit**

```bash
git add -A src tests
git commit -m "feat(identity): DMS dong bo tai khoan sang Auth qua outbox va API noi bo"
```

### Task 9: Lời mời chuyển sang Auth (3 loại)

Nhánh SSO không có đường tạo lời mời trong Auth. Nhánh hiện tại có 6 handler tạo lời mời bằng `new EmailVerificationToken(...)`.

**Files:**
- Modify (Auth): `src/CloudDms.Auth.Domain/Entities/Invitation.cs` (thêm `string Type`), `src/CloudDms.Auth.Application/Features/Identities/ProvisionIdentityCommand.cs` + handler (nhận lời mời kèm theo), `Features/Invitations/ValidateInvitationQuery*.cs`, `AcceptInvitationCommand*.cs`, migration Auth mới `AddInvitationType`
- Create (DMS): `src/CleanArchCqrs.Application/Common/Services/InvitationIssuer.cs`
- Modify (DMS): 6 handler có `new EmailVerificationToken(` là `CreateEmployeeCommandHandler`, `CreateUserCommandHandler`, `AssignVacantDepartmentLeadCommandHandler`, `CreateDepartmentAdminCommandHandler`, `OffboardDepartmentAdminCommandHandler`, `OffboardEmployeeCommandHandler`
- Test: `tests/AuthService.UnitTests/Invitations/InvitationTypeTests.cs`, `tests/CleanArchCqrs.Tests/Identity/InvitationIssuerTests.cs`

**Interfaces:**
- Produces:
  - Auth: `ProvisionIdentityCommand` thêm tham số cuối `InvitationGrant? Invitation = null` với `public sealed record InvitationGrant(Guid Id, string TokenHash, string Type, DateTimeOffset ExpiresAt);`. `Type` ∈ {`TenantAdminInvitation`, `DepartmentAdminInvitation`, `EmployeeInvitation`}. Hash = SHA-256 hex của token thô, giống cách băm token lời mời của SSO.
  - Auth `invitations/validate` trả `{ email, type, expiresAt }`. `invitations/accept(token, newPassword)` đặt mật khẩu, kích hoạt danh tính, đánh dấu `AcceptedAt`, trả `SessionTokens` (đăng nhập luôn).
  - DMS: `IInvitationIssuer.IssueAsync(User user, string type, TimeSpan lifetime, CancellationToken ct) -> Task<string>` trả token thô để đưa vào email. Nó sinh token ngẫu nhiên 32 byte và gọi `IIdentitySync.EnqueueProvisionAsync(user, ct, new PendingInvitation(...))` (Task 8). DMS không lưu token.
  - Nội dung email và thời hạn lời mời giữ như các handler hiện tại.
  - Sau task này, nếu `EmailVerificationToken` không còn chỗ dùng nào khác ngoài lời mời thì Task 11 drop bảng.

- [ ] **Step 1: Viết test (thất bại)**

`InvitationTypeTests`: `Accept_EachOfThreeTypes_SetsPasswordAndActivates`; `Accept_UsedInvitation_Rejected`; `Accept_ExpiredInvitation_Rejected`; `Accept_InvitationOfDeactivatedIdentity_Rejected` (Review Focus 5); `Validate_UnknownToken_ReturnsGenericError` (không lộ email có tồn tại hay không).

`InvitationIssuerTests`: `Issue_SendsHashNotRawToken`; mỗi handler trong 6 handler gọi `IInvitationIssuer` với đúng `type` mà nó đang dùng và không còn tạo `EmailVerificationToken`.

- [ ] **Step 2: Chạy test và xác nhận fail**

Run: `dotnet test tests/AuthService.UnitTests --filter FullyQualifiedName~InvitationTypeTests` rồi `dotnet test tests/CleanArchCqrs.Tests --filter FullyQualifiedName~InvitationIssuerTests`
Expected: FAIL.

- [ ] **Step 3: Cài đặt theo Interfaces, thêm migration Auth**

Run: `dotnet ef migrations add AddInvitationType --project src/CloudDms.Auth.Infrastructure --startup-project src/CloudDms.Auth.Infrastructure` (design-time factory của Auth đọc connection string từ biến môi trường như SSO).

- [ ] **Step 4: Chạy lại test**

Run: hai lệnh ở Step 2, rồi `dotnet test tests/AuthService.UnitTests` và `dotnet test tests/CleanArchCqrs.Tests`
Expected: tất cả PASS.

- [ ] **Step 5: Commit**

```bash
git add -A src tests
git commit -m "feat(auth): loi moi 3 loai do Auth so huu, DMS phat qua InvitationIssuer"
```

### Task 10: Đăng nhập Google theo quy tắc của nhánh hiện tại

**Files:**
- Delete (Auth): `Features/Google/ConfirmGoogleLinkCommand*.cs`, `ResendGoogleLinkCommand*.cs`, `GoogleProof.cs`, `Common/Interfaces/IEmailProofSender.cs`, `Infrastructure/Services/SmtpEmailProofSender.cs`, cùng các action `pending|confirm|resend` trong `GoogleAuthController.cs`
- Modify (Auth): `CompleteGoogleLoginCommandHandler.cs`, `StartGoogleLoginQuery*.cs`, `GoogleAuthController.cs`, `GoogleOidcClient.cs`
- Create (Auth): `Features/Google/StartGoogleLinkCommand.cs` (+ handler), `Features/Google/GetGoogleLinkStatusQuery.cs` (+ handler)
- Test: `tests/AuthService.UnitTests/Google/GoogleBusinessRulesTests.cs`

**Interfaces:**
- Tham chiếu hành vi hiện tại: `src/CleanArchCqrs.Infrastructure/Services/Auth/GoogleAuthService.cs` và các action `google/*` trong `src/CleanArchCqrs.API/Controllers/AuthController.cs` của nhánh này.
- Produces:
  - `GET /api/auth/google/start?mode=login|link|invitation&invitation=<token>`
  - `GET /api/auth/google/callback`: chỉ đặt cookie refresh rồi redirect về FE.
  - `GET /api/auth/google/status` (cần access token): trả `{ linked: bool, email?: string }`.
  - Access token do Auth tự xác thực bằng public key của mình (cùng `iss/aud` như DMS), vì route `/api/auth/*` trên Kong không bật JWT plugin.
  - Cấu hình `Google:AllowedDomains` (string[]); mảng rỗng nghĩa là không giới hạn, giống nhánh hiện tại.

- [ ] **Step 1: Viết test (thất bại)**

`GoogleBusinessRulesTests` (OIDC client giả trả ID token đã kiểm tra):
- `Login_UnlinkedAccount_IsRejected_NoAutoLink`: Gmail đã xác minh, trùng email một tài khoản nhưng chưa liên kết, thì bị từ chối.
- `Login_LinkedIssuerSub_Succeeds`
- `Link_WhileLoggedIn_EmailMustMatch`: khác email thì từ chối, trùng email thì lưu issuer + sub.
- `Link_SubAlreadyLinkedToOtherUser_Rejected`
- `Invitation_ViaGoogle_ActivatesAndMarksUsed`
- `DomainNotAllowed_Rejected`
- `GoogleFailure_DoesNotIncrementPasswordLockCounter`
- `Callback_DoesNotPutTokenInRedirectUrl`
- `LockedPassword_GoogleStillWorks`

- [ ] **Step 2: Chạy test và xác nhận fail**

Run: `dotnet test tests/AuthService.UnitTests --filter FullyQualifiedName~GoogleBusinessRulesTests`
Expected: FAIL.

- [ ] **Step 3: Cài đặt theo Interfaces, xoá luồng pending/confirm/resend**

- [ ] **Step 4: Chạy lại test**

Run: `dotnet test tests/AuthService.UnitTests`
Expected: tất cả PASS (các test SSO cũ về pending/confirm/resend bị xoá cùng tính năng).

- [ ] **Step 5: Commit**

```bash
git add -A src/CloudDms.Auth.* tests/AuthService.UnitTests
git commit -m "feat(auth): Google lien ket chu dong, chap nhan loi moi, gioi han ten mien"
```

### Task 11: Gỡ phần xác thực cũ khỏi DMS, drop cột credential, thêm `/api/me`

**Files:**
- Delete (DMS): `src/CleanArchCqrs.API/Controllers/AuthController.cs`; `src/CleanArchCqrs.Application/Users/Commands/Login/**`, `Logout/**`, `RefreshToken/**`, `AcceptInvitation/**`; `Users/Queries/ValidateInvitation/**`; `src/CleanArchCqrs.Infrastructure/Services/JwtTokenService.cs`, `Services/Auth/GoogleAuthService.cs` (kèm interface và DI); entity/configuration `RefreshToken`; `EmailVerificationToken` nếu Task 9 đã gỡ hết chỗ dùng
- Modify: `src/CleanArchCqrs.Domain/Entities/User.cs` (bỏ `PasswordHash`, `GoogleSubject`, `GoogleIssuer`, `ChangePassword`), `AppDbContext.cs`, `IApplicationDbContext.cs`, `UserAuthorizationRepository.cs` (bỏ `GetRoleAsync` nếu không còn ai dùng)
- Create: migration DMS `RemoveDmsCredentials`; `src/CleanArchCqrs.API/Controllers/MeController.cs`; `src/CleanArchCqrs.Application/Users/Queries/GetMe/GetMeQuery.cs` (+ handler, DTO)
- Test: `tests/CleanArchCqrs.Tests/Users/GetMeQueryTests.cs`, `tests/CloudDms.UnitTests/Architecture/NoLegacyAuthTests.cs`

**Interfaces:**
- Produces:
  - `GET /api/me` → `MeDto(Guid UserId, string Email, string FirstName, string LastName, string? Role, IReadOnlyList<string> Roles, Guid? TenantId, Guid? DepartmentId, IReadOnlyList<string> Permissions)`. `Role` = `RolePrecedence.Primary`. Roles và permissions lấy từ snapshot Redis của request; tên lấy từ DMS DB.
  - Plan 3 (FE) dùng endpoint này thay cho việc giải mã JWT.

- [ ] **Step 1: Viết test (thất bại)**

- `GetMeQueryTests.ReturnsProfileAndPrimaryRole`: user `{Employee, TenantAdmin}` thì `Role == "TenantAdmin"`, `Roles` có đủ 2.
- `NoLegacyAuthTests.NoHs256OrJwtIssuanceInDms`: assembly DMS không còn type tên `JwtTokenService` và không tham chiếu `SymmetricSecurityKey`.
- `NoLegacyAuthTests.UserEntityHasNoCredentialProperties`: `User` không có property `PasswordHash`, `GoogleSubject`, `GoogleIssuer`.

- [ ] **Step 2: Chạy test và xác nhận fail**

Run: `dotnet test tests/CleanArchCqrs.Tests --filter FullyQualifiedName~GetMeQueryTests` rồi `dotnet test tests/CloudDms.UnitTests --filter FullyQualifiedName~NoLegacyAuthTests`
Expected: FAIL.

- [ ] **Step 3: Xoá code cũ, thêm `/api/me`, tạo migration**

Run: `$env:CLOUD_DMS_MIGRATION_CONNECTION="Server=localhost;Database=design_only;User=design;Password=design"; dotnet ef migrations add RemoveDmsCredentials --project src/CleanArchCqrs.Infrastructure --startup-project src/CleanArchCqrs.Infrastructure`
Kiểm tra file sinh ra chỉ drop đúng các cột/bảng đã liệt kê, rồi chạy `dotnet ef migrations has-pending-model-changes` (cùng tham số). Expected: `No changes have been made to the model since the last migration.`

- [ ] **Step 4: Chạy lại toàn bộ test**

Run: `dotnet build dotnet-clean-architecture-cqrs-starter.sln`, `dotnet test tests/CloudDms.UnitTests`, `dotnet test tests/CleanArchCqrs.Tests`, `dotnet test tests/AuthService.UnitTests`
Expected: tất cả PASS. Test cũ của luồng login/refresh DMS bị xoá cùng tính năng; test nghiệp vụ không được xoá.

- [ ] **Step 5: Commit**

```bash
git add -A src tests
git commit -m "feat(api): go xac thuc cu khoi DMS, drop cot credential, them /api/me"
```

### Task 12: Lệnh bootstrap tài khoản test SystemAdmin

**Files:**
- Create: `tools/CloudDms.Bootstrap/CloudDms.Bootstrap.csproj`, `tools/CloudDms.Bootstrap/Program.cs`, `tools/CloudDms.Bootstrap/SystemAdminBootstrapper.cs` (tham khảo `tools/CloudDms.Migration/FreshDatabaseBootstrapper.cs` của SSO); thêm vào `.sln`
- Test: `tests/CloudDms.IntegrationTests/Bootstrap/SystemAdminBootstrapperTests.cs`

**Interfaces:**
- Produces:
  - `dotnet run --project tools/CloudDms.Bootstrap -- --system-admin`.
  - Đọc `BOOTSTRAP_ADMIN_EMAIL`, `BOOTSTRAP_ADMIN_PASSWORD`, `BOOTSTRAP_ADMIN_FIRST_NAME`, `BOOTSTRAP_ADMIN_LAST_NAME` cùng connection string DMS/Auth từ biến môi trường. Thiếu biến nào thì thoát với mã khác 0 và in tên biến thiếu, không in giá trị.
  - `SystemAdminBootstrapper.EnsureAsync(string email, string password, string firstName, string lastName, CancellationToken ct) -> Task<BootstrapResult>` với `public sealed record BootstrapResult(Guid UserId, bool Created);`.
  - Tạo user DMS và role `SystemAdmin` (dùng seed role/permission của `DbInitializer`), provision danh tính Auth với mật khẩu (BCrypt work factor theo cấu hình Auth), chờ provisioning áp dụng xong. Không ghi mật khẩu ra log.

- [ ] **Step 1: Viết test (thất bại)**

- `Ensure_OnEmptyDatabases_CreatesAdminWhoCanLogIn`
- `Ensure_RunTwice_SecondReturnsCreatedFalse_NoDuplicate`
- `Ensure_ExistingEmailWithoutSystemAdminRole_FailsWithoutChanges`

- [ ] **Step 2: Chạy test và xác nhận fail**

Run: `dotnet test tests/CloudDms.IntegrationTests --filter FullyQualifiedName~SystemAdminBootstrapperTests`
Expected: FAIL.

- [ ] **Step 3: Cài đặt theo Interfaces**

- [ ] **Step 4: Chạy lại test**

Run: lệnh ở Step 2
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add -A tools/CloudDms.Bootstrap tests/CloudDms.IntegrationTests dotnet-clean-architecture-cqrs-starter.sln
git commit -m "feat(tools): lenh bootstrap tai khoan test SystemAdmin"
```

### Task 13: Kiểm chứng tổng thể Plan 1

**Files:**
- Create: `docs/superpowers/plans/2026-11-08-sso-auth-port-backend-verification.md` (bảng L1–L8 → tên test chứng minh)

- [ ] **Step 1: Chạy toàn bộ**

Run (Docker Desktop đang chạy): `dotnet build dotnet-clean-architecture-cqrs-starter.sln`, `dotnet test tests/CloudDms.UnitTests`, `dotnet test tests/CleanArchCqrs.Tests`, `dotnet test tests/AuthService.UnitTests`, `dotnet test tests/CloudDms.IntegrationTests`
Expected: tất cả PASS, không có test bị skip trong các nhóm `Security`, `Auth`, `Bootstrap`.

- [ ] **Step 2: Lập bảng L1–L8**

Mỗi lỗ hổng ở mục 3 của spec ứng với ít nhất một tên test đã pass. L5 (FE lưu token) và phần Kong của L1 ghi "Plan 3" và "Plan 2". L8 ghi bằng chứng `git grep` cho thấy không có khoá/mật khẩu trong `appsettings*.json` đã commit.

- [ ] **Step 3: Kiểm tra không lọt file bí mật**

Run: `git status --short` và `git diff origin/anhThanh_testAuth --stat -- src/CleanArchCqrs.API/appsettings.json src/CleanArchCqrs.Infrastructure/Migrations/20261106175551_SeedLocalSystemAdmin.cs`
Expected: hai file này không nằm trong bất kỳ commit nào của nhánh.

- [ ] **Step 4: Commit**

```bash
git add docs/superpowers/plans/2026-11-08-sso-auth-port-backend-verification.md
git commit -m "docs: bang kiem chung L1-L8 cho Plan 1"
```
