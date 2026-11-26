# Backend: Chia sẻ file cá nhân vào Kho chung, đổi phòng cho nhân viên — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:**
- Chủ file liên kết một file cá nhân vào một thư mục Kho chung. File hiện ở cả hai nơi, người trong phòng chỉ đọc, quota không đổi.
- Liên kết tự gỡ khi file hoặc thư mục bị xoá.
- Khi chủ file nghỉ việc hoặc đổi phòng, file liên kết được chuyển thật vào đúng chỗ trong Kho chung.
- Tenant Admin đổi phòng được cho nhân viên.

**Architecture:**
- Bảng `DepartmentSharedLinks` lưu liên kết, file **không** đổi drive.
- Danh sách Kho chung trộn thêm file liên kết. Quyền đọc đi qua helper đọc Kho chung trong `FileAclQuery` (plan 1).
- Hai service dùng chung:
  - `IDepartmentSharedLinkCleaner`: gỡ liên kết;
  - `IDepartmentSharedLinkMaterializer`: biến liên kết thành file thật của Kho chung, kèm quota.
- Đổi phòng là `IEmployeeDepartmentTransferService`, dùng lại engine bàn giao.

**Tech Stack:** .NET 8, EF Core 8, MediatR 12, xUnit + Moq + FluentAssertions.

**Spec:** `docs/superpowers/specs/2026-11-01-share-to-department-shared-design.md` (gọi là **spec**).
**Phụ thuộc:** plan 1 (`2026-11-01-department-admin-handover-backend.md`) đã xong. Dùng:
- `IQuotaAllocationService.MoveFileQuotaAsync`;
- `IHandoverLockGuard`;
- `IHandoverPhysicalRelocator`;
- `IDataHandoverEngine` (`TransferUserAssetsAsync`, `TransferSharedFilesToDepartmentAsync`);
- helper đọc Kho chung trong `FileAclQuery`;
- `DriveChildrenDto`.

Có thể làm trước hoặc sau plan Spec 2. Quyền "TP hoặc Tenant Admin tạm quản lý" luôn kiểm bằng `IDriveAccessService.EnsureCanManageAsync(DriveKind.DepartmentShared, departmentId)`. Sau khi Spec 2 xong, hàm này tự cho thêm Tenant Admin tạm quản lý.
**Plan frontend đi kèm:** `2026-11-01-share-to-department-shared-frontend.md`.

## Global Constraints

