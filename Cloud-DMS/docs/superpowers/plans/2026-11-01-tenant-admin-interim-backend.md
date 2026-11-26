# Backend: Tenant Admin tạm quản lý phòng khuyết, báo cáo và chi tiết phòng — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:**
- Lúc bình thường, Tenant Admin không thấy file và dung lượng từng nhân viên. Họ chỉ có báo cáo dung lượng phòng và trang chi tiết phòng.
- Khi phòng khuyết TP, Tenant Admin cùng tenant có quyền như TP với riêng phòng đó. File đang giữ lại của TP cũ thì chỉ đọc.

**Architecture:**
- Một service `IDepartmentAuthority` trả lời "người gọi đóng vai gì với phòng D" (TP / Tenant Admin tạm quản lý / không gì). Phòng khuyết được tính theo đúng quy tắc của `QuotaApproverRouting`.
- Mọi nơi đang kiểm `Role == "DepartmentAdmin" && DepartmentId == D` gọi service này. Gồm:
  - `DriveAccessService`;
  - `FileAclQuery` (tạo thêm quyền tạm thời cho từng file);
  - các handler quản lý nhân viên và quota.
- Trạng thái khuyết **không lưu cờ** mà tính lại ở mỗi yêu cầu.

**Tech Stack:** .NET 8, EF Core 8, MediatR 12, xUnit + Moq + FluentAssertions (EF InMemory qua `TestDbContextFactory`).

**Spec:** `docs/superpowers/specs/2026-11-01-tenant-admin-interim-and-department-report-design.md` (gọi là **spec**).
**Phụ thuộc:** plan `2026-11-01-department-admin-handover-backend.md` (gọi là **plan 1**) đã xong. Dùng `Department.VacantLeadUserId`, `IDriveAccessService.ResolveForReadAsync`, helper đọc Kho chung trong `FileAclQuery`, `DriveChildrenDto.IsReadOnly`.
**Plan frontend đi kèm:** `2026-11-01-tenant-admin-interim-frontend.md`.

## Global Constraints

- Giống plan 1: Clean Architecture, MediatR, chuỗi tiếng Việt, không thêm NuGet. Commit theo câu trả lời của chủ dự án ở plan 1, message kết thúc bằng `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Lệnh build và test như plan 1.
- **Branch:** tiếp tục trên `feature/department-admin-handover`, hoặc tạo `feature/tenant-admin-interim` từ nhánh đó (hỏi chủ dự án).
- **Phòng D khuyết** khi không có user nào thoả: `IsActive`, `DepartmentId == D`, có role `DepartmentAdmin`, **không** có role `SystemAdmin` hay `TenantAdmin`. Đây là đúng biểu thức `ActiveWithHighestRole(Dep, …)` trong `QuotaApproverRouting.cs:181-198`.
- **Tiền tố audit:** `"[Tạm quản lý] "` ở đầu `AuditLog.Details`.
- **Chuỗi lỗi** (đặt ở `src/CleanArchCqrs.Application/Features/Departments/DepartmentAuthorityMessages.cs`):
  - `NotVacant = "Phòng ban đang có Trưởng phòng, Quản trị viên tổ chức không có quyền thao tác."`
  - `HeldReadOnly = "Tệp của Trưởng phòng cũ chỉ được xem và tải."`
  - `NoPerUserQuota = "Quản trị viên tổ chức không được xem dung lượng của từng nhân viên."`

## Review Focus

1. **Phòng khuyết ở tenant khác:** Tenant Admin tenant A gọi API tạm quản lý với `departmentId` của tenant B thì bị từ chối, kể cả khi phòng đó đang khuyết. Test ở Task 1.
2. **Người được mời chưa kích hoạt** (`IsActive = false`, có role DepartmentAdmin): phòng vẫn là khuyết, Tenant Admin vẫn có quyền. Test ở Task 1.
3. **User vừa là TenantAdmin vừa có role DepartmentAdmin** với `DepartmentId = D`: không được tính là TP của D. Test ở Task 1.
4. **Lịch sử quota khi phòng chuyển từ khuyết sang có TP:** các dòng của nhân viên biến mất khỏi kết quả của Tenant Admin ngay lập tức. Test ở Task 4.
5. **Tải file của TP cũ đang giữ lại sau khi đã bổ nhiệm TP mới:** sau khi bổ nhiệm, file đã sang drive TP mới, nên Tenant Admin bị từ chối. Test ở Task 2.

---

### Task 1: `IDepartmentAuthority`

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/Departments/Services/IDepartmentAuthority.cs`, `DepartmentAuthority.cs`, `DepartmentAuthorityMessages.cs` (đăng ký DI cạnh `IQuotaApproverRouting`).
- Modify: `src/CleanArchCqrs.Application/Features/Quota/Services/QuotaApproverRouting.cs`: biểu thức "phòng có TP đang hoạt động" lấy từ một hàm static dùng chung với `DepartmentAuthority`, để hai nơi không lệch nhau.
- Test: `tests/CleanArchCqrs.Tests/Departments/DepartmentAuthorityTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public enum DepartmentActingRole { None, Lead, InterimTenantAdmin, SystemAdmin }
  public interface IDepartmentAuthority
  {
      Task<bool> IsVacantAsync(Guid departmentId, CancellationToken ct);
      Task<DepartmentActingRole> GetActingRoleAsync(Guid userId, Guid departmentId, CancellationToken ct);
      /// Ném DriveAccessDeniedException(DepartmentAuthorityMessages.NotVacant) nếu không phải Lead/InterimTenantAdmin/SystemAdmin.
      Task<DepartmentActingRole> EnsureCanActAsLeadAsync(Guid departmentId, CancellationToken ct);   // dùng ICurrentUserService.UserId
      /// Ghi AuditLog với tiền tố "[Tạm quản lý] " khi role == InterimTenantAdmin; không làm gì với role khác. Không SaveChanges.
      void AddInterimAuditIfNeeded(DepartmentActingRole role, Guid departmentId, string action, string entityName, Guid? entityId, string details);
      Task<IReadOnlyList<Guid>> GetInterimDepartmentIdsAsync(Guid tenantAdminUserId, CancellationToken ct);
  }
  public static class DepartmentLeadPredicates
  {
      public static Expression<Func<User, bool>> IsActiveLeadOf(Guid departmentId);
  }
  ```
