# Định tuyến người duyệt yêu cầu quota theo cơ cấu tổ chức — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Yêu cầu tăng quota được gửi tới và duyệt bởi đúng người quản lý trực tiếp theo cơ cấu tổ chức (không theo người tạo tài khoản), kiểm tra quota theo nguồn cấp, và mọi thay đổi quota đi đúng mô hình multi-provider.

**Architecture:** Hai service mới ở `Application/Features/Quota/Services`:
- `IQuotaApproverRouting`: một chỗ duy nhất quyết định ai xem, duyệt và nhận thông báo cho một request. Dùng chung cho query danh sách, Decide, Reject và hai worker.
- `IQuotaSourceResolver`: xác định quota được tăng (target) và nguồn cấp (source) của người yêu cầu. Thay cho `ApproverRemainingQuotaCalculator`.

Cột `QuotaRequest.ApproverId` được giữ lại, chỉ còn mang nghĩa "người duyệt chính dự kiến", không dùng để phân quyền. Không có migration.

**Tech Stack:** .NET 8, MediatR, EF Core (MySQL; test bằng EF InMemory + xUnit + FluentAssertions + Moq), React 19 + TypeScript + Tailwind.

**Spec:** `docs/superpowers/specs/2026-10-30-quota-request-approver-routing-design.md` (đọc kèm `docs/superpowers/specs/2026-10-28-multi-provider-folder-tree-design.md`).

## Global Constraints

- Tuân thủ `CLAUDE.md`, `AGENTS.md`, `ARCHITECTURE.md`, `SECURITY.md` của `Cloud-DMS`: 4 tầng Clean Architecture, use case qua MediatR, interface ở `Application`.
- Thông báo lỗi, tài liệu và text UI viết bằng **tiếng Việt**.
- Không thêm NuGet/npm package mới.
- Không thêm migration, không thêm cột (spec §5).
- Mọi thay đổi quota đi qua `IQuotaAllocationService` (`GrantAsync`), không ghi trực tiếp `Tenant.StorageQuotaBytes` / `Department.QuotaBytes` / `UserStorageQuota.QuotaBytes` (spec §4.7).
- Notification và lời gọi provider (`EnsureFolderAsync`) đặt **ngoài** lambda của execution strategy, sau khi commit thành công.
- Department admin và Employee không bao giờ thấy tên tài khoản lưu trữ.
- Branch: `feature/multi-provider-folder-tree` ở cả `Cloud-DMS` và `Cloud-DMS-FE` (kiểm `git branch --show-current` trước khi commit). Ở FE **không** commit thư mục `dist/`.
- Commit message kết thúc bằng `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- Lệnh test unit: `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~<TênClass>"`. Lệnh test integration (cần Docker cho MySQL): `dotnet test tests/CloudDms.IntegrationTests --filter "FullyQualifiedName~<TênClass>"`. FE: `npm run build` trong `Cloud-DMS-FE` (0 lỗi TypeScript).

## Review Focus

1. **Người yêu cầu bị khoá** (`IsActive = false`) mà còn request chờ: request không được hiện ra cũng không được duyệt. Test thuộc Task 1.
2. **Một tài khoản mang cả role TenantAdmin và DepartmentAdmin:** không được tự duyệt request của chính mình, không được tính là trưởng phòng. Test thuộc Task 1.
3. **Phòng trống trưởng phòng, sau đó trưởng phòng mới được kích hoạt:** request chuyển về trưởng phòng mới, Tenant admin không còn thấy nữa (trừ khi request đã leo thang). Test thuộc Task 1.
4. **System admin bù quota bằng một tài khoản lưu trữ không đủ chỗ trống:** rollback toàn bộ, tổ chức và phòng ban không đổi, request vẫn ở trạng thái chờ duyệt. Test thuộc Task 5.
5. **Hai người cùng hợp lệ duyệt nối tiếp nhau** (Department admin và Tenant admin sau khi leo thang): người sau nhận lỗi "đã được xử lý", quota chỉ tăng một lần. Test thuộc Task 5.

---

### Task 1: `IQuotaApproverRouting` — quy tắc ai được xem và duyệt

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/Quota/Services/IQuotaApproverRouting.cs`
- Create: `src/CleanArchCqrs.Application/Features/Quota/Services/QuotaApproverRouting.cs`
- Modify: `src/CleanArchCqrs.Application/DependencyInjection/ApplicationServiceExtensions.cs` (đăng ký scoped)
- Modify: `tests/CleanArchCqrs.Tests/Quota/QuotaApprovalTestSeed.cs`
- Test: `tests/CleanArchCqrs.Tests/Quota/QuotaApproverRoutingTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public sealed record ApproverScope(Guid UserId, string Role, Guid? TenantId, Guid? DepartmentId);

  public interface IQuotaApproverRouting
  {
      // null nếu user không tồn tại, bị khoá, hoặc role cao nhất không phải SystemAdmin/TenantAdmin/DepartmentAdmin.
      Task<ApproverScope?> GetScopeAsync(Guid userId, CancellationToken ct);
      // Lọc SQL-translatable: request Pending mà scope được xem và duyệt.
      IQueryable<QuotaRequest> ApplyActionableFilter(IQueryable<QuotaRequest> requests, ApproverScope scope);
      Task<bool> CanActAsync(Guid requestId, ApproverScope scope, CancellationToken ct);
      // Mọi user đang hoạt động mà CanActAsync == true.
      Task<IReadOnlyList<User>> GetEligibleApproversAsync(Guid requestId, CancellationToken ct);
      // Cấp trên dùng khi leo thang: Employee → TenantAdmin của T; DepartmentAdmin → SystemAdmin; TenantAdmin → rỗng.
      Task<IReadOnlyList<User>> GetUpperLevelApproversAsync(Guid requestId, CancellationToken ct);
      // Người duyệt chính dự kiến lúc tạo request (spec §5); null nếu không tìm được ai.
      Task<Guid?> ResolvePrimaryApproverIdAsync(User requester, CancellationToken ct);
  }
  ```
- Produces (seed): `QuotaApprovalTestSeed` có thêm `OtherDepartmentAdminId` (DepartmentAdmin phòng HR), `OtherEmployeeId` (Employee phòng HR), `OtherTenantId`, `OtherTenantAdminId`, `OtherTenantDepartmentId`, `OtherTenantDepartmentAdminId`, cùng helper công khai `public static Guid AddAccount(AppDbContext ctx, Guid? tenantId, Guid? departmentId, string role, bool isActive = true, params string[] extraRoles)` (tra role theo tên trong `ctx.Roles`, gọi `SaveChanges`). Employee mặc định của seed đổi thành `CreatedByUserId = TenantAdminId`, để tái hiện lỗi "người tạo không phải trưởng phòng".

**Quy tắc** (spec §4.2). "Role của X" = `QuotaAccountRoles.Resolve(X)` (role cao nhất). "Đang hoạt động" = `IsActive && role tương ứng`. Mọi nhánh đều yêu cầu: `r.Status == Pending`, `r.Requester.IsActive`, `r.RequesterId != scope.UserId`.

| Scope | Thấy request khi người yêu cầu R… |
|---|---|
| DepartmentAdmin của D | R là Employee và `R.DepartmentId == D` |
| TenantAdmin của T | (a) R là DepartmentAdmin, `R.TenantId == T`, `R.DepartmentId != null`; (b) R là Employee, `R.TenantId == T`, và (`r.EscalatedForOverdue` **hoặc** phòng `R.DepartmentId` không có DepartmentAdmin đang hoạt động); (c) R là Employee/DepartmentAdmin, `R.TenantId == T`, `R.DepartmentId == null` |
| SystemAdmin | (a) R là TenantAdmin; (b) R là DepartmentAdmin và (`r.EscalatedForOverdue` **hoặc** tổ chức `R.TenantId` không có TenantAdmin đang hoạt động) |

`ResolvePrimaryApproverIdAsync`: chọn người đang hoạt động theo thứ tự ưu tiên, lấy người có `CreatedAt` sớm nhất ở mỗi cấp.
- Employee: DepartmentAdmin của D → TenantAdmin của T → SystemAdmin.
- DepartmentAdmin: TenantAdmin của T → SystemAdmin.
- TenantAdmin: SystemAdmin.
- SystemAdmin: null.

- [ ] **Step 1: Mở rộng seed** theo khối Produces ở trên. Chạy `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~Quota"`. Kỳ vọng: các test cũ vẫn PASS (seed chỉ thêm dữ liệu, không thêm `QuotaAllocation` nào).

