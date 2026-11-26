# Backend: Bàn giao Trưởng phòng — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Khi Trưởng phòng (TP) nghỉ việc:
- file cá nhân chưa chia sẻ vào `[Bàn giao]` trong "Tài liệu của tôi" của TP mới;
- file đã chia sẻ vào Kho chung, giữ đường dẫn thư mục cha;
- quota chia theo file;
- cây thư mục trên nhà cung cấp lưu trữ giữ nguyên.

Ngoài ra:
- TP mới xác nhận tiếp nhận bằng một nút;
- nhân viên xem và tải được Kho chung của phòng mình;
- công thức quota phòng luôn đúng;
- TP mới tạo được nhân viên.

**Architecture:**
- Phân loại và chuyển file nằm trong `DataHandoverEngine`. Engine có thêm hàm chuyển file đã chia sẻ, còn hàm cũ thì dùng với đích `Personal`.
- Quota đi qua `QuotaAllocationService`. Service có thêm hàm chuyển quota theo file, và sửa đồng bộ `UsedBytes` khi đích là `User`.
- Di chuyển file thật sau commit được gom vào service mới `HandoverPhysicalRelocator`. Cả offboard và bổ nhiệm đều dùng service này.
- Thư mục bàn giao chưa xác nhận đánh dấu bằng cột `Folder.IsPendingHandover`. Mọi lệnh sửa đi qua `IHandoverLockGuard`.

**Tech Stack:** .NET 8, ASP.NET Core, EF Core 8 + Pomelo MySQL, MediatR 12, xUnit + Moq + FluentAssertions (test dùng EF InMemory qua `TestDbContextFactory`).

**Spec:** `docs/superpowers/specs/2026-11-01-department-admin-handover-design.md` (gọi là **spec**). Plan chỉ ghi quyết định, spec giữ lý do.

**Plan frontend đi kèm:** `docs/superpowers/plans/2026-11-01-department-admin-handover-frontend.md`. Plan đó dùng hợp đồng API ở cuối tài liệu này.

**Plan làm sau:**
- `2026-11-01-tenant-admin-interim-backend.md` / `-frontend.md` (Spec 2)
- `2026-11-01-share-to-department-shared-backend.md` / `-frontend.md` (Spec 3)

Hai plan này dùng `ResolveForReadAsync`, `FileAclQuery` helper, `MoveFileQuotaAsync`, `HandoverPhysicalRelocator` và `IHandoverLockGuard` của plan này.

## Global Constraints

- Tuân thủ `CLAUDE.md`, `AGENTS.md`, `ARCHITECTURE.md`, `SECURITY.md`:
  - 4 tầng Clean Architecture;
  - use case qua MediatR;
  - interface tích hợp ở `Application/Common/Interfaces` hoặc `Application/Features/<X>/Services` theo mẫu có sẵn;
  - mọi chuỗi hiển thị bằng **tiếng Việt**.
- Không thêm NuGet package mới.
- **Branch:** đang ở `anhThanh_offbroard`, chỉ có file spec chưa commit. Tạo `feature/department-admin-handover` từ đó.
- **Commit:** `AGENTS.md` chỉ cho commit khi chủ dự án yêu cầu. Executor hỏi **một lần trước Task 1** xem có commit sau mỗi task không. Nếu không, bỏ các bước commit. Commit message kết thúc bằng `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- **Lệnh:**
  - build: `dotnet build dotnet-clean-architecture-cqrs-starter.sln`
  - test: `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~<Lớp>"`
  - migration: `dotnet ef migrations add <Tên> --project src/CleanArchCqrs.Infrastructure --startup-project src/CleanArchCqrs.API`
  - Luôn dùng `dotnet test <project>` (có build), không `--no-build`.
- **Tên thư mục** (định dạng ngày `yyyy-MM-dd`, giờ UTC):
  - `"[Bàn giao] {FullName} - {date}"`
  - `"[Chia sẻ từ] {FullName} - {date}"`
  - Nếu trùng tên ở cấp gốc thì dùng `FolderNameRules.NextFreeName`.
- **Chuỗi lỗi cố định** (khai báo ở `src/CleanArchCqrs.Application/Features/Drive/HandoverMessages.cs`, tạo trong Task 1, theo mẫu `Features/Quota/QuotaRequestMessages.cs`):
  - `Locked = "Thư mục bàn giao chưa được xác nhận tiếp nhận, chưa thể chỉnh sửa."`
  - `NotPending = "Thư mục này không phải thư mục bàn giao đang chờ xác nhận."`
  - `NotOwner = "Bạn không có quyền xác nhận thư mục bàn giao này."`
  - `QuotaInconsistent = "Dữ liệu hạn mức không nhất quán, không thể chuyển dung lượng theo tệp."`
- **"Đã chia sẻ"** áp cho file `!IsDeleted` trong drive cá nhân của TP cũ, khi có **ít nhất một** trong các điều kiện:
  - (a) `FileShare` còn hạn (`ExpiresAt == null || ExpiresAt > now`);
  - (b) `ResourceGrant` `ResourceKind.File`, `PrincipalKind.User`, còn hạn;
  - (c) một thư mục tổ tiên có `ResourceGrant` `ResourceKind.Folder` còn hạn.

  File đã vào thùng rác (`IsDeleted`) luôn thuộc nhóm còn lại.
- `ICurrentUserService`, `AuditLog` và cách mở transaction (`CreateExecutionStrategy` + `BeginTransactionAsync`) giữ đúng mẫu trong `OffboardDepartmentAdminCommandHandler`.

## Review Focus