- Giống plan 1: kiến trúc, tiếng Việt, không thêm NuGet, cách commit, lệnh build và test. Commit message kết thúc bằng `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- **Chuỗi lỗi** (đặt ở `src/CleanArchCqrs.Application/Features/Drive/SharedLinkMessages.cs`):
  - `AlreadyShared = "Tệp này đã được chia sẻ vào Kho chung."`
  - `NotOwner = "Chỉ chủ sở hữu mới chia sẻ được tệp này vào Kho chung."`
  - `InvalidTarget = "Thư mục đích không thuộc Kho chung của phòng bạn."`
  - `NotShared = "Tệp này chưa được chia sẻ vào Kho chung."`
  - `CannotUnshare = "Bạn không có quyền gỡ tệp này khỏi Kho chung."`
  - `TransferLeadNotAllowed = "Không thể đổi phòng cho Trưởng phòng. Hãy cho nghỉ việc hoặc bổ nhiệm người khác trước."`
  - `TransferSameDepartment = "Nhân viên đã thuộc phòng ban này."`
- **Tên cột và bảng:** `DepartmentSharedLink { Id, TenantId, DepartmentId, FileEntryId (unique), TargetFolderId (Guid?, null = gốc), SharedByUserId, CreatedAt }`.

## Review Focus

1. **File liên kết bị khôi phục từ thùng rác** thì không quay lại Kho chung, vì liên kết đã bị xoá hẳn lúc vào thùng rác. Test ở Task 4.
2. **Thư mục đích bị đổi tên hoặc di chuyển trong Kho chung:** file liên kết vẫn đi theo thư mục, không mất. Test ở Task 3.
3. **TP gỡ liên kết của chính file mình** thì đi nhánh chủ file, không lỗi. Test ở Task 2.
4. **Nhân viên đổi phòng mà không có file nào:** vẫn thành công, thư mục mới được tạo dưới phòng mới. Test ở Task 6.
5. **Liên kết tới thư mục đã bị xoá mà cleaner bỏ sót** (dữ liệu cũ): danh sách Kho chung không hiện file đó, nhờ truy vấn luôn lọc `!file.IsDeleted` và thư mục đích còn tồn tại. Test ở Task 3.

---

### Task 1: Thực thể và migration

**Files:**
- Create: `src/CleanArchCqrs.Domain/Entities/DepartmentSharedLink.cs` (kế thừa `BaseEntity` như các entity khác).
- Create: `src/CleanArchCqrs.Infrastructure/Persistence/Configurations/DepartmentSharedLinkConfiguration.cs`:
  - unique index `FileEntryId`;
  - index `(DepartmentId, TargetFolderId)`;
  - FK tới `FileEntries` cascade delete.
- Modify: `IApplicationDbContext` và `AppDbContext`: thêm `DbSet<DepartmentSharedLink> DepartmentSharedLinks`.
- Create: migration `AddDepartmentSharedLinks`.
- Test: `tests/CleanArchCqrs.Tests/Drive/DriveSchemaModelTests.cs` thêm `DepartmentSharedLink_FileEntryId_IsUnique`.

- [ ] **Step 1:** Test RED. **Step 2:** chạy `--filter "FullyQualifiedName~DriveSchemaModelTests"`, Expected: FAIL. **Step 3:** cài đặt và tạo migration. **Step 4:** chạy lại, Expected: PASS. **Step 5: Commit** `feat(drive): bảng liên kết tệp vào Kho chung`.

---

### Task 2: Lệnh chia sẻ và gỡ

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/Drive/Commands/ShareToDepartmentShared/` (command, handler).
- Create: `src/CleanArchCqrs.Application/Features/Drive/Commands/UnshareFromDepartmentShared/` (command, handler).
- Modify: `src/CleanArchCqrs.API/Controllers/FilesController.cs`:
  - `[HttpPost("{id:guid}/department-share")]`, body `{ targetFolderId?: Guid }`;
  - `[HttpDelete("{id:guid}/department-share")]`.
- Test: `tests/CleanArchCqrs.Tests/Drive/DepartmentSharedLinkCommandTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record ShareToDepartmentSharedCommand(Guid FileId, Guid? TargetFolderId) : IRequest<Result<DepartmentSharedLinkDto>>;`
  - `public sealed record UnshareFromDepartmentSharedCommand(Guid FileId) : IRequest<Result>;`
  - `public sealed record DepartmentSharedLinkDto(Guid FileId, Guid DepartmentId, Guid? TargetFolderId);`
- **Kiểm tra khi chia sẻ:**
  - file tồn tại, `!IsDeleted`, `DriveKind.Personal`, `DriveOwnerId == caller` (nếu không thì `NotOwner`);
  - `IHandoverLockGuard.EnsureNotLockedAsync(file.FolderId)`;
  - caller có `DepartmentId`;
  - `TargetFolderId` null, hoặc là folder `DriveKind.DepartmentShared`, `DriveOwnerId == caller.DepartmentId`, `!IsDeleted` (nếu không thì `InvalidTarget`);
  - chưa có liên kết (nếu có thì `AlreadyShared`).

  Ghi `AuditLog` `Action = "SHARE_TO_DEPARTMENT_SHARED"`.
- **Gỡ:** cho phép khi caller là chủ file, **hoặc** `EnsureCanManageAsync(DepartmentShared, link.DepartmentId)` không ném lỗi. Nếu không thì `CannotUnshare`. Ghi `AuditLog` `"UNSHARE_FROM_DEPARTMENT_SHARED"`.