- [ ] **Step 2: Viết test thất bại** trong `QuotaApproverRoutingTests.cs`. Mỗi test tạo seed mới qua `TestDbContextFactory.Create()`, tạo request bằng `AddPendingRequest(ctx, requester, approverId: <bất kỳ>, ...)` và đọc kết quả qua `ApplyActionableFilter(ctx.QuotaRequests, scope).Select(r => r.Id)`:
  ```csharp
  [Fact] Employee_request_visible_to_department_admin_even_when_created_by_tenant_admin()
      // scope(DepartmentAdminId) chứa request của EmployeeId; scope(TenantAdminId) KHÔNG chứa
  [Fact] Employee_request_not_visible_to_other_department_admin()            // scope(OtherDepartmentAdminId) rỗng
  [Fact] Employee_request_visible_to_tenant_admin_when_department_has_no_active_admin()
      // set DepartmentAdmin.IsActive=false → scope(TenantAdminId) chứa; scope(DepartmentAdminId) == null
  [Fact] Vacant_department_request_moves_to_new_head_once_activated()
      // DepartmentAdmin cũ IsActive=false; AddAccount(DepartmentAdmin, D, isActive:false) → TenantAdmin thấy;
      // bật IsActive=true cho người mới → người mới thấy, TenantAdmin không thấy
  [Fact] Escalated_employee_request_visible_to_both_department_admin_and_tenant_admin()
  [Fact] Department_admin_request_visible_to_tenant_admin_only_until_escalated()
      // chưa leo thang: TenantAdmin thấy, SystemAdmin không; EscalatedForOverdue=true: cả hai thấy
  [Fact] Department_admin_request_visible_to_system_admin_when_tenant_has_no_active_admin()
  [Fact] Tenant_admin_request_visible_to_system_admin()
  [Fact] Other_tenant_admin_never_sees_requests_of_this_tenant()             // scope(OtherTenantAdminId) rỗng với mọi request
  [Fact] Inactive_requester_request_is_hidden()                              // Review Focus #1
  [Fact] User_with_tenant_admin_and_department_admin_roles_cannot_act_on_own_request_and_is_not_department_head()
      // AddAccount(TenantAdmin, extraRoles: DepartmentAdmin, departmentId: D) gửi request → scope của chính họ không chứa;
      // DepartmentAdmin gốc tắt đi → request của Employee hiện ở TenantAdmin (người lai không được tính là trưởng phòng)  // Review Focus #2
  [Fact] Department_less_requester_request_visible_to_tenant_admin()
  [Fact] GetEligibleApproversAsync_matches_CanActAsync()
      // request Employee, phòng trống → trả đúng {TenantAdminId}
  [Fact] GetUpperLevelApproversAsync_returns_tenant_admins_for_employee_and_system_admins_for_department_admin()
  [Fact] ResolvePrimaryApproverIdAsync_follows_priority_order()
      // Employee → DepartmentAdminId; tắt DepartmentAdmin → TenantAdminId; DepartmentAdmin → TenantAdminId; TenantAdmin → SystemAdminId
  [Fact] GetScopeAsync_returns_null_for_employee_and_inactive_admin()
  ```

- [ ] **Step 3: Chạy test để thấy fail**
  Run: `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~QuotaApproverRoutingTests"`. Kỳ vọng: lỗi biên dịch, vì `IQuotaApproverRouting` chưa tồn tại.

- [ ] **Step 4: Cài đặt `QuotaApproverRouting`** theo bảng quy tắc. `ApplyActionableFilter` phải là một biểu thức `Where` duy nhất dịch được sang SQL. Viết "role cao nhất" bằng `UserRoles.Any(...)` / `!UserRoles.Any(...)` trên tên role từ `QuotaAccountRoles`. `CanActAsync` = `ApplyActionableFilter(_context.QuotaRequests.Where(r => r.Id == requestId), scope).AnyAsync()`, để hai nơi không thể lệch nhau. `GetEligibleApproversAsync`: lấy các ứng viên (admin đang hoạt động cùng `TenantId` với người yêu cầu, cộng mọi SystemAdmin đang hoạt động), rồi lọc bằng `CanActAsync`. Đăng ký `services.AddScoped<IQuotaApproverRouting, QuotaApproverRouting>()`.