- Quy tắc của `GetActingRoleAsync`:
  - `Lead`: user active, role cao nhất (`QuotaAccountRoles.Resolve`) là DepartmentAdmin, và `DepartmentId == D`;
  - `InterimTenantAdmin`: user active, role cao nhất TenantAdmin, `user.TenantId == department.TenantId`, và D khuyết;
  - `SystemAdmin`: role cao nhất SystemAdmin;
  - còn lại `None`.

- [ ] **Step 1: Test RED.**
  - `Vacant_WhenNoActiveLead`.
  - `Vacant_WhenOnlyInvitedInactiveLead`.
  - `NotVacant_WhenActiveLead`.
  - `TenantAdminWithDeptAdminRole_NotCountedAsLead`.
  - `ActingRole_TenantAdminSameTenantVacant_IsInterim`.
  - `ActingRole_TenantAdminOtherTenantVacant_IsNone`.
  - `ActingRole_TenantAdminNotVacant_IsNone`.
  - `AddInterimAudit_PrefixesDetails`.
  - `GetInterimDepartmentIds_ReturnsOnlyVacantOfOwnTenant`.
- [ ] **Step 2:** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~DepartmentAuthorityTests"`. Expected: FAIL.
- [ ] **Step 3:** Cài đặt. Sau đó đổi `QuotaApproverRouting` sang dùng `DepartmentLeadPredicates.IsActiveLeadOf`.
- [ ] **Step 4:** Chạy lại Step 2, rồi `--filter "FullyQualifiedName~QuotaApprover"`. Expected: PASS hết.
- [ ] **Step 5: Commit** `feat(dept): xác định vai trò tạm quản lý của Tenant Admin`.

---

### Task 2: Drive và file trong lúc tạm quản lý

**Files:**
- Modify: `src/CleanArchCqrs.Application/Features/Drive/Services/DriveAccessService.cs`. Nhánh `DepartmentShared` của `ResolveAsync`, `ResolveForReadAsync` và `EnsureCanManageAsync` chấp nhận `InterimTenantAdmin` qua `IDepartmentAuthority`. Nhánh `Personal` giữ nguyên.
- Create: `src/CleanArchCqrs.Application/Features/Drive/Queries/GetHeldLeadDriveChildren/` (query, handler). Tách phần dựng danh sách của `GetDriveChildrenQueryHandler` ra `DriveChildrenReader` dùng chung (cùng thư mục `Drive/Services`).
- Modify: `src/CleanArchCqrs.Infrastructure/Security/FileAclQuery.cs`. Mở rộng helper của plan 1:
  - file `DepartmentShared` của phòng mà actor là `InterimTenantAdmin`: grant `CanRead/CanWrite/CanDelete = true`, `CanShare = false`;
  - file `Personal` có `DriveOwnerId == Department.VacantLeadUserId` của một phòng mà actor là `InterimTenantAdmin`: grant chỉ `CanRead`.

  Danh sách phòng lấy bằng `GetInterimDepartmentIdsAsync`. Thêm nhánh tương ứng vào `ReadScopeAsync`.
