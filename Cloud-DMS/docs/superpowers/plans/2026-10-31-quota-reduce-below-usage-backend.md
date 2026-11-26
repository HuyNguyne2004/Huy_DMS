# Backend: Giảm quota dưới mức đã dùng, trả quota khi xoá hẳn, thông báo khoá/mở khoá, dung lượng thật của tài khoản lưu trữ — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Cho phép giảm quota ở mọi cấp xuống dưới mức đã dùng, khoá upload đúng phạm vi cho tới khi xoá hẳn đủ file. Trả quota chính xác khi xoá hẳn. Tự chuyển quota sang tài khoản lưu trữ khác khi một tài khoản hết. Gửi thông báo khoá/mở khoá xem lại được. Không cấp quota vượt dung lượng thật của tài khoản lưu trữ.

**Architecture:**
- Mọi luồng giảm quota đi qua `QuotaAllocationService.ReduceAsync`, nên chỉ sửa một chỗ.
- Mọi bộ đếm "đã dùng" được giữ đúng ở `UploadQuota` (reserve/release theo chuỗi phần quota).
- Trạng thái "đang khoá, đã thông báo" lưu trong bảng mới `QuotaLockNotices`.
- Một service `QuotaLockMonitor` được gọi **sau khi commit** ở mỗi điểm làm thay đổi quota hoặc giải phóng dung lượng. Nó so sánh trạng thái thật với bảng trên để gửi đúng một thông báo khoá và một thông báo mở khoá.
- Thông báo dùng bảng `Notifications` có sẵn (in-app) cộng email, và có API đọc mới.

**Tech Stack:** .NET 8, ASP.NET Core, EF Core 8 + Pomelo MySQL, MediatR 12, xUnit + Moq + FluentAssertions, Testcontainers (integration).

**Spec:** `docs/superpowers/specs/2026-10-31-quota-reduce-below-usage-design.md` (gọi là **spec**). Đọc kèm `docs/superpowers/specs/2026-10-28-multi-provider-folder-tree-design.md` (**spec 10-28**). Plan chỉ ghi quyết định, spec giữ lý do.

**Plan frontend đi kèm:** `docs/superpowers/plans/2026-10-31-quota-reduce-below-usage-frontend.md`. Plan đó dùng hợp đồng API ở cuối tài liệu này.

## Global Constraints

- Tuân thủ `CLAUDE.md`, `AGENTS.md`, `ARCHITECTURE.md`, `SECURITY.md`:
  - 4 tầng Clean Architecture;
  - use case qua MediatR;
  - interface tích hợp ở `Application/Common/Interfaces`;
  - mọi thông báo lỗi và chuỗi hiển thị bằng **tiếng Việt**.
- Không thêm NuGet package mới.
- **Branch:** tạo `feature/quota-reduce-below-usage` từ `anhThanh_offbroard`. Working tree hiện có thay đổi chưa commit (sửa `OffboardEmployeeCommandHandler.cs`, test `OffboardEmployeeCommandHandlerTests.cs`, `SharedDriveUploadPermissionTests.cs`) cùng file spec này. Executor hỏi chủ dự án nên commit hay stash chúng trước khi tạo branch.
- **Commit:** `AGENTS.md` §3 chỉ cho commit khi Human yêu cầu. Executor hỏi chủ dự án **một lần trước Task 1** xem có commit sau mỗi task không. Nếu không, bỏ các bước commit. Commit message kết thúc bằng `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- **Bộ đếm `UsedBytes`:** mọi thay đổi dùng conditional `ExecuteUpdateAsync` khi `db.Database.IsRelational()`, và có nhánh InMemory tương đương (mẫu ở `UploadQuota.cs`).
- **Thay đổi `GrantedBytes/AllocatedToChildrenBytes`:** chạy trong `CreateExecutionStrategy()` + `BeginTransactionAsync(IsolationLevel.Serializable)`. `QuotaAllocation.Version` là concurrency token.
- **Lỗi nghiệp vụ tới FE:**
  - dùng `BusinessRuleException` hoặc `Result.Failure(message)`;
  - lỗi hết dung lượng dùng `UploadQuotaExceededException`, vì `FilesController.cs:158` đã bắt loại này.
- **Chuỗi lỗi cố định** (khai báo hằng ở `QuotaMessages` của Task 1, dùng lại ở mọi nơi):
  - `Locked = "Đã vượt hạn mức lưu trữ, không thể tải lên."` (có sẵn)
  - `NoPart = "Không còn phần dung lượng nào đủ chỗ cho tệp này."` (có sẵn)
  - `ProviderFull = "Kho lưu trữ tạm thời hết chỗ, quản trị viên đã được báo."`
  - `ReplaceNoRoom = "Không đủ dung lượng để lưu phiên bản mới của tệp này. Bạn có thể lưu thành tệp mới."`
  - `ReplaceNoAllocation = "Tệp này chưa được gắn phần dung lượng, vui lòng lưu thành tệp mới."`
- **Thông báo không làm hỏng thao tác chính:**
  - `QuotaLockMonitor` và `StorageProviderAlertMonitor` tự bắt mọi exception và ghi log, không ném ra caller;
  - chúng được gọi **sau** `transaction.CommitAsync`;
  - lỗi email chỉ ghi log.
- DB là dữ liệu test (mục 7.5 spec 10-28): migration chỉ đổi schema. Dev reset DB rồi seed lại.
- **Lệnh:**
  - build: `dotnet build dotnet-clean-architecture-cqrs-starter.sln`
  - unit test: `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~<Lớp>"`
  - integration test (cần Docker): `dotnet test tests/CloudDms.IntegrationTests --filter "FullyQualifiedName~<Lớp>"`
  - migration: `dotnet ef migrations add <Tên> --project src/CleanArchCqrs.Infrastructure --startup-project src/CleanArchCqrs.API`
- **Lưu ý build:** build cả solution có thể dùng lại DLL cũ của project test. Khi chạy test sau khi sửa code, dùng `dotnet test <project>` (có build), không dùng `--no-build`.
- **Phạm vi FE của "Lưu thành tệp mới":** FE hiện **không có** giao diện upload phiên bản mới (không chỗ nào truyền `replaceFileId`). Vì vậy gợi ý nằm trong chuỗi lỗi `ReplaceNoRoom` của backend; FE không cần nút riêng.

## Review Focus

1. File có `QuotaAllocationId` trỏ tới phần quota **không còn tồn tại** (đã bị gộp khi bàn giao). Khi xoá hẳn, quota vẫn phải được trả, đi theo đường file cũ, không được im lặng bỏ qua. Test ở Task 3.
2. Giảm quota **đúng bằng** mức đã dùng (đã dùng = quota): chủ quota bị khoá (vì `≥`). Thông báo ghi cần xoá hẳn 1 byte, được hiển thị làm tròn lên. Test ở Task 11.
3. Giảm quota cho người **chưa từng được cấp** (không có phần nào, `SetTotal(0)` không đổi gì): không ném lỗi, không gửi thông báo. Test ở Task 11.
4. Người dùng bị vô hiệu hoá trong lúc đang khoá: không nhận thông báo mở khoá. Người dùng không hoạt động không bao giờ được nhận thông báo. Test ở Task 11.
5. Chuyển quota (2.4) sang một tài khoản mà chủ Drive **đã có phần** ở đó: phải cộng vào phần đã có, không tạo dòng mới, vì có unique index `(OwnerKind, OwnerId, StorageProviderId)`. Test ở Task 10.

---

## Hợp đồng API (Task 5, 6, 10 định nghĩa; plan FE dùng)

Mọi response bọc trong `Result<T>` như các controller hiện có (`ApiControllerBase.HandleResult`).

| Method + route | Body / query | Trả về |
|---|---|---|
| `GET api/notifications` | `?pageNumber=1&pageSize=20` (pageSize 1–50) | `PagedResult<NotificationDto>` |
| `GET api/notifications/unread-count` | | `int` |
| `POST api/notifications/{id}/read` | | `bool` |
| `POST api/notifications/read-all` | | `int` (số thông báo vừa đánh dấu) |
| `GET api/users/me/quota` | | `PersonalStorageQuotaDto`, **thêm** `uploadableBytes: long` |
| `GET api/department/{deptId}/quota/shared` | | `DepartmentSharedQuotaDto`, **thêm** `uploadableBytes: long` |
| `GET api/admin/storage-providers` | | `StorageProviderDto[]`, **thêm** `externalUsedBytes`, `systemUsedBytes`, `availableToGrantBytes` (đã có `totalCapacityBytes`, `lastSyncAt`) |