- [ ] **Step 5: Chạy test để thấy pass.** Cùng lệnh như Step 3. Kỳ vọng: PASS toàn bộ.

- [ ] **Step 6: Commit**
  ```bash
  git add src/CleanArchCqrs.Application/Features/Quota/Services/IQuotaApproverRouting.cs src/CleanArchCqrs.Application/Features/Quota/Services/QuotaApproverRouting.cs src/CleanArchCqrs.Application/DependencyInjection/ApplicationServiceExtensions.cs tests/CleanArchCqrs.Tests/Quota/QuotaApprovalTestSeed.cs tests/CleanArchCqrs.Tests/Quota/QuotaApproverRoutingTests.cs
  git commit -m "feat(quota): dinh tuyen nguoi duyet theo co cau to chuc"
  ```

---

### Task 2: `IQuotaSourceResolver` — target và nguồn cấp của người yêu cầu

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/Quota/Services/IQuotaSourceResolver.cs`
- Create: `src/CleanArchCqrs.Application/Features/Quota/Services/QuotaSourceResolver.cs`
- Modify: `src/CleanArchCqrs.Application/DependencyInjection/ApplicationServiceExtensions.cs`
- Test: `tests/CleanArchCqrs.Tests/Quota/QuotaSourceResolverTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public sealed record QuotaSource(
      QuotaOwnerKind TargetKind, Guid TargetId, long TargetCurrentBytes,
      QuotaOwnerKind? SourceKind, Guid? SourceId, long? SourceRemainingBytes);

  public interface IQuotaSourceResolver
  {
      // requester phải được load kèm UserRoles.Role. tracking=false cho query chỉ đọc (Task 4).
      Task<Result<QuotaSource>> ResolveAsync(User requester, CancellationToken ct, bool tracking = true);
      // Σ(GrantedBytes − AllocatedToChildrenBytes) của owner, clamp về 0.
      Task<long> GetRemainingAsync(QuotaOwnerKind kind, Guid ownerId, CancellationToken ct);
  }
  ```
- Mapping (spec §4.1):
  - Employee → `(User, R.Id, UserStorageQuota.QuotaBytes, Department, R.DepartmentId, remaining)`.
  - DepartmentAdmin → `(Department, D, Department.QuotaBytes, Tenant, T, remaining)`.
  - TenantAdmin → `(Tenant, T, Tenant.StorageQuotaBytes, null, null, null)`.
- Lỗi (giữ nguyên văn):
  - SystemAdmin → `"Không thể tăng quota cho tài khoản SystemAdmin."`
  - Employee/DepartmentAdmin không có `DepartmentId` → `"Tài khoản của bạn chưa thuộc phòng ban nào nên chưa thể gửi yêu cầu tăng quota."`
  - Tenant/Department không tồn tại → giữ thông báo hiện có trong `DecideQuotaRequestCommandHandler.ResolveRequesterQuotaTargetAsync`.

- [ ] **Step 1: Viết test thất bại** (dùng `QuotaApprovalTestSeed`):
  ```csharp
  [Fact] Employee_target_is_user_and_source_is_department_remaining()
      // TargetKind User, TargetCurrentBytes == EmployeeQuota, SourceKind Department, SourceRemainingBytes == 12 * GB
  [Fact] Department_admin_target_is_department_and_source_is_tenant_remaining()
      // TargetKind Department, TargetCurrentBytes == DepartmentQuota, SourceKind Tenant, SourceRemainingBytes == 82 * GB
  [Fact] Tenant_admin_target_is_tenant_and_has_no_source()                    // SourceKind null, SourceRemainingBytes null
  [Fact] System_admin_fails()
  [Fact] Department_less_employee_fails_with_no_department_message()
  [Fact] GetRemainingAsync_clamps_overallocated_owner_to_zero()               // AllocatedToChildren > Granted → 0
  ```
- [ ] **Step 2: Chạy test để thấy fail.** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~QuotaSourceResolverTests"`. Kỳ vọng: lỗi biên dịch.
- [ ] **Step 3: Cài đặt `QuotaSourceResolver`** theo mapping. Mặc định load entity target **có tracking**, vì `DecideQuotaRequestCommandHandler` gọi resolver trong transaction của nó. Khi `tracking == false` thì dùng `AsNoTracking`. Đăng ký scoped.
- [ ] **Step 4: Chạy test để thấy pass.** Kỳ vọng: PASS.
- [ ] **Step 5: Commit** `feat(quota): xac dinh nguon cap quota theo nguoi yeu cau`.

---

### Task 3: `CreateQuotaRequestCommandHandler` theo routing mới

**Files:**
- Modify: `src/CleanArchCqrs.Application/Features/Quota/Commands/CreateQuotaRequest/CreateQuotaRequestCommandHandler.cs`
- Test: `tests/CleanArchCqrs.Tests/Quota/CreateQuotaRequestCommandTests.cs`, `tests/CleanArchCqrs.Tests/Quota/QuotaFeatureGateTests.cs`, `tests/CloudDms.IntegrationTests/Quota/QuotaFinalReviewFixIntegrationTests.cs` (chỉ sửa chỗ gọi constructor)

**Interfaces:**
- Consumes: `IQuotaApproverRouting.ResolvePrimaryApproverIdAsync`, `IQuotaApproverRouting.GetEligibleApproversAsync` (Task 1); `IQuotaSourceResolver.ResolveAsync` (Task 2).
- Produces: constructor `CreateQuotaRequestCommandHandler(IApplicationDbContext, ICurrentUserService, IQuotaNotificationService, IQuotaFeatureGate, IQuotaApproverRouting, IQuotaSourceResolver)`.

Hành vi:
- Bỏ `CreatedByUserId` và `ResolveCurrentQuotaBytesAsync`. Role đọc từ DB (`QuotaAccountRoles.Resolve`), không đọc từ JWT.
- `CurrentQuotaBytes = source.TargetCurrentBytes`.
- `ApproverId = ResolvePrimaryApproverIdAsync(...)`. Nếu null → lỗi `"Hệ thống chưa có quản trị viên để duyệt yêu cầu của bạn."`
- SystemAdmin vẫn bị chặn với thông báo cũ `"Tài khoản của bạn không có cấp trên để gửi yêu cầu tăng quota."`, và bị chặn trước khi gọi resolver.
- Sau khi `SaveChanges` thành công: gọi `NotifyQuotaRequestCreatedAsync(request, approver, requester)` **cho từng** user trong `GetEligibleApproversAsync`.