1. **TP cũ không có file hoặc không có quota:** offboard và bổ nhiệm vẫn thành công, không ném lỗi chia cho rỗng hay thiếu phần quota. Test ở Task 5.
2. **File cũ không có `QuotaAllocationId`** (dữ liệu legacy) nằm trong nhóm đã chia sẻ: file vẫn sang Kho chung, quota chỉ chuyển phần có `QuotaAllocationId`, không ném lỗi. Test ở Task 1.
3. **Chia sẻ đã hết hạn** thì không tính là "đã chia sẻ". Test ở Task 3.
4. **Trùng tên khi xác nhận:** cấp gốc đã có thư mục `Báo cáo` thì thư mục bàn giao ra thành `Báo cáo (1)`. Test ở Task 7.
5. **Nhân viên phòng khác** gọi `GET api/drive/children?drive=shared&departmentId=<phòng khác>` thì bị từ chối. Nhân viên cùng phòng gọi lệnh sửa trong Kho chung cũng bị từ chối. Test ở Task 9.

---

### Task 1: Quota — đồng bộ `UsedBytes` khi chuyển sang `User`, chuyển quota theo file

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/Drive/HandoverMessages.cs` (4 hằng ở Global Constraints)
- Modify: `src/CleanArchCqrs.Application/Features/Quota/Allocation/IQuotaAllocationService.cs`
- Modify: `src/CleanArchCqrs.Application/Features/Quota/Allocation/QuotaAllocationService.cs` (`TransferOwnerAsync` khoảng dòng 119–197, `SyncAggregateAsync`)
- Test: `tests/CleanArchCqrs.Tests/Quota/Allocation/QuotaAllocationServiceTests.cs` (dùng `SeedFull`)

**Interfaces:**
- Produces: `Task<long> MoveFileQuotaAsync(QuotaOwnerKind fromKind, Guid fromId, QuotaOwnerKind toKind, Guid toId, IReadOnlyCollection<Guid> fileIds, CancellationToken ct)`. Hàm trả về số byte đã chuyển, không `SaveChanges`.
- Produces: `TransferOwnerAsync` (chữ ký giữ nguyên) nay cập nhật `UserStorageQuota.UsedBytes` của người nhận.

- [ ] **Step 1: Viết test RED**
  - `TransferOwner_UserToUser_SyncsReceiverUsedBytes`:
    - Seed Department 20GB, user A (TP cũ) có phần `User` Granted 5GB / Used 3GB, user B có Granted 2GB / Used 1GB, cùng provider và cùng root.
    - Gọi `TransferOwnerAsync(User, A, User, B)` rồi `SaveChanges`.
    - Assert `UserStorageQuotas[B].QuotaBytes == 7GB` và `UsedBytes == 4GB`; `UserStorageQuotas[A]` bằng `0/0`.
  - `MoveFileQuota_UserToShared_MovesGrantedAndUsed_RepointsFiles`:
    - A có Granted 5GB / Used 3GB, 2 file 0.5GB trỏ vào phần của A.
    - Gọi `MoveFileQuotaAsync(User, A, DepartmentShared, dept, [f1, f2])`.
    - Assert:
      - trả về `1GB`;
      - phần của A còn Granted 4GB / Used 2GB;
      - Kho chung Granted +1GB / Used +1GB;
      - `f1.QuotaAllocationId`, `f2.QuotaAllocationId` trỏ phần Kho chung;
      - `Department.SharedQuotaBytes` và `SharedUsedBytes` cùng +1GB;
      - `AllocatedToChildrenBytes` của phần cấp Department **không đổi**.
  - `MoveFileQuota_FileWithoutAllocation_IsSkipped`: một file `QuotaAllocationId = null` trong danh sách. Hàm trả về 0 cho file đó và không ném lỗi.
  - `MoveFileQuota_BytesExceedSourceUsed_Throws`: tổng size > `UsedBytes` của phần nguồn thì ném `BusinessRuleException` với `HandoverMessages.QuotaInconsistent`.
- [ ] **Step 2:** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~QuotaAllocationServiceTests"`. Expected: 4 test mới FAIL (hàm chưa có / `UsedBytes == 1GB`).
- [ ] **Step 3: Sửa `TransferOwnerAsync`.** Khi `toKind == User`, sau `SyncAggregateAsync`, gán `UserStorageQuota.UsedBytes = toRows.Sum(a => a.UsedBytes)`, giống nhánh `DepartmentShared` đang có.
- [ ] **Step 4: Cài `MoveFileQuotaAsync`.**
  - Load các file theo `fileIds` có `QuotaAllocationId`, nhóm theo phần nguồn.
  - Với mỗi phần nguồn `src` và tổng `b`:
    - nếu `b > src.UsedBytes || b > src.GrantedBytes` thì ném lỗi;
    - `src.GrantedBytes -= b; src.UsedBytes -= b; src.Version++`;
    - tìm phần đích cùng `(StorageProviderId, RootAllocationId)`. Nếu chưa có, tạo mới với `ParentAllocationId = src.ParentAllocationId`, `RootAllocationId = src.RootAllocationId`, `TenantId = src.TenantId`;
    - phần đích `GrantedBytes += b; UsedBytes += b; Version++`;
    - trỏ lại `file.QuotaAllocationId`.
  - Cuối hàm đồng bộ tổng và đã dùng của cả hai chủ:
    - `User`: `UserStorageQuota.QuotaBytes` / `UsedBytes`;
    - `DepartmentShared`: `SharedQuotaBytes` / `SharedUsedBytes`.
  - Phần cấp cha không đổi, vì hai chủ cùng cấp cha.
- [ ] **Step 5:** Chạy lại lệnh Step 2. Expected: toàn bộ `QuotaAllocationServiceTests` PASS.
- [ ] **Step 6: Commit** `feat(quota): chuyển quota theo tệp và đồng bộ UsedBytes khi chuyển sang User`.

---

### Task 2: Domain, migration, DTO thư mục