`NotificationDto`: `{ id: Guid, title: string, content: string, type: "General"|"QuotaRequest"|"QuotaLocked"|"QuotaUnlocked"|"StorageProviderAlert", isRead: bool, createdAt: DateTime, readAt: DateTime? }`

---

### Task 1: Cho phép giảm dưới mức đã dùng và dưới phần đã chia

**Files:**
- Modify: `src/CleanArchCqrs.Application/Features/Quota/Allocation/QuotaAllocationService.cs` (`ReduceAsync`, khoảng dòng 35–82)
- Create: `src/CleanArchCqrs.Application/Features/Quota/QuotaMessages.cs`
- Modify: `src/CleanArchCqrs.Application/Features/Quota/Allocation/QuotaPlacementService.cs`, `src/CleanArchCqrs.Application/Features/Files/Commands/UploadFile/UploadQuota.cs` (thay chuỗi trùng bằng hằng `QuotaMessages`)
- Test: `tests/CleanArchCqrs.Tests/Quota/Allocation/QuotaAllocationServiceTests.cs`, `tests/CleanArchCqrs.Tests/Quota/Allocation/QuotaPlacementServiceTests.cs`

**Interfaces:**
- Produces: `public static class QuotaMessages { Locked, NoPart, ProviderFull, ReplaceNoRoom, ReplaceNoAllocation }` (`const string`, nội dung ở Global Constraints).

- [ ] **Step 1: Chạy hai test đang đỏ để xác nhận RED**

Run: `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~SetTotal_BelowUsed_IsAllowed|FullyQualifiedName~SetTotal_DepartmentBelowAllocatedToUsers_IsAllowed_NoCascade"`
Expected: FAIL, `BusinessRuleException : Số dung lượng giảm vượt quá hạn mức hiện có.`

- [ ] **Step 2: Viết thêm test (trong `QuotaAllocationServiceTests`)**

```csharp
[Fact] public async Task Reduce_UserBelowUsed_GrantedBelowUsed_ParentAllocatedDecreases()
// User granted 10GB, Used 8GB; ReduceAsync(User, 7GB) → user GrantedBytes == 3GB,
// UsedBytes vẫn 8GB, phần Department.AllocatedToChildrenBytes giảm 7GB, UserStorageQuota.QuotaBytes == 3GB.

[Fact] public async Task Reduce_TenantBelowAllocatedToDepartments_IsAllowed()
// Tenant 20GB đã chia 20GB cho Department; ReduceAsync(Tenant, 15GB) thành công,
// Tenant.StorageQuotaBytes == 5GB, phần Department không đổi.

[Fact] public async Task Reduce_MoreThanTotalGranted_StillRejected()
// ReduceAsync(User, granted + 1) → BusinessRuleException "Số dung lượng giảm vượt quá hạn mức hiện có."

[Fact] public async Task Grant_ToChild_WhenParentOverAllocated_Rejected()
// Dept 10GB đã chia 10GB, giảm Dept còn 5GB; SetTotal(User khác, 1GB) →
// BusinessRuleException "Cấp trên không còn đủ hạn mức để cấp thêm."
```

Trong `QuotaPlacementServiceTests`:
```csharp
[Fact] public async Task Pick_WhenAncestorGrantedBelowUsed_RejectsWithNoPart()
// Dept part Granted 4GB Used 5GB, user part còn chỗ → PickAsync ném UploadQuotaExceededException
// (message QuotaMessages.Locked nếu tổng Department khoá, ngược lại QuotaMessages.NoPart).
```

- [ ] **Step 3: Chạy test để xác nhận đỏ đúng lý do**

Run: `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~QuotaAllocationServiceTests|FullyQualifiedName~QuotaPlacementServiceTests"`
Expected: các test mới về giảm FAIL với "Số dung lượng giảm vượt quá hạn mức hiện có.".

- [ ] **Step 4: Sửa `ReduceAsync`**

`AvailableBytes` của mỗi `AllocationCandidate` = `a.GrantedBytes`, thay cho `Math.Max(0, Granted − AllocatedToChildren − Used)`. `PlanReduce` giữ nguyên. Không đổi `GrantSubAsync`: `PlanSplit` đã coi phần trống âm là 0. Xoá comment "CRITICAL 3" vì nó không còn đúng. Tạo `QuotaMessages` và thay các chuỗi trùng.

- [ ] **Step 5: Chạy lại**

Run: lệnh ở Step 3.
Expected: PASS toàn bộ, gồm hai test từng đỏ.

- [ ] **Step 6: Commit**

```bash
git add src/CleanArchCqrs.Application/Features/Quota tests/CleanArchCqrs.Tests/Quota/Allocation src/CleanArchCqrs.Application/Features/Files/Commands/UploadFile/UploadQuota.cs
git commit -m "fix(quota): cho phép giảm quota dưới mức đã dùng và dưới phần đã chia"
```

---

### Task 2: Giữ đúng `Department.UsedBytes` và tính lại số tổng

**Files:**
- Modify: `src/CleanArchCqrs.Application/Features/Files/Commands/UploadFile/UploadQuota.cs` (`ReserveAllocationCoreAsync`, `ReleaseAllocationAsync`)
- Create: `src/CleanArchCqrs.Application/Features/Quota/Allocation/IQuotaAggregateRecalculator.cs`, `QuotaAggregateRecalculator.cs`
- Modify: `src/CleanArchCqrs.Application/DependencyInjection/ApplicationServiceExtensions.cs` (đăng ký scoped)
- Modify: `src/CleanArchCqrs.API/Program.cs` (ngay sau `DbInitializer.SeedDefaultDataAsync`, khoảng dòng 173)
- Test: Create `tests/CleanArchCqrs.Tests/Quota/Allocation/QuotaAggregateTests.cs`

**Interfaces:**
- Produces: `Task IQuotaAggregateRecalculator.RecalculateAsync(CancellationToken ct)`.

- [ ] **Step 1: Viết test**

```csharp
[Fact] public async Task ReserveAllocation_IncreasesDepartmentUsedBytes()
// Chuỗi Tenant→Dept→User; ReserveAllocationAsync(userPart, 100) → Department.UsedBytes tăng đúng 100.

[Fact] public async Task ReleaseAllocation_DecreasesDepartmentUsedBytes_ClampedAtZero()

[Fact] public async Task ReserveAllocation_SharedDrive_IncreasesDepartmentUsedBytes()
// Phần DepartmentShared: cả SharedUsedBytes và Department.UsedBytes đều tăng.

[Fact] public async Task ReserveAllocation_WhenDepartmentTotalWouldOverflow_Throws()
// Department QuotaBytes 100, UsedBytes 95, reserve 10 → UploadQuotaExceededException(QuotaMessages.Locked);
// mọi bộ đếm giữ nguyên.

[Fact] public async Task Recalculate_SetsAggregatesFromAllocationTable()
// Seed lệch: Department.UsedBytes 0, UserStorageQuota.UsedBytes 0, Tenant.StorageUsedBytes 0,
// allocation UsedBytes: User 30, Shared 20, Department 50, Tenant 50
// → Dept.UsedBytes 50, SharedUsedBytes 20, UserStorageQuota.UsedBytes 30, Tenant.StorageUsedBytes 50.
```

- [ ] **Step 2: Chạy, xác nhận FAIL** (`Department.UsedBytes` không đổi; lớp recalculator chưa tồn tại → lỗi biên dịch).

Run: `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~QuotaAggregateTests"`