- [ ] **Step 1: Viết test thất bại** trong `CreateQuotaRequestCommandTests.cs`:
  ```csharp
  [Fact] Employee_created_by_tenant_admin_routes_to_department_admin()
      // seed (Employee.CreatedBy = TenantAdmin) → result.Value.ApproverId == DepartmentAdminId
  [Fact] Employee_in_vacant_department_routes_to_tenant_admin_and_notifies_tenant_admin()
      // DepartmentAdmin.IsActive=false → ApproverId == TenantAdminId; notification mock Verify(created, approver TenantAdminId, Times.Once)
  [Fact] Department_less_employee_is_blocked()          // Failure với message của Task 2
  [Fact] Department_admin_snapshot_uses_department_quota()   // CurrentQuotaBytes == DepartmentQuota
  ```
  Đồng thời cập nhật hoặc xoá các test cũ đang assert `ApproverId == CreatedByUserId`.
- [ ] **Step 2: Chạy test để thấy fail.** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~CreateQuotaRequestCommandTests"`.
- [ ] **Step 3: Sửa handler** theo phần Hành vi. Sửa mọi chỗ khởi tạo handler trong test (unit và integration) để truyền thêm `new QuotaApproverRouting(ctx)` và `new QuotaSourceResolver(ctx)`.
- [ ] **Step 4: Chạy test để thấy pass.** Chạy lại lệnh Step 2, rồi `dotnet build` toàn solution. Kỳ vọng: PASS, 0 lỗi build.
- [ ] **Step 5: Commit** `fix(quota): gui yeu cau toi nguoi quan ly truc tiep thay vi nguoi tao tai khoan`.

---

### Task 4: Danh sách chờ duyệt (`pending-for-me`) và DTO cho màn hình duyệt

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/Quota/DTOs/PendingQuotaRequestDto.cs`
- Modify: `src/CleanArchCqrs.Application/Features/Quota/Queries/GetPendingQuotaRequestsForApprover/GetPendingQuotaRequestsForApproverQuery.cs` (kiểu trả về)
- Modify: `src/CleanArchCqrs.Application/Features/Quota/Queries/GetPendingQuotaRequestsForApprover/GetPendingQuotaRequestsForApproverQueryHandler.cs`
- Modify: `src/CleanArchCqrs.API/Controllers/Quota/QuotaRequestsController.cs` (`GetPendingForMe` trả `Result<List<PendingQuotaRequestDto>>`)
- Test: `tests/CleanArchCqrs.Tests/Quota/DecideAndRejectQuotaRequestTests.cs` (thay test lọc theo `ApproverId` hiện có ở khoảng dòng 145–163)

**Interfaces:**
- Consumes: `IQuotaApproverRouting.GetScopeAsync`, `ApplyActionableFilter` (Task 1); `IQuotaSourceResolver.ResolveAsync` (Task 2).
- Produces (JSON camelCase, FE ở Task 8 đọc đúng các tên này):
  ```csharp
  public sealed record PendingQuotaRequestDto(
      Guid Id, Guid RequesterId, string RequesterName, string RequesterEmail, string? RequesterRole,
      Guid? RequesterDepartmentId, string? RequesterDepartmentName,
      Guid ApproverId, string ApproverName, string QuotaType,
      long CurrentQuotaBytes, long RequestedAdditionalBytes, bool IsTemporary, DateTime? ExpiresAt,
      string Reason, QuotaRequestStatus Status, DateTime CreatedAt, bool EscalatedForOverdue,
      long? SourceRemainingBytes,     // từ QuotaSource; null khi người yêu cầu là TenantAdmin
      bool ViewerOwnsSource,          // người xem là admin của nguồn cấp: DeptAdmin xem request Employee phòng mình, TenantAdmin xem request DeptAdmin
      bool ViewerHasPendingRequest);  // người xem đang có request Storage Pending của chính mình (BR-01)
  ```
- Scope null (Employee gọi) → trả list rỗng, không trả lỗi. Thứ tự: `CreatedAt` tăng dần.

- [ ] **Step 1: Viết test thất bại:**
  ```csharp
  [Fact] PendingForMe_department_admin_sees_employee_request_created_by_tenant_admin()
      // 1 item; RequesterRole == "Employee"; RequesterDepartmentName == "Phòng IT"; SourceRemainingBytes == 12 * GB; ViewerOwnsSource == true
  [Fact] PendingForMe_tenant_admin_sees_vacant_department_employee_request_without_owning_source()
      // DepartmentAdmin IsActive=false → item có ViewerOwnsSource == false, SourceRemainingBytes == 12 * GB
  [Fact] PendingForMe_system_admin_sees_department_admin_request_after_escalation()
      // EscalatedForOverdue = true → SystemAdmin thấy; ViewerOwnsSource == false; SourceRemainingBytes == 82 * GB
  [Fact] PendingForMe_reports_viewer_pending_request()
      // DepartmentAdmin có request Pending của chính mình → mọi item có ViewerHasPendingRequest == true
  [Fact] PendingForMe_returns_empty_for_employee()
  ```
- [ ] **Step 2: Chạy test để thấy fail.** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~DecideAndRejectQuotaRequestTests.PendingForMe"`.
- [ ] **Step 3: Cài đặt handler** (constructor thêm `IQuotaApproverRouting`, `IQuotaSourceResolver`): lấy scope → `ApplyActionableFilter(_context.QuotaRequests.AsNoTracking().Include(Requester...).Include(Approver))` → map sang DTO. Với mỗi item gọi `ResolveAsync(requester, ct, tracking: false)` (N nhỏ).
- [ ] **Step 4: Chạy test để thấy pass.** Thêm `dotnet build`. Kỳ vọng: PASS.
- [ ] **Step 5: Commit** `feat(quota): danh sach cho duyet theo co cau to chuc kem thong tin nguon cap`.

---

### Task 5: Duyệt / Từ chối theo routing, kiểm tra theo nguồn cấp, System admin bù quota cho tổ chức