- [ ] **Step 1: Test RED.**
  - `Share_ToRoot_CreatesLink_QuotaUnchanged`: `UserStorageQuota` và `SharedQuotaBytes`/`SharedUsedBytes` giữ nguyên.
  - `Share_ToFolder_CreatesLink`.
  - `Share_Twice_Fails_AlreadyShared`.
  - `Share_OtherUsersFile_Fails_NotOwner`.
  - `Share_TargetInOtherDepartment_Fails_InvalidTarget`.
  - `Share_TrashedFile_Fails`.
  - `Share_FileInPendingHandover_Fails_Locked`.
  - `Unshare_ByOwner_RemovesLink_FileStays`.
  - `Unshare_ByLead_RemovesLink_FileStays`.
  - `Unshare_ByLeadOnOwnFile_Works`.
  - `Unshare_ByOtherEmployee_Fails_CannotUnshare`.
- [ ] **Step 2:** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~DepartmentSharedLinkCommandTests"`. Expected: FAIL.
- [ ] **Step 3:** Cài đặt.
- [ ] **Step 4:** Chạy lại Step 2. Expected: PASS.
- [ ] **Step 5: Commit** `feat(drive): chia sẻ và gỡ tệp khỏi Kho chung`.

---

### Task 3: Hiển thị trong Kho chung và "Tài liệu của tôi", quyền đọc

**Files:**
- Modify: `src/CleanArchCqrs.Application/Features/Drive/DTOs/FolderDto.cs`: `DriveFileDto` thêm `init` properties:
  - `string? AuthorName`;
  - `bool IsSharedLink` (file đang hiện ở Kho chung qua liên kết);
  - `bool IsSharedToDepartment` (file cá nhân đang có liên kết, dùng trong "Tài liệu của tôi").
- Modify: `DriveChildrenReader` (plan Spec 2 Task 2; nếu chưa có thì `GetDriveChildrenQueryHandler`):
  - drive `DepartmentShared`: trộn thêm file có liên kết `DepartmentId == drive.OwnerId && TargetFolderId == folderId` mà file `!IsDeleted` và thư mục đích (nếu có) `!IsDeleted`. Gán `IsSharedLink = true`;
  - mọi file trong Kho chung có `AuthorName` = họ tên `OwnerId`;
  - drive `Personal`: gán `IsSharedToDepartment`.
- Modify: `src/CleanArchCqrs.Application/Features/DepartmentAdmin/Queries/GetDepartmentFiles/*Handler.cs`: cùng quy tắc trộn.
- Modify: `src/CleanArchCqrs.Infrastructure/Security/FileAclQuery.cs`: helper đọc Kho chung thêm điều kiện "file có liên kết tới phòng D". Áp cho actor có `DepartmentId == D` (Employee hoặc DepartmentAdmin), hoặc actor là Tenant Admin tạm quản lý D nếu Spec 2 đã có. Grant chỉ `CanRead`. Áp cho cả `ReadScopeAsync`.
- Test: `tests/CleanArchCqrs.Tests/Drive/DepartmentSharedLinkReadTests.cs`, `tests/CleanArchCqrs.Tests/Security/FileAclQueryTests.cs`

- [ ] **Step 1: Test RED.**
  - `SharedListing_IncludesLinkedFile_WithAuthor`.
  - `SharedListing_LinkedFileInRenamedOrMovedFolder_StillShown`.
  - `SharedListing_LinkToDeletedFolder_Hidden`.
  - `PersonalListing_FlagsSharedToDepartment`.
  - `Acl_SameDepartmentEmployee_CanReadLinkedFile_CannotDelete`.
  - `Acl_OtherDepartment_CannotReadLinkedFile`.
  - `Acl_TenantAdminNotInterim_CannotRead`.
- [ ] **Step 2:** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~DepartmentSharedLinkReadTests|FullyQualifiedName~FileAclQueryTests"`. Expected: FAIL.
- [ ] **Step 3:** Cài đặt.
- [ ] **Step 4:** Chạy lại Step 2, rồi `--filter "FullyQualifiedName~Drive|FullyQualifiedName~Security"`. Expected: PASS.
- [ ] **Step 5: Commit** `feat(drive): hiển thị và quyền đọc tệp liên kết trong Kho chung`.

---