- Modify: các handler sửa Kho chung đang dùng `EnsureCanManageAsync` (danh sách ở plan 1 Task 8): gọi `AddInterimAuditIfNeeded` sau khi thành công, với role trả về từ `EnsureCanActAsLeadAsync(drive.OwnerId)` khi `drive.Kind == DepartmentShared`.
- Modify: `src/CleanArchCqrs.API/Controllers/Tenant/DepartmentsController.cs`: `[HttpGet("{departmentId:guid}/held-lead-drive")]` với query `folderId?`, `[Authorize(Policy = "department.read")]`.
- Test: `tests/CleanArchCqrs.Tests/Departments/InterimDriveAccessTests.cs`, mở rộng `tests/CleanArchCqrs.Tests/Security/FileAclQueryTests.cs`

**Interfaces:**
- Consumes: Task 1.
- Produces:
  - `public sealed record GetHeldLeadDriveChildrenQuery(Guid DepartmentId, Guid? FolderId) : IRequest<Result<DriveChildrenDto>>;`. Kết quả luôn `IsReadOnly = true`. Lỗi `NotVacant` nếu người gọi không phải `InterimTenantAdmin`. Phòng không có `VacantLeadUserId` thì trả danh sách rỗng.
  - `DriveChildrenReader.ReadAsync(DriveRef drive, Guid? folderId, CancellationToken ct) : Task<Result<DriveChildrenDto>>`.

- [ ] **Step 1: Test RED.**
  - `Interim_ResolveShared_Allowed`.
  - `Interim_EnsureCanManageShared_Allowed`.
  - `NotVacant_TenantAdminShared_Denied`.
  - `Interim_HeldLeadDrive_ListsFiles_ReadOnly`.
  - `Interim_HeldLeadFile_ReadAllowed_DeleteAndUpdateDenied` (qua `FileAccessService.CheckAsync`).
  - `Interim_SharedFile_DeleteAllowed`.
  - `AfterAssign_HeldLeadDrive_Denied`: seed sau bổ nhiệm, `VacantLeadUserId = null` và có TP active.
  - `Interim_RenameSharedFolder_WritesPrefixedAudit`.
  - `TenantAdmin_PersonalDriveOfEmployee_AlwaysDenied`.
- [ ] **Step 2:** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~InterimDriveAccessTests|FullyQualifiedName~FileAclQueryTests"`. Expected: FAIL.
- [ ] **Step 3:** Cài đặt.
- [ ] **Step 4:** Chạy lại Step 2, rồi `--filter "FullyQualifiedName~Drive|FullyQualifiedName~Security|FullyQualifiedName~Files"`. Expected: PASS hết.
- [ ] **Step 5: Commit** `feat(interim): Tenant Admin quản lý Kho chung và xem tệp TP cũ khi phòng khuyết`.

---

### Task 3: Nhân viên và quota trong lúc tạm quản lý

**Files (thay kiểm tra role bằng `EnsureCanActAsLeadAsync(departmentId)`, ghi audit tạm quản lý):**
- `DepartmentAdmin/Queries/GetDepartmentUsersStorageQuota/GetDepartmentUsersStorageQuotaQueryHandler.cs`: TenantAdmin **chỉ** khi khuyết. Hiện handler cho TenantAdmin mọi phòng.
- `DepartmentAdmin/Commands/AllocateUserStorageQuota/AllocateUserStorageQuotaCommandHandler.cs`: như trên.
- `DepartmentAdmin/Commands/AllocateDepartmentSharedQuota/AllocateDepartmentSharedQuotaCommand.cs`: thêm `InterimTenantAdmin`.
- `DepartmentAdmin/Queries/GetDepartmentSharedQuota`, `DepartmentAdmin/Queries/GetDepartmentFiles`, `GetDepartmentQuotaBreakdown` (plan 1 Task 10): thêm `InterimTenantAdmin`.
- `DepartmentAdmin/Commands/CreateEmployee/CreateEmployeeCommandHandler.cs` và `UserLifecycle/Commands/OffboardEmployee/OffboardEmployeeCommandHandler.cs`: TenantAdmin **vẫn** được như hiện tại (spec 3.2 "các thao tác như hiện tại"). Chỉ thêm audit tạm quản lý khi phòng khuyết.
- Test: `tests/CleanArchCqrs.Tests/Departments/InterimEmployeeAndQuotaTests.cs`