**Files:**
- Modify: `src/CleanArchCqrs.Application/Features/Quota/Commands/DecideQuotaRequest/DecideQuotaRequestCommandHandler.cs`
- Modify: `src/CleanArchCqrs.Application/Features/Quota/Commands/RejectQuotaRequest/RejectQuotaRequestCommandHandler.cs`
- Delete: `src/CleanArchCqrs.Application/Features/Quota/Services/IApproverRemainingQuotaCalculator.cs`, `src/CleanArchCqrs.Application/Features/Quota/Services/ApproverRemainingQuotaCalculator.cs` (gỡ đăng ký DI)
- Modify (sửa constructor hoặc xoá test calculator): `tests/CleanArchCqrs.Tests/Quota/DecideAndRejectQuotaRequestTests.cs`, `tests/CleanArchCqrs.Tests/Quota/QuotaDecisionConcurrencyTests.cs`, `tests/CleanArchCqrs.Tests/Quota/Allocation/QuotaAllocationFlowTests.cs`, `tests/CloudDms.IntegrationTests/Quota/QuotaDecisionConcurrencyIntegrationTests.cs`, `tests/CloudDms.IntegrationTests/Quota/QuotaGrantExpiryWorkerIntegrationTests.cs`
- Test: `tests/CleanArchCqrs.Tests/Quota/DecideQuotaRoutingAndTopUpTests.cs`

**Interfaces:**
- Consumes: `GetScopeAsync`, `CanActAsync` (Task 1); `IQuotaSourceResolver` (Task 2); `IQuotaAllocationService.GrantAsync`; `IExternalFolderService.EnsureFolderAsync(provider, storage, new StorageNode(ExternalFolderNodeKind.Tenant, tenantId), ct)`; `IStorageServiceFactory.CreateService(provider)`.
- Produces:
  - Constructor `DecideQuotaRequestCommandHandler(IApplicationDbContext, ICurrentUserService, IQuotaApproverRouting, IQuotaSourceResolver, IQuotaNotificationService, IQuotaFeatureGate, IQuotaAllocationService, IExternalFolderService, IStorageServiceFactory, ILogger<DecideQuotaRequestCommandHandler>)`.
  - Constructor `RejectQuotaRequestCommandHandler(IApplicationDbContext, ICurrentUserService, IQuotaApproverRouting, IQuotaNotificationService, IQuotaFeatureGate)`.

Luồng Decide trong transaction (thay bước 2, 5, 7 hiện có):
1. `scope = GetScopeAsync(currentUserId)`. Nếu `scope == null` hoặc `!CanActAsync(requestId, scope)` → `"Bạn không có quyền xử lý yêu cầu này."` Kiểm tra Pending trước để giữ đúng thông báo `QuotaRequestMessages.AlreadyDecided`, vì request không còn Pending cũng sẽ làm `CanActAsync` trả false.
2. `source = ResolveAsync(requester)`.
3. Theo `source.TargetKind`:
   - **Tenant:** giữ nguyên luồng hiện tại (bắt buộc `StorageProviderId`).
   - **User:** nếu `approved > SourceRemainingBytes` → `"Dung lượng duyệt ({X}) vượt quá quota còn lại của phòng ban. Phòng ban còn: {Y}."`
   - **Department:** nếu `approved > SourceRemainingBytes`:
     - `scope.Role == SystemAdmin`: bắt buộc `StorageProviderId`, nếu thiếu → `"Tổ chức chỉ còn {Y}. Vui lòng chọn tài khoản lưu trữ để bù phần thiếu."` Có thì `shortfall = approved − SourceRemainingBytes` → gọi `GrantAsync(Tenant, T, shortfall, providerId)` **trước** khi cấp cho phòng ban.
     - Người duyệt khác → `"Dung lượng duyệt ({X}) vượt quá quota còn lại của tổ chức. Tổ chức còn: {Y}."`
4. `GrantAsync(source.TargetKind, source.TargetId, approved, providerId nếu Tenant)`. Bỏ qua `StorageProviderId` khi không dùng.
5. History: giữ dòng hiện có. Nếu có bù cho tổ chức, thêm một dòng `QuotaHistory` nữa với `EventType = Approved`, `AccountId = requester.Id`, `OldQuotaBytes/NewQuotaBytes` = tổng của tổ chức trước và sau, `Note = "Bù {shortfall} byte cho tổ chức từ tài khoản lưu trữ {providerName} để duyệt yêu cầu."`
6. `QuotaGrant` (nếu `IsTemporary`) chỉ ghi phần cấp cho target. Phần bù cho tổ chức là vĩnh viễn (spec §4.7).
7. Lambda trả thêm `Guid? tenantGrantProviderId` (provider được cấp ở cấp Tenant, nếu có). Sau khi lambda trả về thành công, cạnh chỗ gửi notification: nếu khác null thì gọi `EnsureFolderAsync` cho node Tenant theo kiểu best-effort, dùng lại đúng khối try/catch và log của `GrantTenantStorageQuotaCommandHandler`.

Reject: thay `quotaRequest.ApproverId != currentUserId` bằng `GetScopeAsync` + `CanActAsync`, giữ nguyên thứ tự kiểm tra Pending như ở Decide.

- [ ] **Step 1: Viết test thất bại** trong `DecideQuotaRoutingAndTopUpTests.cs`. Mock `IExternalFolderService` và `IStorageServiceFactory`; seed thêm provider thứ hai `SecondProviderId` có `TotalCapacityBytes = 50 * GB`.
  ```csharp
  [Fact] Department_admin_approves_employee_request_created_by_tenant_admin()     // EmployeeQuota + 2GB
  [Fact] Tenant_admin_approves_vacant_department_request_and_quota_comes_from_department()
      // Department allocation AllocatedToChildren tăng 2GB; Tenant allocation không đổi
  [Fact] Department_admin_cannot_approve_over_department_remaining()               // 13GB > 12GB → Failure chứa "Phòng ban còn"
  [Fact] Other_department_admin_cannot_decide_or_reject()                          // cả Decide lẫn Reject → "Bạn không có quyền xử lý yêu cầu này."
  [Fact] Second_approver_after_escalation_gets_already_decided()                   // Review Focus #5: DeptAdmin duyệt, rồi TenantAdmin duyệt → AlreadyDecided; quota tăng đúng một lần
  [Fact] System_admin_tops_up_tenant_from_chosen_provider_then_grants_department()
      // request DeptAdmin 90GB, Tenant remaining 82GB, EscalatedForOverdue=true, provider=SecondProviderId
      // → Tenant total 108GB (100+8), có QuotaAllocation Tenant trên SecondProviderId với GrantedBytes 8GB,
      //   Department total 110GB, phần Department mới có ParentAllocationId trỏ tới phần Tenant trên SecondProviderId,
      //   phần Department cũ (provider gốc) tăng 82GB (FIFO), có 2 dòng QuotaHistory cho request,
      //   EnsureFolderAsync được gọi đúng 1 lần với StorageNode(Tenant, TenantId)
  [Fact] System_admin_top_up_requires_provider_when_tenant_is_short()              // thiếu provider → message "Vui lòng chọn tài khoản lưu trữ để bù phần thiếu"
  [Fact] System_admin_top_up_with_insufficient_provider_capacity_rolls_back()
      // Review Focus #4: SecondProvider 5GB, cần bù 8GB → Failure; Tenant/Department/QuotaAllocation không đổi; request vẫn Pending
  [Fact] System_admin_does_not_top_up_when_tenant_has_enough()                     // không chọn provider, request 10GB → không có allocation Tenant mới
  [Fact] Temporary_department_request_with_top_up_records_grant_only_for_department()
      // QuotaGrant.TargetKind == Department, GrantedBytes == approved
  [Fact] Approving_tenant_admin_request_on_new_provider_ensures_tenant_folder()
  [Fact] Folder_creation_failure_does_not_fail_approval()                          // EnsureFolderAsync ném lỗi → result IsSuccess
  ```