**Files:**
- Modify: `src/CleanArchCqrs.Domain/Entities/Folder.cs`: thêm `public bool IsPendingHandover { get; set; }`.
- Modify: `src/CleanArchCqrs.Domain/Entities/Department.cs`: thêm `public Guid? VacantLeadUserId { get; set; }` với XML doc *"TP cũ đang được tạm giữ tài sản cá nhân khi phòng khuyết Lead; null khi không khuyết"*.
- Modify: `src/CleanArchCqrs.Infrastructure/Persistence/Configurations/DepartmentConfiguration.cs` và cấu hình Folder tương ứng: cột không bắt buộc, `IsPendingHandover` mặc định `false`.
- Create: migration `AddHandoverPendingAndVacantLead`.
- Modify: `src/CleanArchCqrs.Application/Features/Drive/DTOs/FolderDto.cs`:
  - `FolderDto` thêm `public bool IsPendingHandover { get; init; }`;
  - `DriveChildrenDto` thêm `public bool IsReadOnly { get; init; }`.
  - Thêm bằng `init` property, **không** đổi constructor positional.
- Modify: `src/CleanArchCqrs.Application/Features/Drive/Queries/GetDriveChildren/GetDriveChildrenQueryHandler.cs`.
- Test: `tests/CleanArchCqrs.Tests/Drive/DriveQueryHandlerTests.cs`

**Interfaces:**
- Produces: `Folder.IsPendingHandover`, `Department.VacantLeadUserId`, `FolderDto.IsPendingHandover`, `DriveChildrenDto.IsReadOnly`.
- `IsReadOnly = true` khi `FolderId` hiện tại, hoặc một tổ tiên của nó, có `IsPendingHandover`. Với Kho chung xem bởi nhân viên, Task 9 cũng đặt cờ này thành `true`.

- [ ] **Step 1: Test RED** `GetDriveChildren_InsidePendingHandover_ReturnsReadOnlyAndFlag`:
  - Root có folder H (`IsPendingHandover = true`) và folder thường N.
  - Gọi root: assert `H.IsPendingHandover == true`, `N.IsPendingHandover == false`, `IsReadOnly == false`.
  - Gọi `FolderId` = con của H: assert `IsReadOnly == true`.
- [ ] **Step 2:** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~DriveQueryHandlerTests"`. Expected: FAIL (lỗi biên dịch).
- [ ] **Step 3:** Thêm property và cấu hình. Map `IsPendingHandover` trong projection. Tính `IsReadOnly` từ bảng tổ tiên mà handler đang dựng cho breadcrumb (`lookup`), tức là load thêm `IsPendingHandover` vào đó.
- [ ] **Step 4:** Tạo migration. Kiểm tra file migration chỉ có 2 `AddColumn`.
- [ ] **Step 5:** Chạy lại lệnh Step 2. Expected: PASS. Build solution: 0 lỗi.
- [ ] **Step 6: Commit** `feat(drive): đánh dấu thư mục bàn giao chờ xác nhận`.

---

### Task 3: Engine — chuyển file đã chia sẻ vào Kho chung, `[Bàn giao]` vào drive cá nhân

**Files:**
- Modify: `src/CleanArchCqrs.Application/Common/Interfaces/IDataHandoverEngine.cs`
- Modify: `src/CleanArchCqrs.Infrastructure/Services/DataHandoverEngine.cs`
- Test: `tests/CleanArchCqrs.Tests/UserLifecycle/DataHandoverEngineTransferTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  Task<SharedFilesTransferResult> TransferSharedFilesToDepartmentAsync(
      Guid tenantId, Guid sourceUserId, string sourceUserFullName, Guid departmentId,
      CancellationToken ct, bool autoSaveChanges = false);

  public sealed record SharedFilesTransferResult(
      Guid? ContainerFolderId,          // null khi không có file nào đã chia sẻ
      string? ContainerFolderName,
      IReadOnlyList<Guid> FileIds,
      long TransferredBytes,
      IReadOnlyList<Guid> CreatedFolderIds);   // container + các thư mục cha tạo lại, theo thứ tự cha → con
  ```
- Produces: `TransferAssetsRequest` thêm tham số tuỳ chọn `bool MarkPendingHandover = false`, đặt `handoverFolder.IsPendingHandover`.
- Produces: tên `[Bàn giao]` chống trùng với các thư mục gốc hiện có của drive đích qua `FolderNameRules.NextFreeName`.

- [ ] **Step 1: Test RED** dựng đúng cây ví dụ "An" của spec mục 6.1:
  - `Báo cáo/Q1.xlsx` có `FileShare` cho Bình và `ResourceGrant` File;
  - `Báo cáo/Q2.xlsx`;
  - `Hợp đồng/HD-01.pdf` có `FileShare` cho Chi;
  - `Ghi chú.docx`.

  Các test:
  - `TransferSharedFiles_KeepsParentPath_RemovesPersonalShares`:
    - container `"[Chia sẻ từ] An X - <ngày>"` ở gốc Kho chung (`DriveKind.DepartmentShared`, `DriveOwnerId = dept`);
    - con `Báo cáo/Q1.xlsx` và `Hợp đồng/HD-01.pdf` (thư mục mới, không phải thư mục gốc của An);
    - `FileShares` và `ResourceGrants` của Q1 và HD-01 bị xoá;
    - `FileIds` gồm đúng 2 file; `TransferredBytes` bằng tổng size.
  - `TransferSharedFiles_ExpiredShareOrTrashedFile_NotShared`: file có `FileShare.ExpiresAt` ở quá khứ, và file `IsDeleted` có share còn hạn. Cả hai **không** vào Kho chung.
  - `TransferSharedFiles_FolderGrantOnAncestor_CountsAsShared`.
  - `TransferSharedFiles_NothingShared_ReturnsNullContainer`: không tạo thư mục nào.
  - `TransferUserAssets_ToPersonalPending_AfterShared_LeavesEmptyFolder`:
    - gọi shared trước, rồi `TransferUserAssetsAsync` với `DestinationDriveKind.Personal`, `DestinationDriveOwnerId = newLead`, `MarkPendingHandover = true`;
    - `[Bàn giao]` có `IsPendingHandover == true`, chứa `Báo cáo/Q2.xlsx`, `Hợp đồng/` (rỗng), `Ghi chú.docx`.