**Interfaces:** Consumes Task 1. Không có interface mới.

- [ ] **Step 1: Test RED.** Với phòng khuyết và Tenant Admin cùng tenant:
  - `Interim_GetUsersQuota_Allowed`.
  - `Interim_AllocateUserQuota_Allowed_WritesPrefixedAudit`.
  - `Interim_AllocateSharedQuota_Allowed`.
  - `Interim_Breakdown_Allowed`.

  Với phòng có TP:
  - `NotVacant_TenantAdmin_GetUsersQuota_Denied`.
  - `NotVacant_TenantAdmin_AllocateUserQuota_Denied`.
  - `NotVacant_TenantAdmin_Breakdown_Denied`.

  Lỗi trả về là `DepartmentAuthorityMessages.NotVacant`.
- [ ] **Step 2:** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~InterimEmployeeAndQuotaTests"`. Expected: FAIL.
- [ ] **Step 3:** Cài đặt.
- [ ] **Step 4:** Chạy lại Step 2, rồi `--filter "FullyQualifiedName~DepartmentAdmin|FullyQualifiedName~Quota"`. Expected: PASS. Test cũ nào đang khẳng định "TenantAdmin cấp quota nhân viên phòng có TP" thì sửa theo spec, và ghi tên test vào commit message.
- [ ] **Step 5: Commit** `feat(interim): Tenant Admin quản lý nhân viên và quota khi phòng khuyết`.

---

### Task 4: Ẩn dung lượng từng nhân viên với Tenant Admin lúc bình thường

**Files:**
- Modify: `src/CleanArchCqrs.Application/Features/Quota/Queries/GetQuotaHistory/GetQuotaHistoryQueryHandler.cs` (nhánh `TenantAdmin`, khoảng dòng 71–84). Chỉ giữ dòng có `AccountId == caller`, hoặc account có role cao nhất DepartmentAdmin/TenantAdmin, hoặc account Employee thuộc phòng trong `GetInterimDepartmentIdsAsync(caller)`.
- Modify: `src/CleanArchCqrs.Application/Features/Quota/DTOs/PendingQuotaRequestDto.cs`: `CurrentQuotaBytes` đổi thành `long?`.
- Modify: `src/CleanArchCqrs.Application/Features/Quota/Queries/GetPendingQuotaRequestsForApprover/*Handler.cs`: khi viewer là TenantAdmin, requester là Employee, và phòng của requester **không** khuyết (yêu cầu đã leo thang), thì `CurrentQuotaBytes = null`. Các trường còn lại giữ nguyên, `RequestedAdditionalBytes` vẫn trả về.
- Rà bằng `grep -rn "QuotaBytes\|UsedBytes" src/CleanArchCqrs.Application/Features --include=*Dto.cs` mọi DTO trả cho TenantAdmin có con số theo user. Ghi kết quả rà vào commit message. Với mỗi DTO có, áp cùng quy tắc.
- Test: `tests/CleanArchCqrs.Tests/Departments/TenantAdminPerUserQuotaHiddenTests.cs`

- [ ] **Step 1: Test RED.**
  - `History_TenantAdmin_NotVacant_ExcludesEmployeeRows`.
  - `History_TenantAdmin_Vacant_IncludesThatDeptEmployees`.
  - `History_TenantAdmin_AfterLeadAssigned_ExcludesAgain`.
  - `Pending_Escalated_TenantAdmin_HidesCurrentQuota_KeepsRequested`: `CurrentQuotaBytes == null`, `RequestedAdditionalBytes` đúng.
  - `Pending_Vacant_TenantAdmin_ShowsCurrentQuota`.