- [ ] **Step 3: Cài đặt**
  - Trong vòng lặp chuỗi ở `ReserveAllocationCoreAsync` và `ReleaseAllocationAsync`, ghi lại `departmentId` khi gặp phần có `OwnerKind == Department`.
  - Reserve: conditional `d.UsedBytes <= d.QuotaBytes - bytes`. Thất bại thì ném `UploadQuotaExceededException(QuotaMessages.Locked)`. Bước này đặt sau cập nhật chủ Drive, trước cập nhật Tenant.
  - Release: trừ, kẹp ở 0.
  - `QuotaAggregateRecalculator`:
    - `Department.UsedBytes` = Σ `UsedBytes` các phần `Department` của phòng;
    - `SharedUsedBytes` = Σ phần `DepartmentShared`;
    - `UserStorageQuota.UsedBytes` = Σ phần `User`;
    - `Tenant.StorageUsedBytes` = Σ phần `Tenant`;
    - một `SaveChangesAsync`, không gửi thông báo.
  - `Program.cs` gọi `RecalculateAsync` sau seed.

- [ ] **Step 4: Chạy lại test lớp này và `QuotaAllocationFlowTests`, `UploadFlowTests`**, expected PASS.

- [ ] **Step 5: Commit** `fix(quota): cập nhật dung lượng đã dùng của phòng ban khi upload và xoá hẳn`

---

### Task 3: Xoá hẳn luôn trả quota

**Files:**
- Modify: `src/CleanArchCqrs.Application/Features/Drive/Services/DriveTrashService.cs` (dòng 357–358 và 411–412)
- Modify: `src/CleanArchCqrs.Infrastructure/Persistence/MySqlQuotaReleaseWriter.cs` (phần quota không còn → đi đường file cũ)
- Test: `tests/CleanArchCqrs.Tests/Drive/DriveTrashTests.cs`

- [ ] **Step 1: Xác nhận RED**: `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~PurgeFolder_ReleasesQuotaOnRecordedAllocations_DeletesRows"`, expected FAIL "Expected invocation on the mock once, but was 0 times".

- [ ] **Step 2: Viết thêm test trong `DriveTrashTests`**

```csharp
[Fact] public async Task PurgeFile_WithoutAllocation_CallsReleaseOnce()
[Fact] public async Task PurgeFolder_NestedFiles_ReleasesEachFileOnce()
// folder → subfolder, 3 file binned cùng folder → ReleaseAsync gọi đúng 3 lần, mỗi FileId một lần.
[Fact] public async Task PurgeFolder_RetryAfterRelease_DoesNotReleaseTwice()
// gọi PurgeFolderAsync hai lần (lần 2 ném vì folder đã xoá) → tổng số lần ReleaseAsync vẫn bằng số file.
```

Integration test (MySQL, vì đường file cũ dùng `ExecuteUpdateAsync`), tạo `tests/CloudDms.IntegrationTests/Quota/PurgeQuotaReleaseIntegrationTests.cs`:
```csharp
[Fact] public async Task Purge_FileWhoseAllocationRowNoLongerExists_ReleasesViaLegacyPath()
// FileEntry.QuotaAllocationId = Guid không tồn tại, UserStorageQuota.UsedBytes 1000, size 400
// → sau PurgeFileAsync: UsedBytes 600, Department.UsedBytes và Tenant.StorageUsedBytes giảm 400.
[Fact] public async Task EmptyTrash_ReleasesAllFiles_AndDepartmentUsedBytes()
```

- [ ] **Step 3: Chạy, xác nhận FAIL.**

- [ ] **Step 4: Cài đặt**
  - Bỏ điều kiện `QuotaAllocationId.HasValue` ở `PurgeFolderAsync` và `PurgeFileAsync`. Chỉ gọi `ReleaseAsync` cho file mà lần purge này vừa set `QuotaReleasedAt`, tức trước đó `QuotaReleasedAt == null`. Đó là cách ngăn trả hai lần khi retry.
  - `MySqlQuotaReleaseWriter.ReleaseAsync`: nếu `QuotaAllocationId` có giá trị nhưng dòng không còn tồn tại, rơi xuống đường file cũ.

- [ ] **Step 5: Chạy `DriveTrashTests`, `TrashPurgeWorkerTests`, và integration test trên.** Expected PASS.

- [ ] **Step 6: Commit** `fix(drive): xoá hẳn luôn trả quota, kể cả file không có phần quota`

---

### Task 4: Thay phiên bản dùng đúng phần quota của file; huỷ/hết hạn trả đúng lượng

**Files:**
- Modify: `src/CleanArchCqrs.Application/Features/Files/Commands/BeginMultipartUpload/MultipartUploadService.cs`:
  - `BeginAsync`, dòng 103–200;
  - `CompleteAsync`, dòng 437–443;
  - `AbortAsync`, dòng 486–489.
- Modify: `src/CleanArchCqrs.Infrastructure/Workers/MultipartUploadRecoveryWorker.cs` (dòng 57–58)
- Test: Create `tests/CleanArchCqrs.Tests/Files/MultipartReplaceQuotaTests.cs` (dựng `MultipartUploadService` như `DirectCloudUploadTests.cs:125`)
- Test: Create `tests/CloudDms.IntegrationTests/Quota/MultipartRecoveryQuotaIntegrationTests.cs`

**Interfaces:**
- Consumes: `IQuotaPlacementService.IsUploadLockedAsync(DriveRef, CancellationToken)` (có sẵn), `QuotaMessages`.

- [ ] **Step 1: Viết test**

```csharp
[Fact] public async Task Replace_ReservesOnlyGrowthOnOriginalAllocation()
// File 100B trên phần A (Google). Có thêm phần B (OneDrive) rỗng ưu tiên FIFO hơn.
// Begin thay phiên bản 150B → session.QuotaAllocationId == A, A.UsedBytes tăng 50, B không đổi.

[Fact] public async Task Replace_Smaller_ReleasesDifferenceOnComplete()
// 100B → 60B: sau Complete A.UsedBytes giảm 40 so với trước Begin.

[Fact] public async Task Replace_ThenPurge_RestoresAllCountersToPreUploadValues()
// Ghi các bộ đếm (A + chuỗi cha, UserStorageQuota, Department.UsedBytes, Tenant.StorageUsedBytes) trước lần upload đầu;
// upload 100B → thay 150B → purge → tất cả bằng giá trị ban đầu.

[Fact] public async Task Replace_WhenOriginalChainFull_FailsWithReplaceNoRoom_EvenIfOtherProviderHasRoom()
// UploadQuotaExceededException với message QuotaMessages.ReplaceNoRoom; không session nào được tạo.

[Fact] public async Task Replace_FileWithoutAllocation_RejectedWithReplaceNoAllocation()
// BusinessRuleException(QuotaMessages.ReplaceNoAllocation).

[Fact] public async Task Replace_WhenOwnerLocked_RejectedWithLocked()

[Fact] public async Task Abort_ReleasesQuotaReservedBytesFromAllocation()
// Thay 100B→150B rồi Abort → A.UsedBytes về đúng 100.
```

Integration test:
```csharp
[Fact] public async Task ExpiredSessionWithAllocation_ReleasesAllocationChainAndAggregates()
```

- [ ] **Step 2: Chạy, xác nhận FAIL** (phần được chọn là B; reserve toàn bộ 150B).

- [ ] **Step 3: Cài đặt `BeginAsync`**
  - Khi `ReplaceFileId` có giá trị:
    - nạp file cũ;
    - `QuotaAllocationId == null` → ném `BusinessRuleException(QuotaMessages.ReplaceNoAllocation)`;
    - `IsUploadLockedAsync(driveRef)` → ném `UploadQuotaExceededException(QuotaMessages.Locked)`;
    - `allocation` = phần của file cũ (**không** gọi `PickAsync`);
    - provider = `old.StorageProviderId`, phải đang hoạt động.
  - Mọi trường hợp: reserve `logicalReservation` (= `max(0, SizeBytes − previousSize)`, đã tính sẵn) thay vì `SizeBytes`: `quota.ReserveAllocationAsync(allocation.Id, logicalReservation, ct, providerReservation)`.
  - Khi thay phiên bản mà reserve ném `UploadQuotaExceededException` với message `Locked` hoặc `NoPart` → ném lại với `QuotaMessages.ReplaceNoRoom`.