### Task 4: Tự gỡ liên kết

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/Drive/Services/IDepartmentSharedLinkCleaner.cs`, `DepartmentSharedLinkCleaner.cs` (đăng ký DI).
- Modify (gọi cleaner trong cùng đơn vị lưu với thao tác xoá):
  - `FileMutationService.ChangeLifecycleAsync`: khi file vào thùng rác hoặc bị xoá hẳn;
  - `PermanentDeleteFile`;
  - `TrashFolder` và `PurgeFolder`: folder Personal thì gỡ cho các file trong cây; folder DepartmentShared thì gỡ các liên kết có đích trong cây;
  - `EmptyTrash`.
- Test: `tests/CleanArchCqrs.Tests/Drive/DepartmentSharedLinkCleanupTests.cs`

**Interfaces:**
- Produces:
  - `Task<int> RemoveForFilesAsync(IReadOnlyCollection<Guid> fileIds, CancellationToken ct);`
  - `Task<int> RemoveForSharedFolderTreeAsync(Guid folderId, CancellationToken ct);`

  Cả hai không gọi `SaveChanges`.

- [ ] **Step 1: Test RED.**
  - `TrashFile_RemovesLink`.
  - `RestoreFile_DoesNotRecreateLink`.
  - `TrashPersonalFolder_RemovesLinksOfFilesInside`.
  - `TrashSharedFolder_RemovesLinksTargetingSubtree_FilesUntouched`.
  - `PermanentDelete_RemovesLink`.
- [ ] **Step 2:** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~DepartmentSharedLinkCleanupTests"`. Expected: FAIL.
- [ ] **Step 3:** Cài đặt.
- [ ] **Step 4:** Chạy lại Step 2, rồi `--filter "FullyQualifiedName~Drive|FullyQualifiedName~Files"`. Expected: PASS.
- [ ] **Step 5: Commit** `feat(drive): tự gỡ liên kết Kho chung khi xoá tệp hoặc thư mục`.

---

### Task 5: Chuyển thật file liên kết khi chủ nghỉ việc (nhân viên và TP)

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/Drive/Services/IDepartmentSharedLinkMaterializer.cs`, `DepartmentSharedLinkMaterializer.cs`.
- Modify: `src/CleanArchCqrs.Application/Features/UserLifecycle/Commands/OffboardEmployee/OffboardEmployeeCommandHandler.cs`:
  - gọi `MaterializeAsync(employee.Id)` **trước** BƯỚC 2 (`TransferOwnerAsync`);
  - sau commit, gọi `IHandoverPhysicalRelocator.RelocateAsync` với `SharedFileIds = result.FileIds` và các danh sách khác rỗng, `DeleteOldAdminRoot: false`.
- Modify: `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/OffboardDepartmentAdmin/OffboardDepartmentAdminCommandHandler.cs`:
  - gọi `MaterializeAsync(oldAdmin.Id)` **trước** `TransferSharedFilesToDepartmentAsync` (plan 1 Task 5 bước 1);
  - cộng `result.FileIds` vào `SharedFileIds` của relocator;
  - cộng `result.Bytes` vào `QuotaToSharedBytes`.
- Test: `tests/CleanArchCqrs.Tests/Drive/DepartmentSharedLinkMaterializerTests.cs`, thêm test vào `OffboardEmployeeCommandHandlerTests` và `OffboardDepartmentAdminHandoverTests`.

**Interfaces:**
- Produces: `Task<LinkMaterializeResult> MaterializeAsync(Guid ownerUserId, CancellationToken ct);` với `public sealed record LinkMaterializeResult(IReadOnlyList<Guid> FileIds, long Bytes);`.

  Hàm làm các việc sau, không `SaveChanges`:
  - với mỗi liên kết của các file `DriveOwnerId == ownerUserId`: file thành `DriveKind.DepartmentShared`, `DriveOwnerId = link.DepartmentId`, `OwningDepartmentId = link.DepartmentId`, `FolderId = link.TargetFolderId`, `AuthorizationVersion++`;
  - gọi `MoveFileQuotaAsync(User, owner, DepartmentShared, link.DepartmentId, fileIds)`;
  - xoá liên kết.
- Consumes: plan 1 Task 1, Task 4.

- [ ] **Step 1: Test RED.**
  - `Materialize_MovesFileToTargetFolder_MovesQuota_RemovesLink`: file 1GB, sau khi chạy `UserStorageQuota` của chủ −1GB (cấp và đã dùng), Kho chung +1GB.
  - `OffboardEmployee_LinkedFile_EndsInTargetFolder_NotInHandoverFolder`.
  - `OffboardDeptAdmin_LinkedFile_EndsInTargetFolder_NotInChiaSeTu`.
  - `Offboard_TotalDepartmentQuotaUnchanged`.
- [ ] **Step 2:** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~DepartmentSharedLinkMaterializerTests|FullyQualifiedName~OffboardEmployee|FullyQualifiedName~OffboardDepartmentAdmin"`. Expected: các test mới FAIL.
- [ ] **Step 3:** Cài đặt.
- [ ] **Step 4:** Chạy lại Step 2. Expected: PASS hết.
- [ ] **Step 5: Commit** `feat(handover): chuyển thật tệp liên kết vào Kho chung khi chủ nghỉ việc`.