- [ ] **Step 2:** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~DataHandoverEngineTransferTests"`. Expected: FAIL (biên dịch).
- [ ] **Step 3:** Cài hàm mới.
  - Tạo lại đường dẫn: với mỗi file, đi ngược `ParentFolderId` trong drive cá nhân của TP cũ để lấy chuỗi tên thư mục. Tạo hoặc dùng lại thư mục tương ứng dưới container (khoá bằng đường dẫn tên).
  - Gán cho file: `DriveKind = DepartmentShared`, `DriveOwnerId = departmentId`, `OwningDepartmentId = departmentId`, `FolderId = <thư mục mới>`, `AuthorizationVersion++`.
  - Ghi `DocumentOutboxMessage` theo đúng mẫu Bước 6 của engine.
  - Xoá các `ResourceGrant` `Folder` trên thư mục cá nhân của TP cũ cùng lúc. Các thư mục này sắp vào `[Bàn giao]` hoặc ở lại, nên không được giữ quyền.
- [ ] **Step 4:** Chạy lại lệnh Step 2. Expected: PASS, và các test cũ của lớp vẫn PASS.
- [ ] **Step 5: Commit** `feat(handover): tách file đã chia sẻ sang Kho chung, bàn giao chờ xác nhận`.

---

### Task 4: `HandoverPhysicalRelocator` — di chuyển file thật sau commit, xoá thư mục TP cũ

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/Drive/Services/IHandoverPhysicalRelocator.cs`
- Create: `src/CleanArchCqrs.Application/Features/Drive/Services/HandoverPhysicalRelocator.cs`
- Modify: DI đăng ký cạnh `IPhysicalMoveService` (tìm bằng `grep -rn "IPhysicalMoveService" src/*/DependencyInjection`).
- Test: `tests/CleanArchCqrs.Tests/Drive/HandoverPhysicalRelocatorTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public sealed record HandoverRelocationRequest(
      Guid TenantId, Guid DepartmentId, Guid OldAdminId,
      Guid? NewAdminId, Guid? HandoverFolderId,
      IReadOnlyList<Guid> RootFolderIdsToMove, IReadOnlyList<Guid> LooseFileIdsToMove,
      IReadOnlyList<Guid> SharedFileIds,
      bool DeleteOldAdminRoot);
  public sealed record HandoverRelocationOutcome(int Moved, int Failed, bool OldRootDeleted);
  Task<HandoverRelocationOutcome> RelocateAsync(HandoverRelocationRequest request, CancellationToken ct);
  ```
- Consumes: `IPhysicalMoveService.MoveAsync`, `IStorageServiceFactory`, `IExternalFolderService.EnsureFolderAsync` / `FindAsync`, `IStorageService.MoveItemAsync` / `DeleteFolderAsync`.

- [ ] **Step 1: Test RED** (mock provider và storage):
  - `Relocate_AllMovesSucceed_DeletesOldAdminRootAndExternalFolderRow`:
    - `DeleteFolderAsync` được gọi đúng 1 lần với `ExternalFolderId` của `UserRoot(OldAdminId)`;
    - bản ghi `ExternalFolder` đó bị xoá.
  - `Relocate_OneMoveFails_KeepsOldAdminRoot`: `MoveAsync` ném lỗi cho 1 thư mục. Assert `DeleteFolderAsync` không được gọi, `Failed == 1`.
  - `Relocate_DeleteOldRootFalse_NeverDeletes`.
- [ ] **Step 2:** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~HandoverPhysicalRelocatorTests"`. Expected: FAIL.
- [ ] **Step 3:** Cài đặt.
  - Thư mục: `MoveAsync(ForFolder(id), ForFolder(HandoverFolderId), driveRefPersonal(NewAdminId))`.
  - File lẻ và file đã chia sẻ: dùng cách ở `OffboardDepartmentAdminCommandHandler.cs:457-485`. Đích của file đã chia sẻ là `EnsureFolderAsync(ForFolder(file.FolderId))` trên provider của file, để thư mục cha trong Kho chung được tạo trên provider. Nếu `file.FolderId == null` thì đích là `StorageNode.DriveRoot(DriveKind.DepartmentShared, DepartmentId)`. Spec 3 sẽ dùng trường hợp này cho file liên kết ở gốc Kho chung.
  - Mỗi bước bọc `try/catch` và log warning, giống hiện tại.
  - Xoá thư mục gốc TP cũ khi `DeleteOldAdminRoot && Failed == 0`.
- [ ] **Step 4:** Chạy lại lệnh Step 2. Expected: PASS.
- [ ] **Step 5: Commit** `feat(handover): gom di chuyển vật lý sau bàn giao vào một service`.

---

### Task 5: Viết lại `OffboardDepartmentAdminCommandHandler`

**Files:**
- Modify: `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/OffboardDepartmentAdmin/OffboardDepartmentAdminCommandHandler.cs`
- Modify: `.../OffboardDepartmentAdmin/OffboardDepartmentAdminResultDto.cs`
- Modify: `tests/CleanArchCqrs.Tests/TenantAdmin/OffboardHandoverToSharedDriveTests.cs`: đổi tên lớp và file thành `OffboardDepartmentAdminHandoverTests`. **Xoá** các assert theo hành vi cũ ("toàn bộ vào Kho chung").
- Modify: `tests/CleanArchCqrs.Tests/TenantAdmin/OffboardDepartmentAdminCommandHandlerTests.cs`: chỉ sửa constructor theo dependency mới.

**Interfaces:**
- Consumes: Task 1 (`MoveFileQuotaAsync`, `TransferOwnerAsync`), Task 3, Task 4, `IAccountFolderProvisioningService.ProvisionAsync`.
- Produces (DTO):
  ```csharp
  public sealed record OffboardDepartmentAdminResultDto(
      Guid OffboardedUserId, Guid? TargetUserId,
      Guid? HandoverFolderId, string? HandoverFolderName,       // null khi InterimHold
      int TransferredFilesCount, long TransferredBytes, int TransferredFoldersCount,
      Guid? SharedFolderId, int SharedFilesCount, long SharedBytes,
      long QuotaToNewLeadBytes, long QuotaToSharedBytes,
      int AbortedUploadSessionsCount, bool IsNewDepartmentLeadAssigned, DateTime OffboardedAt);
  ```

- [ ] **Step 1: Test RED.** Mỗi kịch bản một test, đều dựng cây "An" và quota 5GB / 3GB, trong đó 1GB nằm ở 2 file đã chia sẻ. Dùng `QuotaAllocationService` thật (không mock) để kiểm tra con số.
  - `Offboard_DesignatedEmployee_SplitsFilesAndQuota`:
    - TP mới có sẵn 2GB / 0.5GB;
    - sau offboard, TP mới có quota 6GB, đã dùng 2.5GB;
    - Kho chung +1GB / +1GB;
    - tổng quota phòng (`Department.QuotaBytes`) không đổi;
    - `[Bàn giao]` ở drive cá nhân TP mới, `IsPendingHandover`;
    - `QuotaToNewLeadBytes == 4GB`, `QuotaToSharedBytes == 1GB`.
  - `Offboard_InviteNewLead_TransfersToNewAccount_AndProvisions`: `ProvisionAsync(newLeadId)` được gọi **trước** `RelocateAsync` (kiểm thứ tự bằng `MockSequence` hoặc callback).
  - `Offboard_InterimHold_SharedMovedNow_PersonalHeld`:
    - file đã chia sẻ vào Kho chung;
    - file cá nhân còn lại vẫn `DriveOwnerId = An`;
    - quota An còn 4GB / 2GB;
    - `dept.VacantLeadUserId == An`, `HandoverFolderId == null`;
    - `RelocateAsync` được gọi với `DeleteOldAdminRoot == false`.
  - `Offboard_OldAdminWithoutFilesOrQuota_Succeeds`.
- [ ] **Step 2:** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~OffboardDepartmentAdmin"`. Expected: FAIL.
- [ ] **Step 3:** Sửa handler. Thứ tự trong transaction thay cho BƯỚC 4–7 hiện tại:
  1. `TransferSharedFilesToDepartmentAsync`.
  2. `MoveFileQuotaAsync(User, old, DepartmentShared, dept, shared.FileIds)`.
  3. Theo kịch bản:
     - `DesignatedEmployee` hoặc `InviteNewDepartmentLead`: `TransferUserAssetsAsync(... Personal, newLead, MarkPendingHandover: true)`, rồi `TransferOwnerAsync(User, old, User, newLead)`. Tính `QuotaToNewLeadBytes` = tổng Granted của TP cũ ngay trước bước này.
     - `InterimTenantAdmin`: `dept.VacantLeadUserId = old.Id`, không chuyển phần cá nhân, không đặt `InterimHandoverFolderId`.
  4. Sửa nội dung `AuditLog` cho đúng hành vi mới.

  Sau commit:
  - nếu mời qua email thì `await _folderProvisioning.ProvisionAsync(newLead.Id, CancellationToken.None)`;
  - `RelocateAsync(new HandoverRelocationRequest(... DeleteOldAdminRoot: scenario != InterimTenantAdmin))`;
  - xoá khối physical move inline cũ.
- [ ] **Step 4:** Chạy lại lệnh Step 2. Expected: PASS toàn bộ lớp offboard.
- [ ] **Step 5: Commit** `feat(offboard): bàn giao file cá nhân vào drive TP mới, file chia sẻ vào Kho chung`.

---

### Task 6: `AssignVacantDepartmentLeadCommandHandler` — chuyển phần tạm giữ khi bổ nhiệm

**Files:**
- Modify: `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/AssignVacantDepartmentLead/AssignVacantDepartmentLeadCommandHandler.cs`
- Modify: `.../AssignVacantDepartmentLeadResultDto.cs`: `NewAdminTotalQuotaBytes` lấy từ `UserStorageQuota` của TP mới sau khi chuyển. Thêm `long QuotaToNewLeadBytes`.
- Test: `tests/CleanArchCqrs.Tests/TenantAdmin/AssignVacantDepartmentLeadCommandHandlerTests.cs`

**Interfaces:**
- Consumes: Task 1, Task 3 (`MarkPendingHandover`), Task 4, `IAccountFolderProvisioningService`.

- [ ] **Step 1: Test RED.**
  - `Assign_WithVacantLead_Promotion_MovesHeldAssetsAndQuota`:
    - seed trạng thái sau Task 5 kịch bản `InterimHold` (An còn 4GB / 2GB, file cá nhân còn ở drive An, `VacantLeadUserId = An`);
    - bổ nhiệm nhân viên có 1GB;
    - assert `[Bàn giao]` pending ở drive người mới, quota 5GB, `VacantLeadUserId == null`, `RelocateAsync` gọi với `DeleteOldAdminRoot: true`.
  - `Assign_WithVacantLead_Invite_ProvisionsBeforeRelocate`.
  - `Assign_LegacyInterimHandoverFolder_StillWorks`: dữ liệu cũ chỉ có `InterimHandoverFolderId`. Nhánh cũ giữ nguyên hành vi.
- [ ] **Step 2:** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~AssignVacantDepartmentLeadCommandHandlerTests"`. Expected: FAIL.
- [ ] **Step 3:** Cài đặt.
  - Nếu `department.VacantLeadUserId` có giá trị: gọi `TransferUserAssetsAsync(source = VacantLeadUserId, Personal, newAdmin.Id, MarkPendingHandover: true)` và `TransferOwnerAsync(User, vacant, User, newAdmin.Id)`, rồi `VacantLeadUserId = null`.
  - Với tài khoản mời mới: phải `SaveChanges` user trước khi gọi engine, vì engine truy vấn user.
  - Sau commit: `ProvisionAsync(newAdmin.Id)` cho cả hai hình thức (idempotent), rồi `RelocateAsync`.
  - Nhánh `InterimHandoverFolderId` cũ giữ nguyên.
- [ ] **Step 4:** Chạy lại lệnh Step 2. Expected: PASS.
- [ ] **Step 5: Commit** `feat(assign-lead): chuyển tài sản tạm giữ cho TP mới khi bổ nhiệm`.

---

### Task 7: Xác nhận tiếp nhận

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/Drive/Commands/ConfirmHandoverReceipt/ConfirmHandoverReceiptCommand.cs` (command, handler, DTO cùng thư mục, theo mẫu `MoveFolder`).
- Modify: `src/CleanArchCqrs.API/Controllers/FoldersController.cs`: thêm `[HttpPost("{id:guid}/confirm-handover")]`.
- Test: `tests/CleanArchCqrs.Tests/Drive/ConfirmHandoverReceiptTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record ConfirmHandoverReceiptCommand(Guid FolderId) : IRequest<Result<ConfirmHandoverReceiptResultDto>>;`
  - `public sealed record ConfirmHandoverReceiptResultDto(int MovedFolders, int MovedFiles, long TotalBytes);`
- API: `POST api/folders/{id}/confirm-handover` → `Result<ConfirmHandoverReceiptResultDto>`.

- [ ] **Step 1: Test RED.**
  - `Confirm_MovesDirectChildrenToRoot_DeletesHandoverFolder_WritesAudit`:
    - con trực tiếp ra gốc (`ParentFolderId == null`, `FolderId == null`), cấu trúc bên trong giữ nguyên;
    - thư mục `[Bàn giao]` bị xoá khỏi `Folders`;
    - có `AuditLog` `Action == "CONFIRM_HANDOVER_RECEIPT"`;
    - `MoveAsync(child, null, drive)` được gọi cho mỗi con.
  - `Confirm_NameCollision_UsesNextFreeName`: gốc có sẵn `Báo cáo`, kết quả là `Báo cáo (1)`.
  - `Confirm_NotOwner_Fails` (`NotOwner`), `Confirm_NotPending_Fails` (`NotPending`).
- [ ] **Step 2:** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~ConfirmHandoverReceiptTests"`. Expected: FAIL.
- [ ] **Step 3:** Cài handler.
  - Kiểm `folder.IsPendingHandover`, `DriveKind.Personal`, `DriveOwnerId == currentUser`.
  - Thứ tự physical move và DB giống `MoveFolderCommandHandler`.
  - Xoá thư mục rỗng trên provider (`ExternalFolder` của nó + `DeleteFolderAsync`), rồi xoá bản ghi `Folder`.
- [ ] **Step 4:** Chạy lại lệnh Step 2. Expected: PASS.
- [ ] **Step 5: Commit** `feat(drive): xác nhận tiếp nhận thư mục bàn giao`.

---

### Task 8: Khoá sửa trong thư mục bàn giao chưa xác nhận

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/Drive/Services/IHandoverLockGuard.cs`, `HandoverLockGuard.cs` (đăng ký DI).
- Modify (gọi guard ở đầu handler, trước mọi thay đổi):
  - Drive: `CreateFolder` (parent), `RenameFolder`, `MoveFolder` (nguồn và đích), `TrashFolder`, `PurgeFolder`, `RenameFile`, `MoveFile` (thư mục của file và đích);
  - Files: `DeleteFile`, `PermanentDeleteFile`, `ShareFile`, `ManageAccess` (`FileMutationService.ManageAsync` và `ChangeLifecycleAsync`), `UploadFile` (thư mục đích), `BeginMultipartUpload` (thư mục đích).
- Test: `tests/CleanArchCqrs.Tests/Drive/HandoverLockGuardTests.cs`

**Interfaces:**
- Produces: `Task EnsureNotLockedAsync(Guid? folderId, CancellationToken ct);`. Hàm ném `BusinessRuleException(HandoverMessages.Locked)` khi `folderId` hoặc một tổ tiên có `IsPendingHandover`. `null` (gốc drive) thì cho qua.

- [ ] **Step 1: Test RED.**
  - Guard: thư mục pending, cháu của pending, thư mục thường, `null`.
  - Một test cho mỗi nhóm handler (`RenameFolder`, `MoveFile`, `UploadFile`, `ShareFile`, `DeleteFile`): thao tác bên trong pending trả lỗi `HandoverMessages.Locked`.
  - Một test `DownloadFile` bên trong pending vẫn thành công.
- [ ] **Step 2:** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~HandoverLockGuardTests"`. Expected: FAIL.
- [ ] **Step 3:** Cài guard bằng cách đi ngược `ParentFolderId`, rồi chèn lời gọi vào các handler đã liệt kê. Handler nào trả `Result` thì bắt `BusinessRuleException` theo cách handler đó đang xử lý lỗi.
- [ ] **Step 4:** Chạy lại lệnh Step 2. Sau đó chạy `--filter "FullyQualifiedName~Drive|FullyQualifiedName~Files"`. Expected: PASS, không làm hỏng test cũ.
- [ ] **Step 5: Commit** `feat(drive): chặn chỉnh sửa trong thư mục bàn giao chưa xác nhận`.

---

### Task 9: Nhân viên xem Kho chung (chỉ đọc)

**Files:**
- Modify: `src/CleanArchCqrs.Application/Features/Drive/Services/IDriveAccessService.cs`, `DriveAccessService.cs`
- Modify: `src/CleanArchCqrs.Application/Features/Drive/Queries/GetDriveChildren/GetDriveChildrenQueryHandler.cs`: dùng `ResolveForReadAsync`. Đặt `IsReadOnly = true` khi drive là Kho chung và người gọi không phải DepartmentAdmin của phòng.
- Modify: `src/CleanArchCqrs.Infrastructure/Security/FileAclQuery.cs`: quyền đọc file đi qua đây, **không** sửa `AccessPolicyEvaluator`.
- Test: `tests/CleanArchCqrs.Tests/Drive/DriveAccessServiceTests.cs`, `tests/CleanArchCqrs.Tests/Security/FileAclQueryTests.cs`

**Interfaces:**
- Produces: `Task<DriveRef> ResolveForReadAsync(DriveKind drive, Guid? departmentId, CancellationToken ct);`. Giống `ResolveAsync`, khác ở chỗ `DepartmentShared` cho phép **cả** `Employee` có `DepartmentId == departmentId`.
- `ResolveAsync` và `EnsureCanManageAsync` **giữ nguyên**: mọi lệnh sửa vẫn chỉ cho DepartmentAdmin.
- `FileAclQuery`:
  - **`ResolveManyAsync`:** với file `DriveKind.DepartmentShared`, nếu actor là user active, có vai trò cao nhất `Employee` và `DepartmentId == file.DriveOwnerId`, thì thêm `new ShareGrant(actor, CanRead: true, CanWrite: false, CanDelete: false, ExpiresAt: null)` vào `grants` **trước khi** tính fingerprint.
  - **`ReadScopeAsync`:** thêm nhánh tương ứng (file Kho chung của phòng actor khi actor là Employee).
  - Gom điều kiện vào một private helper `IsDepartmentSharedReaderAsync(actor, ...)` để Spec 2 và Spec 3 mở rộng sau.
  - Evaluator đã cho `FileRead` khi có grant `CanRead`, và từ chối Update, Delete, Share khi grant không có cờ tương ứng.

- [ ] **Step 1: Test RED.**
  - `ResolveForRead_EmployeeSameDept_Allowed`.
  - `ResolveForRead_EmployeeOtherDept_Denied`.
  - `ResolveForRead_TenantAdmin_Denied`.
  - `Resolve_EmployeeShared_StillDenied`.
  - `FileAclQueryTests`:
    - nhân viên cùng phòng: `ResolveManyAsync` trả grant `CanRead` cho file Kho chung, và `FileAccessService.CheckAsync(..., FileRead)` cho phép;
    - cùng người đó với `FileUpdate`, `FileDelete`, `FileShare` thì bị từ chối;
    - nhân viên phòng khác: không có grant, `FileRead` bị từ chối;
    - `ReadScopeAsync` của nhân viên cùng phòng có chứa file Kho chung.

    Dùng `FileReadFixture` sẵn có nếu phù hợp.
- [ ] **Step 2:** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~DriveAccessServiceTests|FullyQualifiedName~FileAclQueryTests"`. Expected: FAIL.
- [ ] **Step 3:** Cài đặt.
- [ ] **Step 4:** Chạy lại lệnh Step 2, rồi `--filter "FullyQualifiedName~Security"`. Expected: PASS, không làm hỏng test cũ.
- [ ] **Step 5: Commit** `feat(drive): nhân viên xem và tải Kho chung phòng mình`.

---

### Task 10: Công thức quota phòng — tạo nhân viên qua `QuotaAllocationService`, API phân rã quota

**Files:**
- Modify: `src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/CreateEmployee/CreateEmployeeCommandHandler.cs`:
  - bỏ phép tính tay `availableInDept`;
  - sau khi `SaveChanges` user, gọi `_quotaAllocationService.SetTotalAsync(QuotaOwnerKind.User, user.Id, quotaToAllocate, ct)` khi `> 0`, giống `SetupDepartmentCommandHandler`;
  - `BusinessRuleException` thì rollback và trả `Result.Failure(ex.Message)`.
- Create: `src/CleanArchCqrs.Application/Features/DepartmentAdmin/Queries/GetDepartmentQuotaBreakdown/` (query, handler, DTO).
- Modify: `src/CleanArchCqrs.API/Controllers/Department/DepartmentQuotasController.cs`: `[HttpGet("breakdown")]`, cùng policy với `GetSharedQuota`.
- Test: `tests/CleanArchCqrs.Tests/DepartmentAdmin/DepartmentQuotaFormulaTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record GetDepartmentQuotaBreakdownQuery(Guid DepartmentId) : IRequest<Result<DepartmentQuotaBreakdownDto>>;`
  - `public sealed record DepartmentQuotaBreakdownDto(long TotalBytes, long LeadBytes, long EmployeesBytes, long SharedBytes, long FreeBytes);`
- Cách tính:
  - `TotalBytes` = tổng `GrantedBytes` phần `Department`;
  - `LeadBytes` = phần `User` của các user active trong phòng có vai trò DepartmentAdmin;
  - `EmployeesBytes` = phần `User` của các user còn lại trong phòng;
  - `SharedBytes` = phần `DepartmentShared`;
  - `FreeBytes = Total − Lead − Employees − Shared`.
- Quyền: chỉ DepartmentAdmin của phòng. Spec 2 mở thêm cho Tenant Admin **đang tạm quản lý**; lúc bình thường Tenant Admin bị từ chối.

- [ ] **Step 1: Test RED.** Seed phòng 10GB, TP 2GB, Kho chung 5GB, nhân viên E1 2GB (còn trống 1GB).
  - `CreateEmployee_ExceedsFreeIncludingShared_Fails`: tạo nhân viên 2GB thì thất bại.
  - `CreateEmployee_WithinFree_CreatesUserAllocation`: tạo nhân viên 1GB thì thành công, có `QuotaAllocation` `User`.
  - `AllocateUserQuota_ExceedsFree_Fails`: cấp thêm 2GB cho E1 thì thất bại.
  - `AllocateSharedQuota_ExceedsFree_Fails`: tăng Kho chung lên 7GB thì thất bại.
  - `Breakdown_ReturnsFourParts`: kết quả `(10, 2, 2, 5, 1)` GB.
- [ ] **Step 2:** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~DepartmentQuotaFormulaTests|FullyQualifiedName~CreateEmployeeCommandHandler"`. Expected: các test tạo nhân viên và breakdown FAIL. Test `AllocateUserQuota` và `AllocateSharedQuota` có thể PASS sẵn; nếu FAIL thì sửa luồng đó.
- [ ] **Step 3:** Cài đặt. Giữ `QuotaHistory` ban đầu như hiện tại.
- [ ] **Step 4:** Chạy lại lệnh Step 2. Expected: PASS.
- [ ] **Step 5: Commit** `fix(quota): tạo nhân viên tuân công thức quota phòng, thêm API phân rã quota`.

---

### Task 11: TP mới có đủ quyền của TP cũ (tìm nguyên nhân gốc lỗi tạo nhân viên)

**REQUIRED SUB-SKILL:** superpowers:systematic-debugging. Không sửa trước khi có nguyên nhân.

**Files:**
- Test: `tests/CleanArchCqrs.Tests/DepartmentAdmin/NewLeadCanManageEmployeesTests.cs`
- Modify: tuỳ nguyên nhân tìm được.

- [ ] **Step 1: Test tái hiện**, chạy ở mức handler với dữ liệu thật sau mỗi kịch bản (dùng handler đã sửa ở Task 5 và 6).
  - `NewLead_AfterDesignatedEmployee_CanCreateEmployee`.
  - `NewLead_AfterInviteAndActivate_CanCreateEmployee`.
  - `NewLead_AfterInterimThenAssign_CanCreateEmployee`.

  Mỗi test dựng `ICurrentUserService` như token mới của TP mới (`Role = "DepartmentAdmin"`, `DepartmentId = dept`). Assert `CreateEmployee` thành công và nhân viên có `DepartmentId == dept`.

  Thêm `NewLead_AfterDesignatedEmployee_HasAllLeadRights`, chạy với TP mới các việc spec mục 7 liệt kê, mỗi việc một assert thành công:
  - `GetUsersWithPaginationQuery` (`DepartmentId = dept`);
  - `OffboardEmployeeCommand` cho một nhân viên khác của phòng;
  - `AllocateUserStorageQuotaCommand`;
  - `AllocateDepartmentSharedQuotaCommand`;
  - duyệt một `QuotaRequest` của nhân viên (`DecideQuotaRequestCommand`);
  - `driveAccess.EnsureCanManageAsync(DepartmentShared, dept)`.

  Khoá/mở tài khoản nhân viên hiện chỉ có ở API của System Admin (`api/admin/users/{id}/status`), TP cũ cũng không làm được, nên không đưa vào test.
- [ ] **Step 2:** Chạy `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~NewLeadCanManageEmployeesTests"`.
  - **Nếu FAIL:** dò nguyên nhân theo spec mục 7.2.
  - **Nếu PASS hết:** nguyên nhân nằm ngoài handler. Kiểm tiếp:
    - policy `user.create` với snapshot phân quyền của TP mới (`tests/CleanArchCqrs.Tests/Security`, `tests/CloudDms.UnitTests/Authorization`), đặc biệt `AuthorizationScope` có được làm mới sau khi đổi vai trò hay không;
    - claim trong token sau khi đăng nhập lại (`AuthService`).
  - Viết test RED ở tầng tìm ra lỗi.
- [ ] **Step 3:** Sửa tận gốc. Ghi một dòng nguyên nhân vào commit message.
- [ ] **Step 4:** Chạy test Step 1 và test tầng lỗi. Expected: PASS.
- [ ] **Step 5:** Nếu mọi test đều PASS mà vẫn không tái hiện được lỗi, **dừng lại và báo chủ dự án**, nêu những gì đã kiểm tra. Không đoán để sửa.
- [ ] **Step 6: Commit** `fix(dept-admin): <nguyên nhân>`.

---

### Task 12: Kiểm chứng toàn bộ

- [ ] **Step 1:** `dotnet build dotnet-clean-architecture-cqrs-starter.sln`. Expected: 0 lỗi.
- [ ] **Step 2:** Chạy `dotnet test tests/CleanArchCqrs.Tests` và `dotnet test tests/CloudDms.UnitTests`. So với lần chạy trên `anhThanh_offbroard` trước Task 1 (executor chạy và lưu số liệu trước khi bắt đầu). Expected: không có test mới đỏ. Liệt kê test đỏ sẵn từ trước.
- [ ] **Step 3:** Integration test (cần Docker): `dotnet test tests/CloudDms.IntegrationTests`. Nếu không có Docker thì ghi rõ là chưa chạy.
- [ ] **Step 4:** Đối chiếu từng mục ở spec mục 9 với test tương ứng. Báo mục nào chưa có test.

---

## Hợp đồng API cho frontend

| Method | Path | Body / Query | Kết quả |
|---|---|---|---|
| GET | `api/drive/children` | `drive=personal\|shared`, `departmentId?`, `folderId?` | `DriveChildrenDto { folders: FolderDto[] (+ isPendingHandover), files, breadcrumb, isReadOnly }`. Nhân viên được gọi với `drive=shared` của phòng mình. |
| POST | `api/folders/{id}/confirm-handover` | — | `Result<ConfirmHandoverReceiptResultDto { movedFolders, movedFiles, totalBytes }>` |
| GET | `api/department/{departmentId}/quota/breakdown` | — | `Result<DepartmentQuotaBreakdownDto { totalBytes, leadBytes, employeesBytes, sharedBytes, freeBytes }>` |
| POST | (offboard TP, route hiện có) | không đổi | `OffboardDepartmentAdminResultDto` theo Task 5 |
| POST | (bổ nhiệm TP, route hiện có) | không đổi | `AssignVacantDepartmentLeadResultDto` + `quotaToNewLeadBytes` |
| — | Lệnh sửa trong `[Bàn giao]` chưa xác nhận | — | lỗi `"Thư mục bàn giao chưa được xác nhận tiếp nhận, chưa thể chỉnh sửa."` |