- [ ] **Step 4: Cài đặt `CompleteAsync` / `AbortAsync` / recovery worker**
  - `CompleteAsync` khi có `QuotaAllocationId`: `refund = QuotaReservedBytes + PreviousSizeBytes − head.SizeBytes`.
    - `refund > 0` → `ReleaseAllocationAsync(allocId, refund, token, refund)`;
    - `refund < 0` → `ReserveAllocationAsync(allocId, −refund, token, −refund)`.
    - `file.QuotaAllocationId` giữ nguyên.
  - `AbortAsync` và `MultipartUploadRecoveryWorker`: khi có `QuotaAllocationId`, gọi `ReleaseAllocationAsync(id, QuotaReservedBytes, ct, ProviderReservedBytes)`; nếu không có thì giữ `ReleaseAsync` cũ.

- [ ] **Step 5: Chạy `MultipartReplaceQuotaTests`, `DirectCloudUploadTests`, `UploadFlowTests` và integration test.** Expected PASS.

- [ ] **Step 6: Commit** `fix(upload): thay phiên bản chỉ tính phần chênh lệch trên đúng phần quota của tệp`

---

### Task 5: Dung lượng thật của tài khoản lưu trữ (Phần D.1, D.4)

**Files:**
- Modify: `src/CleanArchCqrs.Domain/Entities/StorageProvider.cs`: thêm `public long ExternalUsedBytes { get; set; }`. Comment một dòng: `UsedCapacityBytes` = dung lượng do hệ thống lưu.
- Modify: `src/CleanArchCqrs.Application/Features/Quota/Allocation/ProviderCapacity.cs`
- Modify:
  - `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/ConnectStorageProvider/ConnectStorageProviderCommand.cs`
  - `.../ExchangeOneDriveCode/ExchangeOneDriveCodeCommand.cs`
  - `.../UpdateStorageProvider/UpdateStorageProviderCommand.cs`
- Modify: `src/CleanArchCqrs.Application/Features/Files/Commands/UploadFile/UploadQuota.cs` (kiểm tra dung lượng tài khoản trong `ReserveAllocationCoreAsync`)
- Modify:
  - `src/CleanArchCqrs.Application/Features/SystemAdmin/DTOs/StorageProviderDto.cs`;
  - query đang map DTO này;
  - `GetStorageProviderAvailableQuotaQuery.cs`.
- Migration: `AddStorageProviderExternalUsedBytes`
- Test: Create `tests/CleanArchCqrs.Tests/Quota/Allocation/ProviderCapacityTests.cs`

**Interfaces:**
- Produces trong `ProviderCapacity`:
  - `static long AvailableForGrant(StorageProvider p, long grantedToTenants)` = `max(0, cap − p.ExternalUsedBytes − grantedToTenants)`
  - `static long RealFreeBytes(StorageProvider p)` = `max(0, cap − p.ExternalUsedBytes − p.UsedCapacityBytes)`
  - `static long ExternalUsedFrom(long reportedUsedBytes, long systemUsedBytes)` = `max(0, reported − system)`
  - `const long FullRecoveryThresholdBytes = 1L << 30`
  - `cap` giữ quy tắc cũ: `TotalCapacityBytes > 0 ? TotalCapacityBytes : DefaultCapacityBytes`.
- Produces DTO: `StorageProviderDto` thêm `long ExternalUsedBytes`, `long SystemUsedBytes` (= `UsedCapacityBytes`), `long AvailableToGrantBytes`.

- [ ] **Step 1: Viết test**

```csharp
[Fact] public void AvailableForGrant_500Total_10External_Is490_ThenZeroAfterGranting490()
[Fact] public void AvailableForGrant_DoesNotCountSystemUsage()   // System 100 đã nằm trong phần đã cấp
[Fact] public void ExternalUsedFrom_NeverNegative()
[Fact] public async Task GrantTenant_MoreThanRealAvailable_Rejected()
// Provider 500GB External 10GB; GrantAsync(Tenant, 491GB, providerId) → BusinessRuleException.
[Fact] public async Task ReserveAllocation_WhenProviderRealSpaceInsufficient_ThrowsProviderFull()
// Total 1000, External 900, System 50, reserve 60 → UploadQuotaExceededException(QuotaMessages.ProviderFull),
// không bộ đếm nào thay đổi.
[Fact] public async Task ConnectProvider_SetsExternalFromReportedUsage_SystemUsedZero()
```

- [ ] **Step 2: Chạy, xác nhận FAIL.**

- [ ] **Step 3: Cài đặt**
  - Đổi các hàm `ProviderCapacity` theo Interfaces.
  - Connect / ExchangeOneDriveCode: `UsedCapacityBytes = 0`, `ExternalUsedBytes = quota.UsedCapacityBytes`.
  - Update: `TotalCapacityBytes = quota.TotalCapacityBytes`, `ExternalUsedBytes = ExternalUsedFrom(quota.UsedCapacityBytes, provider.UsedCapacityBytes)`, `LastSyncAt = UtcNow`.
  - Reserve trên provider khi `TotalCapacityBytes > 0`: conditional `p.UsedCapacityBytes + p.ExternalUsedBytes <= p.TotalCapacityBytes - charge`, thất bại thì ném `ProviderFull`. Đặt **trước** các cập nhật khác trong reserve để không cần hoàn tác.
  - DTO mapping.
  - `StorageProviderAvailableQuotaDto`: `CloudUsedBytes = External + System`, `CloudFreeBytes = RealFreeBytes`.
  - Tạo migration.

- [ ] **Step 4: Chạy `ProviderCapacityTests`, `QuotaAllocationServiceTests`, `UploadFlowTests`.** Expected PASS.

- [ ] **Step 5: Commit** `fix(storage): tách dung lượng dùng ngoài hệ thống, không cấp quota vượt dung lượng thật`

---

### Task 6: API đọc thông báo

**Files:**
- Create: `src/CleanArchCqrs.Domain/Enums/NotificationType.cs`: `General = 0, QuotaRequest = 1, QuotaLocked = 2, QuotaUnlocked = 3, StorageProviderAlert = 4`
- Modify:
  - `src/CleanArchCqrs.Domain/Entities/Notification.cs`: thêm `NotificationType Type`;
  - `src/CleanArchCqrs.Infrastructure/Persistence/Configurations/NotificationConfiguration.cs`: `HasConversion<string>().HasMaxLength(32)`, default `General`, index `(RecipientUserId, IsRead, CreatedAt)`.
- Modify: `src/CleanArchCqrs.Infrastructure/Services/QuotaNotificationService.cs` (`CreateInAppNotificationAsync` set `Type = QuotaRequest`)
- Create trong `src/CleanArchCqrs.Application/Features/Notifications/`:
  - `DTOs/NotificationDto.cs`;
  - `Queries/GetMyNotifications/GetMyNotificationsQuery.cs` (+Handler);
  - `Queries/GetMyUnreadNotificationCount/...`;
  - `Commands/MarkNotificationRead/...`;
  - `Commands/MarkAllNotificationsRead/...`.
- Create: `src/CleanArchCqrs.API/Controllers/NotificationsController.cs` (`[Authorize]`, route `api/notifications`, theo mẫu `QuotaRequestsController`)
- Migration: `AddNotificationType`
- Test: Create `tests/CleanArchCqrs.Tests/Notifications/NotificationHandlersTests.cs`

**Interfaces:**
- `public record NotificationDto(Guid Id, string Title, string Content, string Type, bool IsRead, DateTime CreatedAt, DateTime? ReadAt);`
- `public record GetMyNotificationsQuery(int PageNumber = 1, int PageSize = 20) : IRequest<Result<PagedResult<NotificationDto>>>;` (PageSize kẹp 1–50, mới nhất trước)
- `public record GetMyUnreadNotificationCountQuery : IRequest<Result<int>>;`
- `public record MarkNotificationReadCommand(Guid NotificationId) : IRequest<Result<bool>>;` (thông báo của người khác hoặc không tồn tại → `Failure("Không tìm thấy thông báo.")`)
- `public record MarkAllNotificationsReadCommand : IRequest<Result<int>>;`
- Mọi handler lấy người gọi từ `ICurrentUserService.UserId`.

- [ ] **Step 1: Viết test**