- [ ] **Step 2:** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~TenantAdminPerUserQuotaHiddenTests"`. Expected: FAIL.
- [ ] **Step 3:** Cài đặt. Sửa nơi dùng `CurrentQuotaBytes` theo lỗi biên dịch.
- [ ] **Step 4:** Chạy lại Step 2, rồi `--filter "FullyQualifiedName~Quota"`. Expected: PASS.
- [ ] **Step 5: Commit** `feat(privacy): Tenant Admin không thấy dung lượng từng nhân viên`.

---

### Task 5: Báo cáo và chi tiết phòng ban

**Files:**
- Modify: `src/CleanArchCqrs.Application/Features/TenantAdmin/DTOs/DepartmentDto.cs` và handler `GetDepartments`:
  - thêm `public bool IsVacant { get; set; }`;
  - `StorageUsedBytes` = Σ `UsedBytes` các `QuotaAllocation` `OwnerKind.Department` của phòng (không đọc `Department.UsedBytes`).
- Create: `src/CleanArchCqrs.Application/Features/TenantAdmin/Queries/GetDepartmentDetail/` (query, handler, DTO).
- Modify: `src/CleanArchCqrs.API/Controllers/Tenant/DepartmentsController.cs`: `[HttpGet("{departmentId:guid}")]`, `[Authorize(Policy = "department.read")]`. Kiểm `tenantId` route khớp tenant người gọi.
- Test: `tests/CleanArchCqrs.Tests/TenantAdmin/DepartmentDetailQueryTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public sealed record GetDepartmentDetailQuery(Guid TenantId, Guid DepartmentId) : IRequest<Result<DepartmentDetailDto>>;
  public sealed record DepartmentMemberDto(Guid Id, string FullName, string Email, string? PhoneNumber, bool IsActive);
  public sealed record DepartmentDetailDto(
      Guid Id, string Name, string Code, string? Description,
      long QuotaBytes, long UsedBytes, bool IsVacant,
      DepartmentMemberDto? Lead,              // TP active, hoặc TP mời chưa kích hoạt (IsActive=false); null nếu không có
      IReadOnlyList<DepartmentMemberDto> Employees,
      bool HasHeldLeadFiles);                 // VacantLeadUserId != null
  ```
  **Không** có trường dung lượng theo người.

- [ ] **Step 1: Test RED.**
  - `Detail_ReturnsLeadAndEmployees_NoPerUserBytes`: dùng reflection, assert `DepartmentMemberDto` không có property nào tên chứa `Bytes`.
  - `Detail_InvitedLead_ShownInactive`.
  - `Detail_OtherTenant_Fails`.
  - `GetDepartments_UsedBytesFromAllocations_AndIsVacant`.
- [ ] **Step 2:** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~DepartmentDetailQueryTests"`. Expected: FAIL.
- [ ] **Step 3:** Cài đặt.
- [ ] **Step 4:** Chạy lại Step 2. Expected: PASS.
- [ ] **Step 5: Commit** `feat(tenant): báo cáo dung lượng và trang chi tiết phòng ban`.

---

### Task 6: Kiểm chứng

- [ ] **Step 1:** `dotnet build dotnet-clean-architecture-cqrs-starter.sln`. Expected: 0 lỗi.
- [ ] **Step 2:** `dotnet test tests/CleanArchCqrs.Tests`. So với số liệu lưu ở cuối plan 1: không có test mới đỏ.
- [ ] **Step 3:** Đối chiếu từng gạch đầu dòng ở spec mục 8 với test tương ứng. Báo mục nào chưa có test.

---

## Hợp đồng API cho frontend

| Method | Path | Kết quả |
|---|---|---|
| GET | `api/tenant/{tenantId}/departments` | `DepartmentDto[]`, thêm `isVacant`; `storageUsedBytes` tính lại |
| GET | `api/tenant/{tenantId}/departments/{departmentId}` | `Result<DepartmentDetailDto>` |
| GET | `api/tenant/{tenantId}/departments/{departmentId}/held-lead-drive?folderId=` | `Result<DriveChildrenDto>` (`isReadOnly` luôn `true`) |
| GET | `api/drive/children?drive=shared&departmentId=` | Tenant Admin dùng được khi phòng khuyết, `isReadOnly == false` |
| Các API phòng ban hiện có (`api/department/{id}/quota/...`, `api/department/{id}/employees`) | | Tenant Admin dùng được khi phòng khuyết; ngoài lúc đó trả lỗi `NotVacant` (trừ tạo và offboard nhân viên, giữ như cũ) |
| GET | danh sách chờ duyệt quota | `currentQuotaBytes` có thể `null` |