- [ ] **Step 2: Chạy test để thấy fail.** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~DecideQuotaRoutingAndTopUpTests"`.
- [ ] **Step 3: Sửa `DecideQuotaRequestCommandHandler`** theo luồng ở trên. Xoá `ResolveRequesterQuotaTargetAsync`; map `QuotaOwnerKind` sang `QuotaGrantTargetKind` (User/Department/Tenant) cho `QuotaGrant`.
- [ ] **Step 4: Sửa `RejectQuotaRequestCommandHandler`.**
- [ ] **Step 5: Xoá calculator** cùng đăng ký DI. Sửa mọi chỗ khởi tạo hai handler trong test. Xoá các test `Calculator_*`, vì phần này đã được `QuotaSourceResolverTests` bao phủ. Viết lại các test cũ assert "SystemAdmin luôn đủ quota (Q-2)" cho đúng quy tắc mới.
- [ ] **Step 6: Chạy toàn bộ test Quota.** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~Quota"`. Kỳ vọng: PASS.
- [ ] **Step 7: Commit** `fix(quota): duyet theo co cau, kiem tra theo nguon cap, SystemAdmin bu quota cho to chuc`.

---

### Task 6: Tự huỷ request khi người yêu cầu đổi vai trò, chuyển phòng hoặc bị khoá; giữ nguyên quota và folder khi thay Tenant admin

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/Quota/Services/IPendingQuotaRequestCanceller.cs`
- Create: `src/CleanArchCqrs.Application/Features/Quota/Services/PendingQuotaRequestCanceller.cs`
- Modify: `src/CleanArchCqrs.Application/Common/Interfaces/IQuotaNotificationService.cs`, `src/CleanArchCqrs.Infrastructure/Services/QuotaNotificationService.cs`, mọi `NoOpQuotaNotificationService` trong `tests/`
- Modify (gọi canceller): `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/AssignVacantDepartmentLead/AssignVacantDepartmentLeadCommandHandler.cs`, `.../TenantAdmin/Commands/OffboardDepartmentAdmin/OffboardDepartmentAdminCommandHandler.cs`, `.../SystemAdmin/Commands/AssignUserRoles/AssignUserRolesCommandHandler.cs`, `.../SystemAdmin/Commands/UpdateUser/UpdateUserCommandHandler.cs`, `.../SystemAdmin/Commands/DeleteUser/DeleteUserCommandHandler.cs`, `.../DepartmentAdmin/Commands/SetupDepartment/SetupDepartmentCommandHandler.cs`
- Test: `tests/CleanArchCqrs.Tests/Quota/PendingQuotaRequestCancellerTests.cs`, `tests/CleanArchCqrs.Tests/Quota/TenantAdminHandoverTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public interface IPendingQuotaRequestCanceller
  {
      // Huỷ mọi request Pending của requester trong DbContext hiện tại; KHÔNG SaveChanges (caller lưu trong transaction của mình).
      // Trả về các request vừa huỷ để caller gửi notification sau commit.
      Task<IReadOnlyList<QuotaRequest>> CancelPendingForRequesterAsync(Guid requesterId, string reason, Guid? actorUserId, CancellationToken ct);
  }
  // IQuotaNotificationService:
  Task NotifyQuotaRequestAutoCancelledAsync(QuotaRequest request, User requester, string reason, CancellationToken cancellationToken = default);
  ```
- Mỗi request bị huỷ: `Status = Cancelled`, `PendingUniquenessKey = null`, `DecidedAt = now`, `DecidedByUserId = actorUserId`, cùng một dòng `QuotaHistory` (`Cancelled`, `Note = $"Tự động huỷ: {reason}"`).
- Lý do truyền vào (nguyên văn):
  - Đổi role → `"vai trò của tài khoản đã thay đổi."`
  - Chuyển phòng hoặc gắn phòng → `"tài khoản đã chuyển phòng ban."`
  - Khoá tài khoản → `"tài khoản đã bị khoá."`
- Gọi canceller khi:
  - `AssignVacantDepartmentLead`: với người được bổ nhiệm.
  - `OffboardDepartmentAdmin`: với trưởng phòng cũ và người được bổ nhiệm.
  - `AssignUserRoles`: khi tập role hoặc `DepartmentId` thay đổi.
  - `UpdateUser`: khi `IsActive` chuyển từ true sang false.
  - `DeleteUser`: luôn gọi.
  - `SetupDepartment`: khi `DepartmentId` từ null thành có giá trị.
- Notification gửi sau `SaveChanges` hoặc commit của handler, dùng đúng mẫu notification sẵn có của từng handler.

- [ ] **Step 1: Viết test thất bại**
  ```csharp
  // PendingQuotaRequestCancellerTests
  [Fact] Cancels_only_pending_requests_of_requester_and_writes_history()   // request Approved giữ nguyên; Pending → Cancelled, PendingUniquenessKey null, có history "Tự động huỷ: ..."
  [Fact] Promoting_employee_with_pending_request_to_department_lead_cancels_it()
      // chạy AssignVacantDepartmentLeadCommandHandler cho EmployeeId → request Cancelled
  [Fact] Deactivating_requester_cancels_pending_request()                  // UpdateUserCommand IsActive=false
  [Fact] Changing_department_via_assign_roles_cancels_pending_request()
  // TenantAdminHandoverTests
  [Fact] Creating_tenant_admin_for_existing_tenant_keeps_allocations_and_external_folders()
      // đếm QuotaAllocation và ExternalFolder của TenantId trước/sau CreateUserCommand(TenantId = seed.TenantId) → bằng nhau; không có Tenant mới
  [Fact] New_tenant_admin_sees_pending_department_admin_requests()
      // tạo TenantAdmin mới, khoá TenantAdmin cũ → scope(new) chứa request của DepartmentAdmin
  ```
  Khởi tạo các handler hiện có theo đúng mẫu trong test của chính handler đó (ví dụ `AccountCreationFolderProvisioningTests.cs` cho `CreateUserCommandHandler`).
- [ ] **Step 2: Chạy test để thấy fail.** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~PendingQuotaRequestCancellerTests|FullyQualifiedName~TenantAdminHandoverTests"`.
- [ ] **Step 3: Cài đặt canceller và method notification.** Nội dung in-app/email theo mẫu `NotifyQuotaRequestRejectedAsync`, tiêu đề `"Yêu cầu tăng quota đã tự động huỷ"`. Đăng ký DI.
- [ ] **Step 4: Gọi canceller** trong 6 handler kể trên. Thêm phụ thuộc vào constructor và sửa test hiện có của các handler đó.
- [ ] **Step 5: Chạy test để thấy pass.** Chạy lại lệnh Step 2, rồi toàn bộ `dotnet test tests/CleanArchCqrs.Tests`. Kỳ vọng: PASS.
- [ ] **Step 6: Commit** `feat(quota): tu huy yeu cau khi nguoi yeu cau doi vai tro, chuyen phong hoac bi khoa`.