```csharp
[Fact] public async Task GetMy_ReturnsOnlyCallersNotifications_NewestFirst_Paged()
[Fact] public async Task GetMy_PageSizeClampedTo50()
[Fact] public async Task UnreadCount_CountsOnlyCallersUnread()
[Fact] public async Task MarkRead_OtherUsersNotification_FailsAndUnchanged()
[Fact] public async Task MarkRead_SetsIsReadAndReadAt()
[Fact] public async Task MarkAllRead_ReturnsCount_AndDoesNotDelete()
```

- [ ] **Step 2: Chạy, xác nhận FAIL (chưa biên dịch).**
- [ ] **Step 3: Cài đặt theo Interfaces; tạo migration.**
- [ ] **Step 4: Chạy `NotificationHandlersTests` và `QuotaNotificationServiceTests`.** Expected PASS.
- [ ] **Step 5: Commit** `feat(notifications): API xem lại và đánh dấu đã đọc thông báo`

---

### Task 7: Bảng ghi nhận khoá, nội dung thông báo, gửi thông báo

**Files:**
- Create: `src/CleanArchCqrs.Domain/Entities/QuotaLockNotice.cs`, `src/CleanArchCqrs.Domain/Enums/LockSubjectKind.cs`, `src/CleanArchCqrs.Domain/Enums/LockNoticeReason.cs`
- Create: `src/CleanArchCqrs.Infrastructure/Persistence/Configurations/QuotaLockNoticeConfiguration.cs`
- Modify: `IApplicationDbContext`, `AppDbContext` (`DbSet<QuotaLockNotice> QuotaLockNotices`)
- Create: `src/CleanArchCqrs.Application/Features/Quota/Locking/QuotaLockMessageBuilder.cs`
- Create: `src/CleanArchCqrs.Application/Common/Interfaces/ISystemNotifier.cs`, `src/CleanArchCqrs.Infrastructure/Services/SystemNotifier.cs`
- Modify: `IEmailService` + `src/CleanArchCqrs.Infrastructure/Services/EmailService.cs` (method mới)
- Migration: `AddQuotaLockNotices`
- Test: Create `tests/CleanArchCqrs.Tests/Quota/Locking/QuotaLockMessageBuilderTests.cs`, `SystemNotifierTests.cs`

**Interfaces:**
- `enum LockSubjectKind { Tenant, Department, DepartmentShared, User, StorageProvider }`
- `enum LockNoticeReason { TotalLocked, EffectiveLocked, ProviderShort, ProviderFull }`
- `class QuotaLockNotice : BaseEntity { Guid? TenantId; LockSubjectKind SubjectKind; Guid SubjectId; LockNoticeReason Reason; }`, unique index `(SubjectKind, SubjectId, Reason)`.
- `Task IEmailService.SendSystemNotificationAsync(string toEmail, string recipientName, string title, string content, CancellationToken cancellationToken = default)`
- `Task ISystemNotifier.NotifyAsync(IReadOnlyCollection<User> recipients, string title, string content, NotificationType type, CancellationToken ct)`:
  - một dòng `Notification` (InApp) cho mỗi người nhận, một `SaveChangesAsync`;
  - sau đó gửi email best-effort, lỗi chỉ ghi log.
- `record LockMessageInput(LockSubjectKind Kind, LockNoticeReason Reason, string SubjectName, long QuotaBytes, long UsedBytes, string? Prefix = null)`
- `static (string Title, string Content) QuotaLockMessageBuilder.Locked(LockMessageInput i)` / `.Unlocked(LockMessageInput i)` / `.OverAllocated(string departmentName, IReadOnlyList<string> userNames)` / `.ProviderShort(string providerName, long realFreeBytes, long promisedUnusedBytes)` / `.ProviderFull(string providerName, long realFreeBytes)` / `.ProviderRecovered(string providerName)`

**Nội dung cố định** (`{scope}`, `{Scope}` lấy theo `Kind`):

| Kind | `{scope}` | Người quản lý (khi thu hồi về 0) |
|---|---|---|
| User | `dung lượng cá nhân` | `Trưởng phòng` |
| DepartmentShared | `Kho chung phòng {SubjectName}` | `Trưởng phòng` |
| Department | `phòng {SubjectName}` | `Quản trị viên tổ chức` |
| Tenant | `tổ chức {SubjectName}` | `Quản trị viên hệ thống` |

- Locked, title: `Đã tạm khoá tải lên: {scope}`
- Locked + TotalLocked, `QuotaBytes > 0`: `{Prefix}Hạn mức của {scope} đã bị giảm còn {Q}, trong khi đang dùng {U}. Cần xoá hẳn ít nhất {N} để tải lên lại. Lưu ý: tệp trong thùng rác vẫn được tính, hãy dọn thùng rác.`
  - `Q`, `U` dùng `ByteFormatter.Format`;
  - `N` = `U − Q + 1`, định dạng như `ByteFormatter` nhưng **làm tròn lên** ở chữ số thập phân cuối.
- Locked + TotalLocked, `QuotaBytes == 0`: `{Prefix}Hạn mức của {scope} đã bị thu hồi toàn bộ. Vui lòng liên hệ {người quản lý} để được cấp lại.`
- Locked + EffectiveLocked: `Hạn mức của bạn vẫn còn nhưng phòng hiện không còn chỗ trống trên các kho lưu trữ để bạn tải lên. Trưởng phòng đã được thông báo.`
- Unlocked: title `Đã có thể tải lên lại: {scope}`, content `{Scope} đã có thể tải lên tệp trở lại.`
- OverAllocated: title `Phòng {dept} đang chia vượt dung lượng`, content `Những người sau hiện không tải lên được dù hạn mức còn: {tên, cách nhau bằng dấu phẩy}. Hãy giảm phần chưa dùng của ai đó hoặc xin thêm hạn mức từ Quản trị viên tổ chức.` (Không ghi tên tài khoản lưu trữ: DepartmentAdmin không được thấy provider, mục 6.6 spec 10-28.)
- ProviderShort: title `Tài khoản lưu trữ {name} sắp thiếu dung lượng`, content `Dung lượng thật còn trống {free} ít hơn phần hạn mức đã cấp nhưng chưa dùng {promised}.`
- ProviderFull: title `Tài khoản lưu trữ {name} đã đầy`, content `Dung lượng thật còn trống {free}. Người dùng không tải lên được vào tài khoản này.`
- ProviderRecovered: title `Tài khoản lưu trữ {name} đã ổn trở lại`, content `Dung lượng thật của tài khoản đã đủ để tiếp tục lưu tệp.`

- [ ] **Step 1: Viết test builder**

```csharp
[Fact] public void Locked_Total_ContainsQuotaUsedNeedAndTrashHint()
// Q = 10GB, U = 12GB → content chứa ByteFormatter.Format(Q), ByteFormatter.Format(U), "xoá hẳn", "thùng rác".
[Fact] public void Locked_UsedEqualsQuota_NeedIsOneByteRoundedUp()      // N hiển thị > 0, không phải "0 B"
[Fact] public void Locked_ZeroQuota_UsesRevokedWording_NoDeleteHint()  // chứa "thu hồi toàn bộ", không chứa "xoá hẳn"
[Fact] public void Locked_WithPrefix_PrefixFirst()
[Theory] /* 4 Kind */ public void Scope_MatchesTable(...)
[Fact] public void OverAllocated_ListsNames_NoProviderName()
```

Test notifier:
```csharp
[Fact] public async Task Notify_CreatesInAppRowPerRecipient_WithType()
[Fact] public async Task Notify_EmailThrows_RowsStillSaved_NoException()
```

- [ ] **Step 2: Chạy, xác nhận FAIL.**
- [ ] **Step 3: Cài đặt; tạo migration.**
- [ ] **Step 4: Chạy hai lớp test.** Expected PASS.
- [ ] **Step 5: Commit** `feat(quota): nội dung và kênh gửi thông báo khoá/mở khoá`

---