---

### Task 6: Đổi phòng cho nhân viên

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/UserLifecycle/Services/IEmployeeDepartmentTransferService.cs`, `EmployeeDepartmentTransferService.cs`.
- Create: `src/CleanArchCqrs.Application/Features/UserLifecycle/Commands/TransferEmployeeDepartment/` (command, handler, validator).
- Modify: `src/CleanArchCqrs.API/Controllers/Tenant/TenantUsersController.cs`: `[HttpPost("{userId:guid}/transfer-department")]` (theo route hiện có của controller), body `{ targetDepartmentId }`, `[Authorize(Policy = "user.manage")]`.
- Modify: `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/AssignUserRoles/AssignUserRolesCommandHandler.cs` (khoảng dòng 103–106). Khi `DepartmentId` đổi, user đang có phòng, tenant không đổi:
  - nếu vai trò cao nhất là Employee thì gọi `TransferAsync` trước khi đổi role;
  - nếu là DepartmentAdmin thì trả `TransferLeadNotAllowed`.
- Modify: plan 1 `HandoverRelocationRequest` thêm `DriveKind? HandoverDriveKind = null, Guid? HandoverDriveOwnerId = null`. Khi null thì giữ hành vi cũ (Personal của `NewAdminId`).
- Test: `tests/CleanArchCqrs.Tests/UserLifecycle/EmployeeDepartmentTransferTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public sealed record EmployeeDepartmentTransferResult(Guid UserId, Guid FromDepartmentId, Guid ToDepartmentId,
      int TransferredFilesCount, long TransferredBytes, Guid? HandoverFolderId);
  Task<EmployeeDepartmentTransferResult> TransferAsync(Guid userId, Guid targetDepartmentId, CancellationToken ct);
  public sealed record TransferEmployeeDepartmentCommand(Guid TenantId, Guid UserId, Guid TargetDepartmentId)
      : IRequest<Result<EmployeeDepartmentTransferResult>>;
  ```
- **Service** (trong transaction do handler mở; không commit; trả kèm thông tin để handler làm bước sau commit):
  1. Kiểm tra: user active, vai trò cao nhất `Employee` (nếu không thì `TransferLeadNotAllowed`), phòng đích active và cùng tenant, khác phòng hiện tại (nếu trùng thì `TransferSameDepartment`).
  2. `MaterializeAsync(userId)`.
  3. `TransferUserAssetsAsync(DestinationDriveKind: DepartmentShared, DestinationDriveOwnerId: phòng cũ, OwningDepartmentId: phòng cũ)`, giống request của `OffboardEmployeeCommandHandler` BƯỚC 3.
  4. `TransferOwnerAsync(User, userId, DepartmentShared, phòng cũ)`.
  5. `CancelPendingForRequesterAsync(userId, PendingQuotaCancelReasons.DepartmentChanged, caller)`.
  6. `user.DepartmentId = target`, `UserStorageQuota.DepartmentId = target`, `AuthorizationVersion++`.
  7. `AuditLog` `"TRANSFER_EMPLOYEE_DEPARTMENT"` gồm phòng cũ, phòng mới, số file và byte.
- **Handler sau commit:**
  - `RelocateAsync`, đích là handover folder trong Kho chung phòng cũ (`HandoverDriveKind = DepartmentShared`, `HandoverDriveOwnerId` = phòng cũ), với `SharedFileIds` từ bước 2.
  - Nếu không có bước di chuyển nào lỗi: xoá thư mục `UserRoot` cũ trên provider và xoá bản ghi `ExternalFolder` `(UserRoot, userId)`. Phải xoá **trước** khi provisioning, vì `EnsureFolderAsync` trả bản ghi đã cache.
  - Gọi `IAccountFolderProvisioningService.ProvisionAsync(userId)` để tạo `TENANT-PHONGMOI-<id>` dưới phòng mới.
  - Nếu có bước lỗi: giữ thư mục cũ và bản ghi `ExternalFolder`, ghi log warning. Thư mục mới sẽ được tạo ở lần upload hoặc provisioning kế tiếp.

  Cách này khác mô tả "chuyển thư mục" của spec 2.5, nhưng cho đúng kết quả spec yêu cầu: thư mục rỗng nằm dưới cây phòng mới, đúng tên mới. Lý do: `IStorageService` không có hàm đổi tên.
- Quyền: TenantAdmin của `TenantId` hoặc SystemAdmin. Kiểm `user.TenantId == request.TenantId`.

- [ ] **Step 1: Test RED.**
  - `Transfer_MovesFilesToOldDeptShared_ZeroQuota_NewDepartment`:
    - file vào Kho chung phòng cũ;
    - `UserStorageQuota` = 0/0 và `DepartmentId` = phòng mới;
    - tổng quota phòng cũ không đổi.
  - `Transfer_LinkedFile_GoesToItsTargetFolder`.
  - `Transfer_CancelsPendingQuotaRequests`.
  - `Transfer_DeletesOldUserRootAndProvisionsNew_WhenMovesSucceed`: thứ tự xoá rồi mới `ProvisionAsync`, kiểm bằng `MockSequence`.
  - `Transfer_KeepsOldUserRoot_WhenMoveFails`.
  - `Transfer_NoFiles_Succeeds`.
  - `Transfer_DepartmentAdmin_Fails`.
  - `Transfer_SameDepartment_Fails`.
  - `Transfer_OtherTenant_Fails`.
  - `AssignUserRoles_DepartmentChange_RunsTransfer`.
- [ ] **Step 2:** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~EmployeeDepartmentTransferTests"`. Expected: FAIL.
- [ ] **Step 3:** Cài đặt.
- [ ] **Step 4:** Chạy lại Step 2, rồi `--filter "FullyQualifiedName~SystemAdmin|FullyQualifiedName~UserLifecycle"`. Expected: PASS.
- [ ] **Step 5: Commit** `feat(user): đổi phòng cho nhân viên kèm bàn giao tệp`.

---

### Task 7: Kiểm chứng

- [ ] **Step 1:** `dotnet build dotnet-clean-architecture-cqrs-starter.sln`. Expected: 0 lỗi.
- [ ] **Step 2:** `dotnet test tests/CleanArchCqrs.Tests`. Expected: không có test mới đỏ so với mốc trước plan này.
- [ ] **Step 3:** Đối chiếu từng mục ở spec mục 7 với test. Báo mục nào chưa có test.

---

## Hợp đồng API cho frontend

| Method | Path | Body | Kết quả |
|---|---|---|---|
| POST | `api/files/{id}/department-share` | `{ targetFolderId?: string }` | `Result<DepartmentSharedLinkDto>` |
| DELETE | `api/files/{id}/department-share` | — | `Result` |
| GET | `api/drive/children?drive=shared&departmentId=&folderId=` | — | file có thêm `authorName`, `isSharedLink` |
| GET | `api/drive/children?drive=personal&folderId=` | — | file có thêm `isSharedToDepartment` |
| POST | `api/tenant/{tenantId}/users/{userId}/transfer-department` | `{ targetDepartmentId }` | `Result<EmployeeDepartmentTransferResult>` |