---

### Task 7: Worker leo thang và worker nhắc theo routing

**Files:**
- Modify: `src/CleanArchCqrs.Infrastructure/Workers/QuotaRequestEscalationWorker.cs`
- Modify: `src/CleanArchCqrs.Infrastructure/Workers/QuotaRequestReminderWorker.cs`
- Test: `tests/CloudDms.IntegrationTests/Quota/QuotaRequestReminderAndEscalationWorkerIntegrationTests.cs`

**Interfaces:**
- Consumes: `IQuotaApproverRouting.GetUpperLevelApproversAsync`, `GetEligibleApproversAsync` (Task 1), resolve từ scope của worker.

Escalation (spec §4.5):
- Chọn request: `Pending && !EscalatedForOverdue && CreatedAt <= now − EscalationDays && Requester` không phải TenantAdmin. Bỏ toàn bộ điều kiện B và mọi chỗ đọc `CreatedByUserId`.
- Claim bằng `ExecuteUpdateAsync(SetProperty(EscalatedForOverdue, true))` với điều kiện `Pending && !EscalatedForOverdue`. **Không** đổi `ApproverId`.
- Ghi `QuotaHistory` Escalated với `Note = $"Leo thang do quá hạn xử lý ({EscalationDays} ngày)."`
- Sau commit: `NotifyQuotaRequestEscalatedAsync(request, newApprover: u, oldApprover: <User theo ApproverId>)` cho từng `u` trong `GetUpperLevelApproversAsync`.

Reminder: giữ nguyên claim. Gửi `NotifyQuotaRequestReminderAsync` cho từng user trong `GetEligibleApproversAsync` (sau leo thang danh sách gồm cả hai cấp).

- [ ] **Step 1: Viết lại test integration:**
  ```csharp
  [Fact] Overdue_employee_request_is_flagged_and_tenant_admins_notified_without_changing_approver()
  [Fact] Overdue_department_admin_request_notifies_system_admin()
  [Fact] Overdue_tenant_admin_request_is_skipped()                       // EscalatedForOverdue vẫn false
  [Fact] Overdue_vacant_department_request_is_flagged_and_tenant_admin_notified_again()
  [Fact] Escalation_runs_once_per_request_across_two_worker_runs()
  [Fact] Reminder_after_escalation_goes_to_both_levels()
  ```
  Xoá các test cũ của điều kiện B (người duyệt mất hiệu lực).
- [ ] **Step 2: Chạy test để thấy fail.** `dotnet test tests/CloudDms.IntegrationTests --filter "FullyQualifiedName~QuotaRequestReminderAndEscalationWorkerIntegrationTests"` (cần Docker).
- [ ] **Step 3: Sửa hai worker** theo mô tả ở trên. Viết lại XML doc của class cho khớp quy tắc mới.
- [ ] **Step 4: Chạy test để thấy pass.** Kỳ vọng: PASS. Chạy thêm toàn bộ `dotnet test tests/CloudDms.IntegrationTests --filter "FullyQualifiedName~Quota"`.
- [ ] **Step 5: Commit** `fix(quota): leo thang va nhac theo co cau to chuc`.

---

### Task 8: FE — kiểu dữ liệu, API, `PendingQuotaTable`, `DecideQuotaModal`, `RequestQuotaModal`

Thư mục làm việc: `C:\Users\KayT\Documents\Đồ án\Cloud-DMS-FE`.

**Files:**
- Modify: `src/features/quota/types/quota.types.ts`
- Modify: `src/features/quota/api/quotaApi.ts`
- Modify: `src/features/quota/components/PendingQuotaTable.tsx`
- Modify: `src/features/quota/components/DecideQuotaModal.tsx`
- Modify: `src/features/quota/components/RequestQuotaModal.tsx`

**Interfaces:**
- Consumes: JSON của `PendingQuotaRequestDto` (Task 4).
- Produces:
  ```ts
  export interface PendingQuotaRequestDto extends QuotaRequestDto {
    requesterDepartmentId?: string | null;
    requesterDepartmentName?: string | null;
    sourceRemainingBytes: number | null;
    viewerOwnsSource: boolean;
    viewerHasPendingRequest: boolean;
  }
  // quotaApi.getPendingForMe(): Promise<PendingQuotaRequestDto[]>
  // PendingQuotaTable props: { onShowToast?, onCountChange?, onDecisionSuccess?: () => void, onRequestTopUp?: (shortfallBytes: number) => void }
  // DecideQuotaModal props: { isOpen, request: PendingQuotaRequestDto | null, onClose, onSuccess, onRequestTopUp?: (shortfallBytes: number) => void }  (bỏ maxAvailableBytes)
  // RequestQuotaModal props: thêm initialRequestedBytes?: number
  ```