### Task 8: Cảnh báo SystemAdmin và đọc lại dung lượng thật định kỳ (Phần D.2, D.3)

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/SystemAdmin/Services/IStorageProviderAlertMonitor.cs`, `StorageProviderAlertMonitor.cs` (đăng ký scoped trong `ApplicationServiceExtensions`)
- Create: `src/CleanArchCqrs.Infrastructure/Workers/StorageCapacitySyncWorker.cs` (đăng ký `AddHostedService` cạnh `TrashPurgeWorker`, `DependencyInjection.cs:136`)
- Modify: `GrantTenantStorageQuotaCommand` handler (sau commit gọi `ReevaluateAsync(request.StorageProviderId)`) và `ReduceTenantStorageQuotaCommand` handler (sau commit gọi `ReevaluateAsync` cho từng provider có phần bị bớt, lấy từ `QuotaAllocationChange.TouchedAllocationIds`)
- Modify: `DriveTrashService` (Purge*) và `FileMutationService` (nhánh `Purging`): sau khi trả quota, gọi `ReevaluateAsync(file.StorageProviderId)` cho mỗi provider khác nhau
- Test: Create `tests/CleanArchCqrs.Tests/SystemAdmin/StorageProviderAlertMonitorTests.cs`, `tests/CleanArchCqrs.Tests/SystemAdmin/StorageCapacitySyncWorkerTests.cs`

**Interfaces:**
- `Task IStorageProviderAlertMonitor.ReevaluateAsync(Guid providerId, CancellationToken ct)`:
  - **Short**: đúng khi `RealFreeBytes < promisedUnused`, với `promisedUnused` = Σ `max(0, Granted − Used)` các phần `Tenant` trên provider. Chưa có notice thì tạo notice + gửi `ProviderShort`. Đã có notice mà điều kiện hết thì xoá + gửi `ProviderRecovered`.
  - **Full**: chỉ xử lý **kết thúc**. Có notice `ProviderFull` và `RealFreeBytes >= FullRecoveryThresholdBytes` → xoá + gửi `ProviderRecovered`.
- `Task IStorageProviderAlertMonitor.ReportFullAsync(Guid providerId, CancellationToken ct)`: chưa có notice `ProviderFull` thì tạo + gửi `ProviderFull`.
- Người nhận: mọi user đang hoạt động có role `SystemAdmin`. Notice: `SubjectKind = StorageProvider`, `TenantId = null`.
- Tạo notice: thêm dòng rồi `SaveChangesAsync`. Gặp `DbUpdateException` (trùng unique) thì coi như đã có, **không gửi**. Chỉ gửi sau khi lưu thành công.
- `public async Task<int> StorageCapacitySyncWorker.ProcessAsync(CancellationToken ct)`:
  - với mỗi provider `IsActive`: `CreateService(provider).GetProviderQuotaAsync`;
  - cập nhật `TotalCapacityBytes`, `ExternalUsedBytes = ExternalUsedFrom(reported, provider.UsedCapacityBytes)`, `LastSyncAt`;
  - lưu, gọi `ReevaluateAsync`;
  - lỗi từng provider chỉ ghi log;
  - trả số provider đã cập nhật.
  - Chu kỳ `PeriodicTimer(TimeSpan.FromHours(1))`, cùng mẫu `TrashPurgeWorker`.

- [ ] **Step 1: Viết test**

```csharp
[Fact] public async Task Reevaluate_RealFreeBelowPromised_NotifiesSystemAdminsOnce()      // gọi 2 lần → 1 thông báo
[Fact] public async Task Reevaluate_ShortResolved_SendsRecoveredOnce_AndDeletesNotice()
[Fact] public async Task ReportFull_Twice_NotifiesOnce()
[Fact] public async Task Reevaluate_FullEndsOnlyAtOneGiBFree()   // free 1GiB−1 vẫn giữ; ≥1GiB gửi Recovered
[Fact] public async Task Notifications_OnlyToActiveSystemAdmins()
[Fact] public async Task Worker_UpdatesExternalFromReported_AndLastSync()
// reported used 30GB, system 20GB → External 10GB.
[Fact] public async Task Worker_OneProviderThrows_OthersStillUpdated()
```

- [ ] **Step 2: Chạy, xác nhận FAIL.**
- [ ] **Step 3: Cài đặt và nối các điểm gọi.**
- [ ] **Step 4: Chạy hai lớp test + `DriveTrashTests`.** Expected PASS.
- [ ] **Step 5: Commit** `feat(storage): đọc lại dung lượng thật định kỳ và cảnh báo SystemAdmin`

---

### Task 9: Dung lượng còn upload được (2.6) và bỏ qua tài khoản đã đầy khi chọn phần

**Files:**
- Modify: `src/CleanArchCqrs.Application/Features/Quota/Allocation/QuotaAllocationPlanner.cs` (`UploadCandidate`, `PickForUpload`)
- Modify: `IQuotaPlacementService.cs`, `QuotaPlacementService.cs`
- Modify:
  - `src/CleanArchCqrs.Application/Features/Users/DTOs/PersonalStorageQuotaDto.cs` + `GetMyStorageQuotaQueryHandler.cs`;
  - `src/CleanArchCqrs.Application/Features/DepartmentAdmin/DTOs/DepartmentSharedQuotaDto.cs` + `GetDepartmentSharedQuotaQuery` handler.
- Test: `tests/CleanArchCqrs.Tests/Quota/Allocation/QuotaAllocationPlannerTests.cs`, `QuotaPlacementServiceTests.cs`

**Interfaces:**
- `UploadCandidate` thêm tham số cuối `long ProviderRealFreeBytes`. `PickForUpload` chỉ chọn phần có `ProviderActive && chainFree >= size && ProviderRealFreeBytes >= size`.
- `Task<long> IQuotaPlacementService.GetUploadableBytesAsync(DriveRef drive, CancellationToken ct)`:
  - `0` nếu bất kỳ cấp nào (chủ Drive, Department, Tenant) có `used >= quota`;
  - ngược lại = `min(levelRoom, max(bestExisting, rehomePotential))`, với:
    - `levelRoom` = min của `quota − used` ở ba cấp;
    - `bestExisting` = max `max(0, chainFree)` của các phần chủ Drive trên provider đang hoạt động;
    - `rehomePotential` do Task 10 tính (Task 9 tạm dùng `0`, Task 10 thay).
  - **Không** xét dung lượng thật của provider (spec 2.6).
- `PickAsync` thêm hai điều kiện:
  - sau kiểm tra khoá, nếu `used + size > quota` ở bất kỳ cấp nào → ném `QuotaMessages.Locked`;
  - khi không chọn được phần nào và **có** phần bị loại **chỉ vì** `ProviderRealFreeBytes < size` → gọi `IStorageProviderAlertMonitor.ReportFullAsync(providerId)` cho từng provider đó rồi ném `QuotaMessages.ProviderFull`. Ngược lại ném `QuotaMessages.NoPart`.
- `PersonalStorageQuotaDto` thêm tham số cuối `long UploadableBytes`. `DepartmentSharedQuotaDto` thêm `public long UploadableBytes { get; set; }`.

- [ ] **Step 1: Viết test**

```csharp
[Fact] public void PickForUpload_SkipsPartWhoseProviderRealSpaceInsufficient()   // planner
[Fact] public async Task Pick_TenantNearlyFull_FileDoesNotFit_RejectedLocked()
// Tenant quota 100GB used 99GB, chuỗi OneDrive còn 10GB, file 10GB → QuotaMessages.Locked.
[Fact] public async Task Uploadable_TenantNearlyFull_IsOneGiB()
[Fact] public async Task Uploadable_AnyLevelLocked_IsZero()
[Fact] public async Task Pick_CurrentProviderFull_OtherExistingPartFits_PicksOther_AndReportsFull()
[Fact] public async Task Pick_OnlyProviderFull_ThrowsProviderFull_AndReportsFull()
[Fact] public async Task GetMyQuota_ReturnsUploadableBytes()
```

- [ ] **Step 2: Chạy, xác nhận FAIL.**
- [ ] **Step 3: Cài đặt** (dùng `ProviderCapacity.RealFreeBytes` của Task 5).
- [ ] **Step 4: Chạy `QuotaAllocationPlannerTests`, `QuotaPlacementServiceTests`, `FileUploadSecurityTests`, `SharedDriveUploadPermissionTests`.** Expected PASS.
- [ ] **Step 5: Commit** `feat(quota): tính dung lượng còn tải lên được và bỏ qua kho lưu trữ đã đầy`

---

### Task 10: Tự chuyển quota sang tài khoản lưu trữ khác khi upload file mới (2.4)

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/Quota/Allocation/IQuotaRehomeService.cs`, `QuotaRehomeService.cs` (đăng ký scoped)
- Modify: `QuotaPlacementService.cs` (`PickAsync` gọi rehome trước khi ném `NoPart`/`ProviderFull`; `GetUploadableBytesAsync` dùng `rehomePotential`)
- Test: Create `tests/CleanArchCqrs.Tests/Quota/Allocation/QuotaRehomeTests.cs`, `tests/CloudDms.IntegrationTests/Quota/QuotaRehomeConcurrencyIntegrationTests.cs`

**Interfaces:**
- `Task<QuotaAllocation?> IQuotaRehomeService.TryRehomeAsync(DriveRef drive, long sizeBytes, CancellationToken ct)`. Trả về phần lá (đã lưu) để upload, hoặc `null`.
- `Task<long> IQuotaRehomeService.GetRehomePotentialAsync(DriveRef drive, CancellationToken ct)`.
- Chủ Drive: `(User, userId)` hoặc `(DepartmentShared, deptId)`. Cấp cha luôn là `(Department, deptId)`.

**Thuật toán** (spec 2.4):
1. **Nguồn:** các phần lá của chủ Drive, mỗi phần có `sourceFree = max(0, Granted − Used)`. Nếu Σ `sourceFree < size` thì trả `null`.
2. **Đích:** các phần `Department` của phòng trên provider `IsActive` thoả **đủ cả ba** điều kiện:
   - `Granted − AllocatedToChildren ≥ size`;
   - `chainFree(phần đó lên Tenant) ≥ size`;
   - `ProviderCapacity.RealFreeBytes ≥ size`.
   
   Chọn phần đầu theo FIFO `(RootCreatedAt, CreatedAt, Id)`. Không tạo phần `Department` mới. Không có đích thì trả `null`.
3. **Bớt** đúng `size` từ các phần nguồn theo thứ tự ngược FIFO, mỗi phần tối đa `sourceFree`. Với mỗi lát: `leaf.Granted −= s`, `leafParent.AllocatedToChildren −= s`, tăng `Version` cả hai.
4. **Cộng** `size` vào phần lá của chủ Drive có `ParentAllocationId == đích.Id`. Chưa có thì tạo như `GrantSubAsync`: cùng `StorageProviderId`, `RootAllocationId` của đích. `đích.AllocatedToChildren += size`. Tổng của chủ Drive không đổi, **không** gọi `SyncAggregateAsync`.
5. **Lưu** trong `CreateExecutionStrategy()` + transaction `Serializable` + `SaveChangesAsync`. Gặp `DbUpdateConcurrencyException` thì `ChangeTracker.Clear()` và trả `null`.

   *Ghi chú:* spec 2.4 yêu cầu chuyển và reserve cùng một giao dịch. Plan chọn lưu việc chuyển riêng và dựa vào `Version` để chỉ một bên thắng. Nếu reserve sau đó thất bại, quota đã chuyển vẫn ở tài khoản mới; tổng không đổi nên vô hại, cùng tinh thần quyết định "chuyển là vĩnh viễn" của spec. Điều này đáp ứng yêu cầu "đúng một bên thắng" mà không phải dời việc chọn phần vào trong transaction upload.
6. `GetRehomePotentialAsync` = `min(Σ sourceFree, max over đích hợp lệ theo quota (bỏ qua dung lượng thật) của min(Granted − AllocatedToChildren, chainFree))`.

- [ ] **Step 1: Viết test (InMemory)**

```csharp
[Fact] public async Task Rehome_GoogleChainFull_OneDriveDeptHasUnallocated_UploadGoesToOneDrive_TotalUnchanged()
// Dept: Google part (Granted 4, Used 4), OneDrive part (Granted 4, AllocatedToChildren 0).
// A: Google leaf Granted 6, Used 4. Pick(A, 1GB) → leaf OneDrive mới Granted 1GB;
// A Google leaf Granted 5; tổng A == 6; Dept Google AllocatedToChildren giảm 1; Dept OneDrive tăng 1.
[Fact] public async Task Rehome_OneDriveAllocatedToB_Rejected_BUnchanged()
[Fact] public async Task Rehome_DeptHasNoPartOnOtherProvider_NoDeptPartCreated_Rejected()
[Fact] public async Task Rehome_OwnerAlreadyHasLeafOnTarget_GrowsExistingLeaf_NoNewRow()   // Review Focus 5
[Fact] public async Task Rehome_TargetProviderRealSpaceInsufficient_NotChosen()
[Fact] public async Task Rehome_OwnerTotalInsufficient_RejectedWithoutChanges()
[Fact] public async Task Uploadable_IncludesRehomePotential()
// cùng seed test đầu: GetUploadableBytesAsync(A) == 2GB.
[Fact] public async Task SharedDrive_RehomesLikeUser()
```

Integration (MySQL):
```csharp
[Fact] public async Task TwoConcurrentRehomes_ForLastUnallocatedSpace_ExactlyOneSucceeds()
// Dept OneDrive còn đúng 1GB chưa chia; A và C cùng TryRehomeAsync 1GB song song
// → đúng một kết quả khác null; Dept OneDrive AllocatedToChildren == Granted.
```

- [ ] **Step 2: Chạy, xác nhận FAIL.**
- [ ] **Step 3: Cài đặt; nối vào `PickAsync` và `GetUploadableBytesAsync`.**
- [ ] **Step 4: Chạy `QuotaRehomeTests`, `QuotaPlacementServiceTests`, `UploadFlowTests`, integration test.** Expected PASS.
- [ ] **Step 5: Commit** `feat(quota): tự chuyển quota sang kho lưu trữ khác khi kho hiện tại hết chỗ`

---

### Task 11: Phát hiện khoá/mở khoá và gửi thông báo (Phần C), nối mọi điểm gọi

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/Quota/Locking/IQuotaLockMonitor.cs`, `QuotaLockMonitor.cs` (đăng ký scoped)
- Modify (gọi monitor **sau commit**):
  - `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/ReduceTenantStorageQuota/ReduceTenantStorageQuotaCommand.cs`
  - `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/AllocateDepartmentStorageQuota/AllocateDepartmentStorageQuotaCommand.cs`
  - `src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/AllocateUserStorageQuota/AllocateUserStorageQuotaCommandHandler.cs`
  - `src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/AllocateDepartmentSharedQuota/AllocateDepartmentSharedQuotaCommand.cs`
  - `src/CleanArchCqrs.Application/Features/Quota/Commands/DecideQuotaRequest/DecideQuotaRequestCommandHandler.cs`
  - `src/CleanArchCqrs.Infrastructure/Workers/QuotaGrantExpiryWorker.cs`
  - `src/CleanArchCqrs.Application/Features/UserLifecycle/Commands/OffboardEmployee/OffboardEmployeeCommandHandler.cs`
  - `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/OffboardDepartmentAdmin/OffboardDepartmentAdminCommandHandler.cs`
  - `QuotaRehomeService.cs` (sau khi chuyển thành công)
  - `DriveTrashService.cs` (`PurgeFolderAsync`, `PurgeFileAsync`), `FileMutationService.cs` (nhánh `Purging`)
- Test: Create `tests/CleanArchCqrs.Tests/Quota/Locking/QuotaLockMonitorTests.cs`, `tests/CleanArchCqrs.Tests/Quota/Locking/QuotaLockWiringTests.cs`

**Interfaces:**
```csharp
public sealed record QuotaOwnerRef(QuotaOwnerKind Kind, Guid OwnerId);
public sealed record LockReevaluation(
    Guid TenantId,
    Guid? DepartmentId,                       // null = toàn Tenant cho bước 3
    IReadOnlyList<QuotaOwnerRef> NewLockCandidates,
    bool AllowNewEffectiveLocks,
    string? LockNoticePrefix = null);