Hành vi `DecideQuotaModal`:
- `bytesToApprove` = mức đang chọn. `remaining = request.sourceRemainingBytes`. `isShort = remaining !== null && bytesToApprove > remaining`.
- Khi `isShort`: hiện khung cảnh báo `"Nguồn cấp còn {remainingGB} GB, thiếu {shortGB} GB."` Nhãn nguồn: `requesterRole === 'Employee'` → `"Phòng ban"`, `'DepartmentAdmin'` → `"Tổ chức"`.
- Hiện bộ chọn tài khoản lưu trữ (component sẵn có) khi `requesterRole === 'TenantAdmin'` **hoặc** (`requesterRole === 'DepartmentAdmin' && !viewerOwnsSource && isShort`). Trường hợp thứ hai chỉ xảy ra với System admin. Tải danh sách provider khi điều kiện này đúng. Gửi `storageProviderId` khi bộ chọn đang hiện. Thiếu provider thì báo `"Vui lòng chọn tài khoản lưu trữ để phân bổ quota."`
- `isShort && viewerOwnsSource && !viewerHasPendingRequest`: hiện nút `"Xin thêm từ cấp trên"` → gọi `onRequestTopUp(bytesToApprove − remaining)` rồi đóng modal. Nếu `viewerHasPendingRequest` thì hiện dòng chữ `"Bạn đã gửi yêu cầu lên cấp trên, đang chờ duyệt."` thay cho nút.
- `isShort` mà bộ chọn tài khoản lưu trữ **không** hiện: vô hiệu hoá nút "Xác nhận Duyệt". Người duyệt có thể chuyển sang duyệt một phần với mức ≤ remaining, khi đó `isShort` thành false và nút bật lại.
- Đổi tiêu đề phụ `"Yêu cầu từ nhân viên"` thành `"Yêu cầu từ {requesterName}"`, kèm phòng ban nếu có.

Hành vi `PendingQuotaTable`: thêm cột hoặc dòng phụ hiển thị `requesterDepartmentName` (nếu có). Giữ badge leo thang hiện có. Gọi `onDecisionSuccess?.()` sau khi duyệt hoặc từ chối thành công. Chuyển `onRequestTopUp` xuống modal.

`RequestQuotaModal`: khi `isOpen` chuyển sang true và có `initialRequestedBytes`, đặt `requestedGB = Math.ceil(initialRequestedBytes / GB_IN_BYTES)`.

- [ ] **Step 1: Sửa types và `quotaApi.getPendingForMe`.**
- [ ] **Step 2: Sửa `RequestQuotaModal`** (prop `initialRequestedBytes`).
- [ ] **Step 3: Sửa `DecideQuotaModal`** theo phần hành vi ở trên.
- [ ] **Step 4: Sửa `PendingQuotaTable`** (props mới, cột phòng ban, chuyển `onRequestTopUp`).
- [ ] **Step 5: Build.** `npm run build`. Kỳ vọng: 0 lỗi TypeScript. Sửa luôn lỗi type hiện có do các view đang truyền `onDecisionSuccess` khi prop này chưa được khai báo.
- [ ] **Step 6: Commit** (không add `dist/`):
  ```bash
  git add src/features/quota
  git commit -m "feat(fe): man hinh duyet quota hien nguon cap, thieu hut va bu quota"
  ```

---

### Task 9: FE — gắn vào các màn hình Department admin, Tenant admin, System admin

**Files:**
- Modify: `src/features/department-admin/views/DepartmentQuotaView.tsx`
- Modify: `src/features/tenants/views/TenantQuotaView.tsx`
- Create: `src/features/system-admin/views/QuotaApprovalsView.tsx`
- Modify: `src/features/system-admin/SystemAdminPortal.tsx` (thêm mục điều hướng)

**Interfaces:**
- Consumes: `PendingQuotaTable` với `onRequestTopUp`, `RequestQuotaModal` với `initialRequestedBytes` (Task 8).

Hành vi:
- `DepartmentQuotaView` và `TenantQuotaView`: truyền `onRequestTopUp={(bytes) => { setTopUpBytes(bytes); setIsRequestModalOpen(true); }}` vào `PendingQuotaTable`, và truyền `initialRequestedBytes={topUpBytes}` vào `RequestQuotaModal` sẵn có. Reset `topUpBytes` về `undefined` khi mở modal bằng nút "Yêu cầu tăng quota" thường.
- `QuotaApprovalsView` (System admin): tiêu đề `"Duyệt yêu cầu quota"`, chỉ chứa `PendingQuotaTable` với toast của portal. Không có `onRequestTopUp`, vì System admin không có cấp trên.
- `SystemAdminPortal`: thêm mục nav `"Duyệt quota"` (icon Lucide `Inbox`), render `QuotaApprovalsView`, theo đúng cách các view khác đang được khai báo trong file.

- [ ] **Step 1: Sửa `DepartmentQuotaView` và `TenantQuotaView`.**
- [ ] **Step 2: Tạo `QuotaApprovalsView` và gắn vào `SystemAdminPortal`.**
- [ ] **Step 3: Build.** `npm run build`. Kỳ vọng: 0 lỗi.
- [ ] **Step 4: Chạy thử thủ công** (backend chạy local, DB seed):
  1. Tenant admin tạo nhân viên trong phòng IT. Nhân viên gửi yêu cầu 2 GB → Department admin phòng IT thấy và duyệt được.
  2. Department admin xem một yêu cầu lớn hơn phần còn lại của phòng → thấy "thiếu Y GB" và nút "Xin thêm từ cấp trên". Bấm nút → form mở với số GB điền sẵn → gửi. Mở lại yêu cầu → thấy dòng "đang chờ duyệt".
  3. Tenant admin thấy yêu cầu của Department admin. Khoá Department admin → Tenant admin thấy yêu cầu của nhân viên phòng IT, không có nút xin thêm.
  4. System admin mở "Duyệt quota", duyệt yêu cầu của Tenant admin bằng một tài khoản lưu trữ mới → folder tổ chức xuất hiện trên tài khoản đó.
  5. Đánh dấu một yêu cầu của Department admin là đã leo thang (sửa DB) với số GB lớn hơn phần còn lại của tổ chức. System admin thấy bộ chọn tài khoản lưu trữ, duyệt xong thì tổ chức và phòng ban đều tăng đúng.
  6. Đăng nhập Department admin: không thấy tên tài khoản lưu trữ ở bất kỳ đâu.
- [ ] **Step 5: Commit** `feat(fe): gan duyet quota theo co cau vao man hinh cac cap`.