public sealed record LockReevaluationResult(IReadOnlySet<Guid> LockNotifiedUserIds);
Task<LockReevaluationResult> IQuotaLockMonitor.ReevaluateAsync(LockReevaluation request, CancellationToken ct);
```
- Consumes:
  - `ISystemNotifier`, `QuotaLockMessageBuilder` (Task 7);
  - `IQuotaPlacementService.GetUploadableBytesAsync` (Task 9/10);
  - `QuotaLockNotices`.

**Quy tắc `ReevaluateAsync`** (đọc số tổng: Tenant `StorageQuotaBytes/StorageUsedBytes`, Department `QuotaBytes/UsedBytes`, Shared `SharedQuotaBytes/SharedUsedBytes`, User `UserStorageQuota`; "khoá theo tổng" = `used >= quota`):
1. **Mở khoá**, luôn chạy, quét toàn Tenant: với mỗi notice `TotalLocked`/`EffectiveLocked` có `TenantId` của request, nếu điều kiện không còn đúng thì xoá notice, gửi `Unlocked` (type `QuotaUnlocked`) cho người nhận theo bảng 4.2 spec, **tính tại thời điểm này**.
2. **Khoá theo tổng:** với mỗi `NewLockCandidates`, nếu đang khoá theo tổng và chưa có notice thì tạo notice rồi gửi `Locked` (type `QuotaLocked`, `Prefix = LockNoticePrefix`).
3. **Khoá thực tế**, chỉ khi `AllowNewEffectiveLocks`: với mỗi chủ Drive trong phạm vi (user đang hoạt động thuộc phòng, và Kho chung của phòng; phạm vi là `DepartmentId`, hoặc mọi phòng của Tenant):
   - điều kiện: không cấp nào khoá theo tổng, `GetUploadableBytesAsync == 0`, chưa có notice;
   - tạo notice `EffectiveLocked` và gửi cho chủ Drive (User → chính họ; Shared → các DepartmentAdmin của phòng);
   - mỗi phòng có ít nhất một khoá thực tế mới thì gửi **một** `OverAllocated` cho các DepartmentAdmin đang hoạt động của phòng đó, liệt kê tên.
- Người nhận theo bảng 4.2 spec, chỉ user `IsActive`, không loại trừ người thực hiện.
- Tạo notice trước, `SaveChangesAsync`. Gặp `DbUpdateException` (trùng) thì bỏ qua, không gửi.
- Bắt mọi exception, ghi log, trả `LockReevaluationResult` rỗng.

**Điểm gọi** (sau commit):

| Nơi | `DepartmentId` | `NewLockCandidates` | `AllowNewEffectiveLocks` |
|---|---|---|---|
| ReduceTenantStorageQuota | `null` | `[Tenant tenantId]` | true |
| AllocateDepartmentStorageQuota | deptId | `[Department deptId]` | true |
| AllocateUserStorageQuota | deptId | `[User userId]` | true |
| AllocateDepartmentSharedQuota | deptId | `[DepartmentShared deptId]` | true |
| DecideQuotaRequest (khi đã cấp) | deptId của chủ nhận, `null` nếu chủ là Tenant | `[]` | true |
| QuotaGrantExpiryWorker (sau mỗi grant đã bớt) | deptId của chủ, hoặc `null` | `[chủ]` | true |
| OffboardEmployee / OffboardDepartmentAdmin | deptId | `[DepartmentShared deptId]` | true |
| QuotaRehomeService (thành công) | deptId | `[]` | true |
| DriveTrashService purge, FileMutationService purge | `null` | `[]` | false |

**QuotaGrantExpiryWorker:**
- truyền `LockNoticePrefix = "Hạn mức tạm thời đã hết hạn. "`;
- nếu `requester.Id ∈ LockNotifiedUserIds` thì **bỏ** lời gọi `NotifyQuotaGrantExpiredAsync` (dòng 212) cho người đó.

- [ ] **Step 1: Viết test `QuotaLockMonitorTests`** (InMemory, mock `ISystemNotifier`, ghi lại người nhận + title)

```csharp
[Fact] public async Task DeptReducedBelowUsed_NotifiesAllActiveMembersIncludingDeptAdmin_NotTenantAdmin()
[Fact] public async Task TenantReducedBelowUsed_NotifiesAllActiveUsersOfTenantIncludingTenantAdmin()
[Fact] public async Task UserReduced_NotifiesOnlyThatUser()
[Fact] public async Task SharedReduced_NotifiesDeptAdmins()
[Fact] public async Task ReducedButStillHasRoom_NoNotification()
[Fact] public async Task ReducedTwice_WhileLocked_NotifiesOnce()
[Fact] public async Task AlreadyFullByOwnUploads_ThenReduced_Notified()
[Fact] public async Task ReducedToExactlyUsed_IsLocked_NeedOneByte()                 // Review Focus 2
[Fact] public async Task ReducedToZero_UsesRevokedWording()
[Fact] public async Task OwnerNeverGranted_SetTotalZero_NoNotification()            // Review Focus 3
[Fact] public async Task Purge_BelowQuota_SendsUnlockOnce_DeletesNotice()
[Fact] public async Task Purge_StillAboveQuota_NoUnlock()
[Fact] public async Task UnlockWithoutPriorLockNotice_NotSent()
[Fact] public async Task InactiveUser_NeverNotified_IncludingUnlock()               // Review Focus 4
[Fact] public async Task GrantToB_ConsumesLastRoom_AIsEffectivelyLocked_DeptAdminGetsOverAllocatedOnce()
[Fact] public async Task EffectiveLock_ClearedWhenRoomReturns_UnlockSent()
[Fact] public async Task OwnUploadFillsQuota_NoTrigger_NoNotification()            // chỉ gọi purge-type: không tạo khoá mới
[Fact] public async Task NotifierThrows_MonitorDoesNotThrow()
```

- [ ] **Step 2: Viết test `QuotaLockWiringTests`** (dùng handler thật + monitor thật + notifier mock)

```csharp
[Fact] public async Task AllocateDepartmentQuotaCommand_ReduceBelowUsed_SendsLockToMembers()
[Fact] public async Task PurgeFile_BringsUserBelowQuota_SendsUnlock()
[Fact] public async Task GrantExpiry_CausingLock_SendsSingleMergedNotificationToRequester()
[Fact] public async Task OffboardEmployee_OverQuotaUser_LocksSharedDrive_NotifiesDeptAdmin()
```

- [ ] **Step 3: Chạy, xác nhận FAIL.**
- [ ] **Step 4: Cài đặt monitor và nối các điểm gọi theo bảng.**
- [ ] **Step 5: Chạy hai lớp test cùng các test hiện có của những handler vừa sửa** (`QuotaAllocationCommandsTests`, `DecideAndRejectQuotaRequestTests`, `QuotaGrantExpiryUploadBlockTests`, `OffboardEmployeeCommandHandlerTests`, `OffboardDepartmentAdminCommandHandlerTests`, `OffboardHandoverToSharedDriveTests`, `DriveTrashTests`). Constructor đổi thì cập nhật các test dựng handler. Expected PASS.
- [ ] **Step 6: Commit** `feat(quota): thông báo khoá/mở khoá tải lên khi giảm quota hoặc xoá hẳn`

---

### Task 12: Kiểm tra toàn bộ

- [ ] **Step 1:** `dotnet build dotnet-clean-architecture-cqrs-starter.sln`. Expected: 0 lỗi.
- [ ] **Step 2:** `dotnet test tests/CleanArchCqrs.Tests` và `dotnet test tests/CloudDms.UnitTests`.
  - Expected: mọi test pass, **trừ** đúng hai test đã đỏ trước khi bắt đầu: `AccessPolicyEvaluatorTests.TenantAdminCanPurgeOnlyBinnedFiles`, `TenantAdminCanReadTenantMetadataWithoutContentAccess`. Hai test này nằm ngoài phạm vi.
  - Báo cáo tên mọi test đỏ khác.
- [ ] **Step 3:** `dotnet test tests/CloudDms.IntegrationTests --filter "FullyQualifiedName~Quota"` (cần Docker). Expected PASS. Không có Docker thì ghi rõ là chưa chạy.
- [ ] **Step 4:** Reset DB dev, chạy API. Kiểm thủ công bằng Swagger:
  - giảm quota một phòng xuống dưới mức đã dùng;
  - đăng nhập một nhân viên phòng đó: `GET api/notifications` có thông báo khoá; upload bị từ chối với `Đã vượt hạn mức lưu trữ, không thể tải lên.`;
  - xoá hẳn file đến dưới quota: có thông báo mở khoá, upload được.
