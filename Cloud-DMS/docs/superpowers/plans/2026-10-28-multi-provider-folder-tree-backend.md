# Backend: Quota đa tài khoản lưu trữ + Cây folder — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Cho phép Tenant nhận quota từ nhiều tài khoản lưu trữ, chia quota tự động xuống Department/User/Kho chung, xếp file theo phần quota "cấp trước dùng trước", và cung cấp cây folder (tạo/đổi tên/di chuyển/thùng rác 30 ngày) cho Drive cá nhân và Kho chung phòng.

**Architecture:** Bảng `QuotaAllocation` (cây phần quota, mỗi phần gắn một `StorageProvider`) là nguồn quyết định. Các số tổng cũ (`Tenant.StorageQuotaBytes`...) vẫn được giữ đồng bộ để code hiện có không vỡ. Thuật toán chia, bớt và chọn phần nằm trong một lớp thuần `QuotaAllocationPlanner`. Bảng `ExternalFolder` ánh xạ nút cây sang folder vật lý theo từng tài khoản, và folder vật lý chỉ được tạo khi cần. Folder logic giữ trong bảng `Folder` hiện có, thêm `DriveKind/DriveOwnerId`. Mọi use case đi qua MediatR Command/Query.

**Tech Stack:** .NET 8, ASP.NET Core, EF Core 8 + Pomelo MySQL, MediatR 12, FluentValidation 11, xUnit + Moq + FluentAssertions, Google.Apis.Drive.v3, Microsoft.Graph.

**Spec:** `docs/superpowers/specs/2026-10-28-multi-provider-folder-tree-design.md` (đọc kèm. Plan này chỉ ghi các quyết định, spec giữ lý do).

## Global Constraints

- Tuân thủ `CLAUDE.md`, `AGENTS.md`, `ARCHITECTURE.md`, `SECURITY.md`:
  - 4 tầng Clean Architecture
  - use case qua MediatR
  - interface tích hợp ở `Application/Common/Interfaces`
  - thông báo lỗi và tài liệu bằng **tiếng Việt**
- Không thêm NuGet package mới.
- Làm trên branch mới `feature/multi-provider-folder-tree`, tách từ `feature/request-storage-quota`.
- Commit: `AGENTS.md` §3 chỉ cho commit khi Human yêu cầu. Executor hỏi chủ dự án **một lần trước Task 1** xem có cho commit sau mỗi task không. Nếu không cho, bỏ qua các bước commit.
- Mọi thay đổi bộ đếm `UsedBytes` phải dùng conditional `ExecuteUpdateAsync`, kèm nhánh InMemory như `UploadQuota.cs` hiện có (`db.Database.IsRelational()`).
- Thay đổi `GrantedBytes/AllocatedToChildrenBytes` chạy trong transaction `IsolationLevel.Serializable` qua `CreateExecutionStrategy()` (mẫu ở `AllocateDepartmentStorageQuotaCommand.cs`).
- Thời gian giữ thùng rác: **30 ngày**, hằng số trong code, không cấu hình.
- **Lỗi nghiệp vụ phải tới được FE.** `GlobalExceptionHandlerMiddleware` chỉ trả nguyên message của `BusinessRuleException`; `InvalidOperationException` bị thay bằng "Yêu cầu không hợp lệ.", còn `UnauthorizedAccessException` thành 401 và FE sẽ tự refresh token. Vì vậy:
  - Mọi lỗi nghiệp vụ mới ném `BusinessRuleException` (lớp `sealed`, không kế thừa), hoặc handler trả `Result.Failure(message)`.
  - Từ chối truy cập Drive dùng `DriveAccessDeniedException` (Task 6), map sang **403** kèm message.
  - `UploadQuotaExceededException` hiện có giữ nguyên, vì handler upload và `FilesController` đã bắt nó.
- **Transaction cho thay đổi phân bổ.** Mọi caller của `IQuotaAllocationService` phải chạy trong `CreateExecutionStrategy()` + `BeginTransactionAsync(IsolationLevel.Serializable)`, gồm cả các handler đang dùng ReadCommitted hoặc mức mặc định: `AllocateUserStorageQuota`, `DecideQuotaRequest`, `QuotaGrantExpiryWorker`, offboard. Bắt `DbUpdateConcurrencyException` của `QuotaAllocation.Version` và trả lỗi "Hạn mức vừa được thay đổi bởi thao tác khác, vui lòng thử lại.". Deadlock MySQL (1213) đã được `EnableRetryOnFailure` thử lại.
- **Sự kiện outbox khi file đổi vị trí hoặc đổi Drive:** dùng `"DocumentPermissionsChanged"`. `DocumentIndexProcessor.cs:48` bỏ qua loại này nên không reindex toàn bộ. `IdempotencyKey` riêng cho mỗi file: `$"{operationKey}:{fileId:N}"`. Không tạo loại sự kiện mới.
- Tên folder vật lý:
  - Tenant: `{Tenant.Code}`, nằm trong `StorageProvider.RootFolderId`
  - Department: `{T}-{D}`
  - User: `{T}-{D}-{UserId}`
  - Kho chung: `{T}-{D}-shared`
  - Folder người dùng: `Folder.Id` dạng `N` (32 ký tự hex)
- Dữ liệu DB hiện có là dữ liệu test: migration chỉ đổi schema, không chuyển đổi dữ liệu. Dev reset DB rồi seed lại.
- Lệnh build: `dotnet build dotnet-clean-architecture-cqrs-starter.sln`
- Unit test: `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~<Tên lớp test>"`
- Integration test (cần Docker): `dotnet test tests/CloudDms.IntegrationTests --filter "FullyQualifiedName~<Tên lớp test>"`
- Migration: `dotnet ef migrations add <Tên> --project src/CleanArchCqrs.Infrastructure --startup-project src/CleanArchCqrs.API`

## Review Focus

1. Tên folder rỗng, chỉ có khoảng trắng, chứa `/ \ : * ? " < > |`, là `.`/`..`, hoặc dài hơn 255 ký tự: bị từ chối với thông báo "Tên thư mục không hợp lệ." (test ở Task 9).
2. Tạo folder (hoặc upload) vào một folder cha đang nằm trong thùng rác: bị từ chối với "Thư mục đích không tồn tại hoặc đã bị xoá." (test ở Task 9). Upload 0 byte đã bị chặn sẵn ở `UploadFileCommandHandler.cs:51` nên không cần xét.
3. Di chuyển folder/file vào một folder đang nằm trong thùng rác: bị từ chối (test ở Task 9).
4. Tài khoản lưu trữ `IsActive = false`:
   - Cấp thêm cho Tenant trên tài khoản đó thì báo lỗi (test ở Task 3).
   - Khi upload, phần quota trên tài khoản đó bị bỏ qua (test ở Task 2).
5. Hai lần cấp quota đồng thời cho hai Department cùng lấy từ một phần Tenant chỉ còn đủ cho một lần: tổng đã chia không vượt `GrantedBytes` của Tenant (integration test ở Task 3).

---

## Hợp đồng API (Task 4, 6, 7, 9, 10 định nghĩa; plan FE dùng)

| Method + route | Body / query | Trả về |
|---|---|---|
| `GET api/admin/tenants/{tenantId}/quota` | | `TenantStorageQuotaDto` (thêm `Allocations: TenantQuotaAllocationDto[]`, bỏ 3 trường `StorageProvider*`) |
| `POST api/admin/tenants/{tenantId}/quota/grants` | `{ storageProviderId, bytes }` | `TenantStorageQuotaDto` |
| `POST api/admin/tenants/{tenantId}/quota/reductions` | `{ bytes }` | `TenantStorageQuotaDto` |
| `PUT api/tenant/{tenantId}/departments/{departmentId}/quota` | `{ quotaBytes }` (giữ nguyên) | giữ nguyên |
| `PUT api/department/{departmentId}/quota/users/{userId}` | `{ quotaBytes }` (giữ nguyên) | giữ nguyên |
| `GET` / `PUT api/department/{departmentId}/quota/shared` | PUT: `{ quotaBytes }` | `DepartmentSharedQuotaDto` |
| `POST api/quota/requests/{id}/decide` | thêm `storageProviderId?` (bắt buộc khi requester là TenantAdmin) | giữ nguyên |
| `GET api/users/me/quota` | | thêm `isUploadLocked: bool` |
| `POST api/files/upload`, `POST api/files/upload-sessions` | thêm `drive` (`personal`\|`shared`, mặc định `personal`), `departmentId?`. (Thuộc tính command `UploadFileCommand.StorageProviderIdOverride` bị bỏ; nó không phải trường HTTP.) | giữ nguyên |
| `GET api/drive/children` | `drive`, `departmentId?`, `folderId?` | `DriveChildrenDto` |
| `POST api/folders` | `{ name, parentId?, drive?, departmentId? }` | `FolderDto` |
| `PATCH api/folders/{id}` | `{ name }` | `FolderDto` |
| `POST api/folders/{id}/move` | `{ targetParentId? }` (null = gốc Drive) | `FolderDto` |
| `DELETE api/folders/{id}` | | `Result` (vào thùng rác) |
| `POST api/folders/{id}/restore` | | `FolderDto` |
| `DELETE api/folders/{id}/permanent` | | `Result` |
| `PATCH api/files/{id}` | `{ name }` | `DriveFileDto` |
| `POST api/files/{id}/move` | `{ targetFolderId? }` | `DriveFileDto` |
| `GET api/drive/trash` | `drive`, `departmentId?` | `TrashItemDto[]` |
| `DELETE api/drive/trash` | `drive`, `departmentId?` | `Result` |

Tham số `drive` trên HTTP (query, form, body) là **chuỗi** `personal` | `shared`, không phân biệt hoa thường. Controller map chuỗi này sang `DriveKind.Personal` | `DriveKind.DepartmentShared` qua một helper chung `DriveScopeParser.TryParse(string? value, out DriveKind kind)` (Task 7). Thiếu tham số thì mặc định `personal`; giá trị khác thì trả 400 "Giá trị drive không hợp lệ.". Trong JSON trả về, enum vẫn là **số** theo cấu hình hiện tại của API (`DriveKind`: 0 = Personal, 1 = DepartmentShared).

Xoá/khôi phục/xoá vĩnh viễn **file** vẫn dùng các route hiện có (`DELETE api/files/{id}`, `POST api/files/{id}/restore`, `DELETE api/files/{id}/permanent`).

DTO (Application, `record`, JSON camelCase):
- `TenantQuotaAllocationDto(Guid AllocationId, Guid StorageProviderId, string StorageProviderName, StorageProviderType StorageProviderType, long GrantedBytes, long AllocatedToChildrenBytes, long UsedBytes, DateTime CreatedAt)`
- `DepartmentSharedQuotaDto(Guid DepartmentId, long QuotaBytes, long UsedBytes, bool IsUploadLocked)`
- `FolderDto(Guid Id, string Name, Guid? ParentFolderId, DriveKind Drive, Guid DriveOwnerId, DateTime CreatedAt, DateTime? UpdatedAt)`
- `DriveFileDto(Guid Id, string Name, string ContentType, long SizeBytes, Guid? FolderId, string OwnerName, DateTime CreatedAt, DateTime? UpdatedAt)`. Không có tên provider (spec 7.6).
- `BreadcrumbItemDto(Guid Id, string Name)`
- `DriveChildrenDto(IReadOnlyList<BreadcrumbItemDto> Breadcrumb, IReadOnlyList<FolderDto> Folders, IReadOnlyList<DriveFileDto> Files)`
- `TrashItemDto(Guid Id, string Name, bool IsFolder, long SizeBytes, DateTime DeletedAt, int DaysLeft)`

---

### Task 1: Schema: entity, enum, cấu hình EF, migration

**Files:**
- Create: `src/CleanArchCqrs.Domain/Enums/QuotaOwnerKind.cs`, `ExternalFolderNodeKind.cs`, `DriveKind.cs`
- Create: `src/CleanArchCqrs.Domain/Entities/QuotaAllocation.cs`, `ExternalFolder.cs`
- Create: `src/CleanArchCqrs.Domain/Common/DriveDefaults.cs`
- Create: `src/CleanArchCqrs.Infrastructure/Persistence/Configurations/QuotaAllocationConfiguration.cs`, `ExternalFolderConfiguration.cs`
- Modify: `src/CleanArchCqrs.Domain/Entities/Folder.cs`, `FileEntry.cs`, `Department.cs`, `LegacyUploadIntent.cs`, `FileUploadSession.cs`
- Modify: `src/CleanArchCqrs.Infrastructure/Persistence/Configurations/FolderConfiguration.cs:49-50`, `FileEntryConfiguration.cs`
- Modify: `src/CleanArchCqrs.Application/Common/Interfaces/IApplicationDbContext.cs`, `src/CleanArchCqrs.Infrastructure/Persistence/AppDbContext.cs`
- Create: migration `AddQuotaAllocationsAndDrives`
- Test: `tests/CleanArchCqrs.Tests/Drive/DriveSchemaModelTests.cs`

**Interfaces:**
- Produces:
  - `enum QuotaOwnerKind { Tenant = 0, Department = 1, User = 2, DepartmentShared = 3 }`
  - `enum ExternalFolderNodeKind { Tenant = 0, Department = 1, UserRoot = 2, DepartmentSharedRoot = 3, Folder = 4 }`
  - `enum DriveKind { Personal = 0, DepartmentShared = 1 }`
  - `QuotaAllocation : BaseEntity { Guid TenantId; QuotaOwnerKind OwnerKind; Guid OwnerId; Guid StorageProviderId; StorageProvider StorageProvider; Guid? ParentAllocationId; Guid RootAllocationId; long GrantedBytes; long AllocatedToChildrenBytes; long UsedBytes; long Version }`. `Version` là concurrency token, chỉ service phân bổ tăng nó; bộ đếm upload không đụng tới.
  - `ExternalFolder : BaseEntity { Guid TenantId; Guid StorageProviderId; ExternalFolderNodeKind NodeKind; Guid NodeId; string ExternalFolderId }`
  - `Folder` thêm: `DriveKind DriveKind`, `Guid DriveOwnerId`, `bool IsDeleted`, `DateTime? DeletedAt`, `Guid? DeletedByUserId`, `Guid? TrashedWithFolderId`
  - `FileEntry` thêm: `DriveKind DriveKind`, `Guid DriveOwnerId`, `Guid? QuotaAllocationId`, `Guid? TrashedWithFolderId`
  - `Department` thêm: `long SharedQuotaBytes`, `long SharedUsedBytes` (≥ 0, setter ném `ArgumentOutOfRangeException` như `QuotaBytes`)
  - `LegacyUploadIntent`, `FileUploadSession` thêm: `Guid? QuotaAllocationId`
  - `DriveDefaults.TrashRetentionDays = 30`
  - `IApplicationDbContext`: `DbSet<QuotaAllocation> QuotaAllocations`, `DbSet<ExternalFolder> ExternalFolders`

- [ ] **Step 1: Viết test model.** Dùng `TestDbContextFactory.Create()`, kiểm tra metadata EF:
```csharp
[Fact] public void ExternalFolder_HasUniqueIndex_OnProviderNodeKindNodeId()
  => entity(typeof(ExternalFolder)).GetIndexes().Should().Contain(i => i.IsUnique
       && i.Properties.Select(p => p.Name).SequenceEqual(new[] { "StorageProviderId", "NodeKind", "NodeId" }));
[Fact] public void Folder_NoLongerHasUniqueIndex_OnTenantParentName()
  => entity(typeof(Folder)).GetIndexes().Should().NotContain(i => i.IsUnique);
[Fact] public void Folder_HasIndex_OnDriveKindDriveOwnerParent() // non-unique (DriveKind, DriveOwnerId, ParentFolderId)
[Fact] public void QuotaAllocation_VersionIsConcurrencyToken()
  => entity(typeof(QuotaAllocation)).FindProperty("Version")!.IsConcurrencyToken.Should().BeTrue();
[Fact] public void QuotaAllocation_HasUniqueIndex_OnOwnerKindOwnerIdProvider() // unique (OwnerKind, OwnerId, StorageProviderId)
```
Lý do unique theo `StorageProviderId`: Tenant chỉ có một phần trên mỗi tài khoản; Department nhận mỗi tài khoản đúng một phần cha; User và Kho chung cũng vậy. Nên `(OwnerKind, OwnerId, StorageProviderId)` tương đương ràng buộc trong spec §7.1, mà không vướng việc MySQL coi các giá trị NULL là khác nhau.
- [ ] **Step 2: Chạy test, phải FAIL** (lỗi biên dịch: chưa có type).
  `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~DriveSchemaModelTests"`
- [ ] **Step 3: Thêm enum, entity, cấu hình, DbSet theo Interfaces.**
  - Bỏ unique index `(TenantId, ParentFolderId, Name)` của `Folder`.
  - Thêm index thường `(DriveKind, DriveOwnerId, ParentFolderId)` cho cả `Folder` và `FileEntry`.
  - FK: `QuotaAllocation.StorageProviderId` → `StorageProviders` (Restrict); `ParentAllocationId` tự tham chiếu (Restrict).
  - **Chưa** xoá các cột cũ (`ExternalStorageFolderId`, `CloudFolderId`, `Tenant.StorageProviderId`). Việc đó làm ở Task 12.
- [ ] **Step 4: Tạo migration** `AddQuotaAllocationsAndDrives`, chạy lại test → PASS, rồi `dotnet build` → 0 lỗi.
- [ ] **Step 5: Commit** `feat(drive): them schema QuotaAllocation, ExternalFolder, DriveKind`

---

### Task 2: `QuotaAllocationPlanner`: thuật toán thuần

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/Quota/Allocation/QuotaAllocationPlanner.cs`
- Test: `tests/CleanArchCqrs.Tests/Quota/Allocation/QuotaAllocationPlannerTests.cs`

**Interfaces:**
- Produces:
```csharp
public sealed record AllocationSlice(Guid AllocationId, long Bytes);
public sealed record AllocationCandidate(Guid AllocationId, DateTime RootCreatedAt, DateTime CreatedAt, long AvailableBytes);
public sealed record UploadCandidate(Guid AllocationId, DateTime RootCreatedAt, DateTime CreatedAt, long ChainFreeBytes, bool ProviderActive);
public static class QuotaAllocationPlanner
{
    // FIFO theo (RootCreatedAt, CreatedAt, AllocationId); AvailableBytes = Granted - AllocatedToChildren của phần cha.
    public static IReadOnlyList<AllocationSlice> PlanSplit(IEnumerable<AllocationCandidate> parentParts, long bytes);
    // LIFO (ngược thứ tự trên); AvailableBytes = GrantedBytes của phần đang bị bớt.
    public static IReadOnlyList<AllocationSlice> PlanReduce(IEnumerable<AllocationCandidate> ownParts, long bytes);
    // Phần đầu tiên theo FIFO có ProviderActive && ChainFreeBytes >= sizeBytes; null nếu không có.
    public static Guid? PickForUpload(IEnumerable<UploadCandidate> parts, long sizeBytes);
    // true khi totalUsed + sizeBytes > totalQuota.
    public static bool IsLocked(long totalQuota, long totalUsed, long sizeBytes);
}
```
Ném `BusinessRuleException` (`Application/Common/Exceptions`) khi:
- `bytes < 0`: "Dung lượng không được là số âm."
- `PlanSplit`: tổng `AvailableBytes` < `bytes`: "Cấp trên không còn đủ hạn mức để cấp thêm."
- `PlanReduce`: `bytes` > tổng `GrantedBytes`: "Số dung lượng giảm vượt quá hạn mức hiện có."

`AvailableBytes` và `ChainFreeBytes` có thể **âm** sau khi bị giảm (ví dụ `Granted < AllocatedToChildren` hoặc `Granted < Used`). Planner coi giá trị âm là 0.

- [ ] **Step 1: Viết test**, dùng đúng các ví dụ trong spec (GB = `1L<<30`, MB = `1L<<20`). Google cấp trước OneDrive:
```csharp
[Fact] PlanSplit_TakesGoogleThenOneDrive()   // avail Google 1GB, OneDrive 49GB, bytes 20GB → [(G,1GB),(O,19GB)]
[Fact] PlanSplit_Throws_WhenParentHasLess()  // avail 1GB+2GB, bytes 4GB → BusinessRuleException
[Fact] PlanSplit_TreatsNegativeAvailableAsZero() // avail G −3GB, O 5GB, bytes 5GB → [(O,5GB)]
[Fact] PickForUpload_NegativeChainFree_NotPicked()
[Fact] PlanSplit_SkipsZeroAvailableParts()   // avail G 0, O 5GB, bytes 2GB → [(O,2GB)]
[Fact] PlanReduce_TakesLatestFirst()         // granted G 1GB, O 19GB, bytes 10GB → [(O,10GB)]
[Fact] PlanReduce_SpillsIntoEarlierPart()    // granted G 1GB, O 19GB, bytes 19.5GB → [(O,19GB),(G,0.5GB)]
[Fact] PickForUpload_FileTooBigForFirst_GoesToSecond() // G free 1GB, O free 9GB, size 2GB → O
[Fact] PickForUpload_SmallFileReturnsToFirst()         // G free 1GB, O free 7GB, size 500MB → G
[Fact] PickForUpload_ZeroByteFile_PicksFirst()         // G free 0, O free 5GB, size 0 → G
[Fact] PickForUpload_SkipsInactiveProvider()           // G inactive free 5GB, O free 5GB, size 1GB → O
[Fact] PickForUpload_ReturnsNull_WhenNoneFits()
[Fact] Ordering_UsesRootCreatedAtBeforeOwnCreatedAt()  // phần con O tạo trước phần con G nhưng root G cũ hơn → G trước
[Fact] IsLocked_TrueWhenUsedPlusSizeExceedsQuota()     // (10GB,16GB,0) → true; (14GB,13GB,1GB) → false
```
- [ ] **Step 2: Chạy test, phải FAIL** (chưa có type).
- [ ] **Step 3: Cài đặt** `QuotaAllocationPlanner` theo các signature trên.
- [ ] **Step 4: Chạy test → PASS.**
- [ ] **Step 5: Commit** `feat(quota): thuat toan chia/bot/chon phan quota`

---

### Task 3: `QuotaAllocationService`: cấp, bớt, đặt tổng và đồng bộ số tổng

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/Quota/Allocation/IQuotaAllocationService.cs`, `QuotaAllocationService.cs`, `ProviderCapacity.cs`
- Modify: `src/CleanArchCqrs.Application/DependencyInjection/ApplicationServiceExtensions.cs` (đăng ký Scoped)
- Test: `tests/CleanArchCqrs.Tests/Quota/Allocation/QuotaAllocationServiceTests.cs`, `tests/CloudDms.IntegrationTests/Quota/QuotaAllocationConcurrencyIntegrationTests.cs`

**Interfaces:**
- Consumes: `QuotaAllocationPlanner` (Task 2), entity ở Task 1.
- Produces:
```csharp
public sealed record QuotaAllocationChange(long OldTotalBytes, long NewTotalBytes, IReadOnlyList<Guid> TouchedAllocationIds);
public static class ProviderCapacity
{
    // cap = TotalCapacityBytes > 0 ? TotalCapacityBytes : 15 GiB (giữ mặc định hiện có).
    // = max(0, min(cap − grantedToTenants, cap − provider.UsedCapacityBytes))
    public static long AvailableForGrant(StorageProvider provider, long grantedToTenants);
}
public interface IQuotaAllocationService
{
    // Tenant: storageProviderId bắt buộc. Cấp khác: storageProviderId phải null (chia FIFO từ phần của cấp cha).
    Task<QuotaAllocationChange> GrantAsync(QuotaOwnerKind kind, Guid ownerId, long bytes, Guid? storageProviderId, CancellationToken ct);
    Task<QuotaAllocationChange> ReduceAsync(QuotaOwnerKind kind, Guid ownerId, long bytes, CancellationToken ct);
    // Tăng → GrantAsync(chênh lệch); giảm → ReduceAsync(chênh lệch); bằng → không làm gì.
    Task<QuotaAllocationChange> SetTotalAsync(QuotaOwnerKind kind, Guid ownerId, long newTotalBytes, CancellationToken ct);
    // Sắp FIFO theo (RootCreatedAt, CreatedAt, Id).
    Task<IReadOnlyList<QuotaAllocation>> GetOrderedAsync(QuotaOwnerKind kind, Guid ownerId, CancellationToken ct);
    // Chuyển toàn bộ phần quota của chủ (fromKind, fromId) sang chủ (toKind, toId) có CÙNG cấp cha (User → DepartmentShared của cùng phòng).
    // Nếu chủ đích đã có phần trên cùng StorageProviderId: cộng Granted/Allocated/Used vào phần đó, trỏ lại FileEntry.QuotaAllocationId
    // của các file đang dùng phần nguồn, rồi xoá phần nguồn. Ngược lại: đổi OwnerKind/OwnerId của phần nguồn.
    // Đồng bộ số tổng của cả hai chủ (UserStorageQuota → 0/0; Department.SharedQuotaBytes/SharedUsedBytes cộng thêm).
    Task TransferOwnerAsync(QuotaOwnerKind fromKind, Guid fromId, QuotaOwnerKind toKind, Guid toId, CancellationToken ct);
}
```

Quy tắc service phải giữ:
- **Không** gọi `SaveChangesAsync` và **không** mở transaction. Caller lo cả hai.
- Xác định cấp cha:
  - Department → Tenant của department
  - User → `User.DepartmentId`
  - DepartmentShared → Department
- Grant ở cấp con: dùng `PlanSplit` trên các phần của cấp cha. Với mỗi slice, cộng dồn vào phần con có cùng `ParentAllocationId` (nếu chưa có thì tạo mới, `RootAllocationId` lấy theo cha). Phần cha tăng `AllocatedToChildrenBytes`.
- Grant ở Tenant:
  - Kiểm tra tài khoản: phải `IsActive`. Dung lượng còn cấp được = `ProviderCapacity.AvailableForGrant(provider, Σ GrantedBytes của mọi phần cấp Tenant trên tài khoản)`. Task 4 dùng lại đúng hàm này cho các query hiển thị dung lượng.
  - Cộng dồn vào phần `(TenantId, StorageProviderId)` nếu đã có, ngược lại tạo mới với `RootAllocationId = Id`.
- Reduce: dùng `PlanReduce`. Với mỗi slice: giảm `GrantedBytes` của phần đó, giảm `AllocatedToChildrenBytes` của phần cha. Cho phép `GrantedBytes < UsedBytes` hoặc `< AllocatedToChildrenBytes`, vì giảm không lan xuống cấp dưới. Không xoá dòng có `GrantedBytes = 0`.
- Mỗi lần sửa một phần: `Version++`.
- Đồng bộ số tổng (= Σ `GrantedBytes` của chủ):
  - `Tenant.StorageQuotaBytes`
  - `Department.QuotaBytes`
  - `UserStorageQuota.QuotaBytes` (tạo dòng nếu chưa có)
  - `Department.SharedQuotaBytes`
- Lỗi ném `BusinessRuleException` (để message tới được FE), gồm:
  - "Tài khoản lưu trữ không tồn tại hoặc đã bị vô hiệu hoá."
  - "Tài khoản lưu trữ chỉ còn {X} để cấp."
  - "Cấp quota cho Tenant phải chọn tài khoản lưu trữ."
  - các lỗi từ planner (Task 2)
- `storageProviderId` truyền vào cho cấp khác Tenant thì **bỏ qua**, không báo lỗi.

- [ ] **Step 1: Viết test** (EF InMemory, seed `StorageProvider` Google `CreatedAt` sớm hơn OneDrive):
```csharp
[Fact] GrantTenant_TwiceOnSameProvider_MergesIntoOneAllocation()       // 1 dòng, Granted = tổng, CreatedAt giữ nguyên
[Fact] GrantTenant_InactiveProvider_Throws()
[Fact] GrantTenant_ExceedsProviderAvailable_Throws()                    // cap 10GB, tenant khác đã cấp 8GB, xin 3GB → lỗi
[Fact] GrantTenant_WithoutProvider_Throws()
[Fact] GrantDepartment_SplitsAcrossTenantParts_AndUpdatesAggregates()   // spec 6.2: Kế toán = G 1GB + O 19GB; Department.QuotaBytes = 20GB; phần Tenant AllocatedToChildren tăng tương ứng
[Fact] GrantUser_UsesDepartmentParts_KeepsRootOrder()
[Fact] SetTotal_Decrease_TakesLatestFirst_ReturnsBytesToParent()       // 20→10GB: O-con 19→9, O-cha AllocatedToChildren −10GB
[Fact] SetTotal_BelowUsed_IsAllowed()                                   // Used 15GB, set 10GB → OK, Granted 10 < Used 15
[Fact] SetTotal_DepartmentBelowAllocatedToUsers_IsAllowed_NoCascade()   // phần User không đổi
[Fact] GrantDepartmentShared_UpdatesSharedQuotaBytes()
[Fact] GrantUser_WhenDepartmentHasNoFreeQuota_ThrowsVietnameseMessage()
[Fact] Reduce_MoreThanTotal_ThrowsBusinessRule()
[Fact] TransferOwner_UserToShared_MergesSameProvider_RepointsFiles_UpdatesAggregates()
[Fact] TransferOwner_UserToShared_NoExistingPart_ReownsRow()
```
  Integration (MySQL), theo mẫu `QuotaDecisionConcurrencyIntegrationTests`:
```csharp
[Fact] ConcurrentDepartmentGrants_NeverOverAllocateTenantPart()
// Tenant G 10GB; 2 task song song, mỗi task mở Serializable tx và cấp 6GB cho 2 phòng khác nhau
// → đúng 1 thành công; AllocatedToChildrenBytes của phần Tenant ≤ 10GB
```
- [ ] **Step 2: Chạy test, phải FAIL.**
- [ ] **Step 3: Cài đặt** `QuotaAllocationService` và đăng ký DI.
- [ ] **Step 4: Chạy unit test + integration test → PASS.**
- [ ] **Step 5: Commit** `feat(quota): service phan bo quota da tai khoan`

---

### Task 4: Nối service vào các luồng cấp quota hiện có và API

**Files:**
- Delete: `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/AllocateTenantStorageQuota/AllocateTenantStorageQuotaCommand.cs`
- Create: `.../SystemAdmin/Commands/GrantTenantStorageQuota/GrantTenantStorageQuotaCommand.cs`, `.../ReduceTenantStorageQuota/ReduceTenantStorageQuotaCommand.cs`
- Create: `.../DepartmentAdmin/Commands/AllocateDepartmentSharedQuota/AllocateDepartmentSharedQuotaCommand.cs`, `.../DepartmentAdmin/Queries/GetDepartmentSharedQuota/GetDepartmentSharedQuotaQuery.cs`, `.../DepartmentAdmin/DTOs/DepartmentSharedQuotaDto.cs`
- Modify: `.../SystemAdmin/Queries/GetTenantStorageQuota/GetTenantStorageQuotaQuery.cs`, `.../SystemAdmin/DTOs/TenantStorageQuotaDto.cs` (+ `TenantQuotaAllocationDto`)
- Modify: `.../SystemAdmin/Commands/CreateUser/CreateUserCommandHandler.cs:83-117`
- Modify: `.../TenantAdmin/Commands/AllocateDepartmentStorageQuota/AllocateDepartmentStorageQuotaCommand.cs:98-133`
- Modify: `.../DepartmentAdmin/Commands/AllocateUserStorageQuota/AllocateUserStorageQuotaCommandHandler.cs:128-174`
- Modify: `.../Quota/Commands/DecideQuotaRequest/DecideQuotaRequestCommand.cs`, `DecideQuotaRequestCommandHandler.cs:190-198`
- Modify: `src/CleanArchCqrs.Infrastructure/Workers/QuotaGrantExpiryWorker.cs:120-135`
- Modify: `src/CleanArchCqrs.API/Controllers/Admin/TenantQuotaController.cs`, `Controllers/Department/DepartmentQuotasController.cs`, `Controllers/Quota/QuotaRequestsController.cs`
- Modify: `src/CleanArchCqrs.Application/Features/Quota/Services/ApproverRemainingQuotaCalculator.cs` (TenantAdmin: Σ(Granted − AllocatedToChildren) các phần Tenant; DepartmentAdmin: Σ(Granted − AllocatedToChildren) các phần Department, giá trị âm tính là 0; SystemAdmin giữ nguyên)
- Modify: `.../SystemAdmin/Queries/GetStorageProviderAvailableQuota/GetStorageProviderAvailableQuotaQuery.cs`, `.../SystemAdmin/Queries/GetStorageProviders/GetStorageProvidersQuery.cs` (dung lượng còn cấp được = `ProviderCapacity.AvailableForGrant` với Σ `GrantedBytes` phần Tenant trên tài khoản đó, thay cho `provider.Tenants.Sum(StorageQuotaBytes)`)
- Test: `tests/CleanArchCqrs.Tests/Quota/Allocation/QuotaAllocationCommandsTests.cs`; sửa các test hiện có đang khẳng định "không được hạ thấp hơn đã dùng"

**Interfaces:**
- Consumes: `IQuotaAllocationService` (Task 3).
- Produces:
  - `GrantTenantStorageQuotaCommand(Guid TenantId, Guid StorageProviderId, long Bytes) : IRequest<TenantStorageQuotaDto>`
  - `ReduceTenantStorageQuotaCommand(Guid TenantId, long Bytes) : IRequest<TenantStorageQuotaDto>`
  - `AllocateDepartmentSharedQuotaCommand(Guid DepartmentId, long QuotaBytes) : IRequest<Result<DepartmentSharedQuotaDto>>`
  - `GetDepartmentSharedQuotaQuery(Guid DepartmentId) : IRequest<Result<DepartmentSharedQuotaDto>>`
  - `DecideQuotaRequestCommand` thêm `Guid? StorageProviderId`
  - Hợp đồng API như bảng ở đầu plan

Hành vi:
- Các handler Department/User: thay toàn bộ phần kiểm tra và gán tay bằng `SetTotalAsync`. Giữ nguyên phần kiểm tra quyền và AuditLog. Bỏ hai kiểm tra "không được hạ thấp hơn đã sử dụng / đã chia". **`AllocateUserStorageQuotaCommandHandler` đổi `IsolationLevel.ReadCommitted` sang `Serializable`** (Global Constraints).
- Lỗi `BusinessRuleException` từ service: các handler trả `Result<…>` thì bắt và trả `Result.Failure(ex.Message)`. Các handler trả DTO (Tenant grant/reduce) thì để exception lan ra middleware.
- `AllocateDepartmentSharedQuota`: chỉ DepartmentAdmin có `DepartmentId == departmentId`. Tạm tính `IsUploadLocked = SharedUsedBytes >= SharedQuotaBytes`; Task 7 thay bằng `IQuotaPlacementService.IsUploadLockedAsync`.
- `CreateUserCommandHandler`: khi có provider, tạo Tenant với `StorageQuotaBytes = 0`, rồi `GrantAsync(Tenant, tenantId, requestedQuota, providerId)`. Kiểm tra dung lượng do service đảm nhận.
- `DecideQuotaRequest`:
  - Target Tenant: bắt buộc `StorageProviderId`. Thiếu thì trả lỗi "Vui lòng chọn tài khoản lưu trữ để cấp quota cho Tenant." Các target khác thì bỏ qua `StorageProviderId`.
  - Gọi `GrantAsync(kind, entityId, approvedBytes, providerId)`. Bắt `BusinessRuleException` và trả `Result.Failure(ex.Message)` (đã rollback).
  - `QuotaHistory.Old/NewQuotaBytes` lấy từ `QuotaAllocationChange`.
  - Transaction đổi sang `Serializable`.
- `QuotaGrantExpiryWorker`: thay `target.Apply(...)` bằng `ReduceAsync(kind, TargetEntityId, min(GrantedBytes, tổng hiện tại của chủ))`. Phải kẹp như vậy, vì nếu ném lỗi thì claim bị rollback và grant sẽ bị thử lại mãi. Map `QuotaGrantTargetKind` (`"Tenant"|"Department"|"User"`) sang `QuotaOwnerKind`. Transaction đổi sang `Serializable`.
- Sau khi commit `GrantTenant`: gọi `IExternalFolderService.EnsureFolderAsync` (Task 5) cho nút Tenant theo kiểu best-effort (lỗi chỉ log warning). **Thêm lời gọi này ở Task 5.**

- [ ] **Step 1: Viết test:**
```csharp
[Fact] GrantTenant_ViaCommand_AddsAllocationAndReturnsAllocationsDto()
[Fact] ReduceTenant_ViaCommand_ReducesLatestProviderFirst()
[Fact] AllocateDepartment_DecreaseBelowUsed_Succeeds()            // thay test cũ đang mong lỗi
[Fact] AllocateUser_DecreaseBelowUsed_Succeeds()
[Fact] AllocateShared_ByOtherDepartmentAdmin_Fails()
[Fact] DecideTenantRequest_WithoutProvider_FailsWithMessage()
[Fact] DecideTenantRequest_WithProvider_CreatesAllocationOnThatProvider()
[Fact] CreateTenant_WithProvider_CreatesTenantLevelAllocation()
[Fact] ExpiryWorker_GrantLargerThanCurrentTotal_ClampsAndMarksExpired()
[Fact] ApproverRemaining_TenantAdmin_IsGrantedMinusAllocatedToDepartments()
[Fact] ProviderAvailableQuota_UsesTenantLevelAllocationsOnThatProviderOnly()
```
  Tìm và sửa các test cũ: `grep -rn "thấp hơn" tests/` cho các test về `AllocateDepartment`/`AllocateUser`/`AllocateTenant`.
- [ ] **Step 2: Chạy test, phải FAIL.**
- [ ] **Step 3: Cài đặt** các command, query, controller route, và sửa handler/worker như trên.
- [ ] **Step 4:** Chạy `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~Quota"` và `dotnet test tests/CloudDms.IntegrationTests --filter "FullyQualifiedName~Quota"` → PASS.
- [ ] **Step 5: Commit** `feat(quota): noi phan bo da tai khoan vao cac luong cap quota`

---

### Task 5: `ExternalFolderService`: folder vật lý tạo khi cần + sửa provisioning

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/Drive/Services/IExternalFolderService.cs`, `ExternalFolderService.cs`, `StorageNode.cs`
- Modify: `src/CleanArchCqrs.Application/Features/Quota/Services/AccountFolderProvisioningService.cs` (viết lại `ProvisionAsync`)
- Modify: `GrantTenantStorageQuotaCommand` handler (Task 4): gọi `EnsureFolderAsync` cho Tenant sau commit
- Test: `tests/CleanArchCqrs.Tests/Drive/ExternalFolderServiceTests.cs`; cập nhật `tests/CleanArchCqrs.Tests/Quota/FolderProvisioning/*`

**Interfaces:**
- Produces:
```csharp
public sealed record StorageNode(ExternalFolderNodeKind Kind, Guid Id)
{
    public static StorageNode DriveRoot(DriveKind drive, Guid driveOwnerId); // Personal→UserRoot, DepartmentShared→DepartmentSharedRoot
    public static StorageNode ForFolder(Guid folderId);
}
public interface IExternalFolderService
{
    // Trả Id folder vật lý của node trên provider. Tạo các tầng còn thiếu từ trên xuống. Lưu ExternalFolder ngay sau mỗi folder tạo được.
    Task<string> EnsureFolderAsync(StorageProvider provider, IStorageService storage, StorageNode node, CancellationToken ct);
    Task<string?> FindAsync(Guid storageProviderId, StorageNode node, CancellationToken ct);
}
```
Chuỗi cha:
- `Folder` → folder cha, hoặc gốc Drive khi `ParentFolderId == null`
- `UserRoot` → `Department` (của `User.DepartmentId`)
- `DepartmentSharedRoot` → `Department`
- `Department` → `Tenant`
- `Tenant` → `provider.RootFolderId`

Tên folder lấy theo Global Constraints. Dùng `storage.CreateFolderAsync(name, parentId)` (hàm này idempotent theo tên).

`AccountFolderProvisioningService.ProvisionAsync`:
- Tài khoản dùng để tạo = phần quota cấp Tenant đầu tiên theo FIFO của tenant (không còn đọc `Tenant.StorageProviderId`). Tenant chưa có phần nào thì `Skipped`.
- TenantAdmin → nút Tenant.
- DepartmentAdmin có phòng → `UserRoot` (giờ DepartmentAdmin có Drive cá nhân) **và** `DepartmentSharedRoot`.
- Employee → `UserRoot`.

- [ ] **Step 1: Viết test** (mock `IStorageService` ghi lại các lời gọi `CreateFolderAsync(name, parent)`):
```csharp
[Fact] EnsureFolder_UserRoot_CreatesTenantDeptUserChain_UnderProviderRoot() // calls: ("ACME","root-1"),("ACME-IT",tId),("ACME-IT-{userId}",dId)
[Fact] EnsureFolder_SecondCall_UsesSavedMappings_NoProviderCalls()
[Fact] EnsureFolder_NestedUserFolder_UsesFolderIdAsPhysicalName()           // name == folder.Id.ToString("N")
[Fact] EnsureFolder_SharedRoot_NamedTDShared()
[Fact] EnsureFolder_FailureMidway_KeepsCreatedMappings()                    // lỗi ở tầng User: còn 2 dòng ExternalFolder
[Fact] EnsureFolder_DifferentProviders_KeepSeparateMappings()
[Fact] Provision_DepartmentAdmin_CreatesUserRootAndSharedRoot()
[Fact] Provision_TenantWithoutAllocation_Skipped()
```
- [ ] **Step 2: Chạy test, phải FAIL.**
- [ ] **Step 3: Cài đặt** service, viết lại provisioning, cập nhật `FolderProvisioningTestFixture` để seed `QuotaAllocation` thay cho `Tenant.StorageProviderId`.
- [ ] **Step 4:** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~Drive|FullyQualifiedName~FolderProvisioning"` → PASS.
- [ ] **Step 5: Commit** `feat(drive): tao folder vat ly khi can theo tung tai khoan`

---

### Task 6: Quyền Drive + siết quyền đọc file hiện có

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/Drive/Services/IDriveAccessService.cs`, `DriveAccessService.cs`, `DriveRef.cs`, `DriveAccessDeniedException.cs`
- Modify: `src/CleanArchCqrs.Application/Common/Authorization/AccessPolicyEvaluator.cs:58-71`, `AuthorizationModels.cs` (thêm `DriveKind`, `DriveOwnerId` vào resource snapshot)
- Modify: `src/CleanArchCqrs.Infrastructure/Security/FileAclQuery.cs:29,65,84-95` (dòng 29: `ResolveFolderAsync` lấy owner theo quy tắc Drive giống file; với folder `DepartmentShared` thì DepartmentAdmin hiện tại của phòng được coi là owner)
- Modify: `src/CleanArchCqrs.API/Middleware/GlobalExceptionHandlerMiddleware.cs:50-58,114-131` (`DriveAccessDeniedException` → **403**, trả nguyên message; đặt trước nhánh `UnauthorizedAccessException`)
- Modify: `src/CleanArchCqrs.Application/Features/Files/Queries/GetTenantFiles/GetTenantFilesQueryHandler.cs:74-130`
- Modify: `src/CleanArchCqrs.Application/Features/DepartmentAdmin/Queries/GetDepartmentFiles/GetDepartmentFilesQueryHandler.cs`
- Test: `tests/CleanArchCqrs.Tests/Drive/DriveAccessServiceTests.cs`, `tests/CleanArchCqrs.Tests/Security/AccessPolicyEvaluatorDriveTests.cs`; cập nhật `tests/CloudDms.IntegrationTests/Authorization/FileAclIntegrationTests.cs`

**Interfaces:**
- Produces:
```csharp
public sealed record DriveRef(DriveKind Kind, Guid OwnerId, Guid TenantId, Guid? DepartmentId);
// KHÔNG kế thừa UnauthorizedAccessException (sẽ thành 401 và FE tự refresh token).
public sealed class DriveAccessDeniedException(string message) : Exception(message);
public interface IDriveAccessService
{
    // drive=Personal: chủ = người gọi. drive=DepartmentShared: departmentId bắt buộc.
    Task<DriveRef> ResolveAsync(DriveKind drive, Guid? departmentId, CancellationToken ct);
    // Dùng cho item đã có (folder/file): kiểm tra người gọi được quản lý Drive (kind, ownerId).
    Task<DriveRef> EnsureCanManageAsync(DriveKind kind, Guid driveOwnerId, CancellationToken ct);
}
```
Quy tắc (spec 6.6):
- Vai trò lấy bằng `QuotaAccountRoles.Resolve` trên user đọc từ DB theo `ICurrentUserService.UserId`.
- Personal: chỉ Employee và DepartmentAdmin, và `ownerId == UserId`.
- DepartmentShared: chỉ DepartmentAdmin có `user.DepartmentId == ownerId`.
- TenantAdmin và SystemAdmin luôn bị từ chối, thông báo "Bạn không có quyền truy cập Drive này."

Siết quyền đọc hiện có (spec 7.5):
- `AccessPolicyEvaluator`:
  - `owner` chỉ có hiệu lực khi resource `DriveKind == Personal`.
  - Thêm điều kiện: resource `DepartmentShared` và user có role DepartmentAdmin với `DepartmentId == resource.DriveOwnerId` thì tương đương owner, cho mọi hành động FileRead/Update/Delete/Restore/Purge.
  - Xoá nhánh `FileMetadataRead` theo TenantAdmin và nhánh `BinPurge` (trả `false`).
- `FileAclQuery`: điều kiện "đọc được" ở dòng 91 đổi tương ứng (Personal + OwnerId, hoặc DepartmentShared + actor là DepartmentAdmin của phòng đó).
- `GetTenantFilesQueryHandler`: bỏ nhánh `isTenantAdmin` liệt kê file. TenantAdmin và SystemAdmin nhận danh sách file rỗng; số liệu tổng hợp dung lượng giữ nguyên.
- `GetDepartmentFilesQueryHandler`: dùng `EnsureCanManageAsync(DepartmentShared, departmentId)`, và chỉ lấy file/folder có `DriveKind == DepartmentShared && DriveOwnerId == departmentId`.

- [ ] **Step 1: Viết test:**
```csharp
[Fact] Resolve_Personal_ForEmployee_ReturnsSelf()
[Fact] Resolve_Personal_ForTenantAdmin_Denied()
[Fact] Resolve_Shared_ForOwnDepartmentAdmin_Ok()
[Fact] Resolve_Shared_ForEmployee_Denied()
[Fact] Resolve_Shared_ForOtherDepartmentAdmin_Denied()
[Fact] Evaluator_SharedFile_UploadedByFormerAdmin_ReadableByCurrentAdmin()
[Fact] Evaluator_SharedFile_NotReadableByUploaderWhoIsNoLongerAdmin()
[Fact] Evaluator_PersonalFile_NotReadableByDepartmentAdmin()
[Fact] Evaluator_TenantAdmin_CannotBinPurge()
[Fact] GetDepartmentFiles_ExcludesEmployeesPersonalFiles()
[Fact] GetTenantFiles_TenantAdmin_ReturnsNoFileItems()
[Fact] ResolveFolder_SharedFolderCreatedByFormerAdmin_OwnedByCurrentAdmin()
[Fact] Middleware_DriveAccessDenied_Returns403WithMessage()   // test trong tests/CloudDms.UnitTests hoặc theo mẫu test middleware sẵn có
```
- [ ] **Step 2: Chạy test, phải FAIL.**
- [ ] **Step 3: Cài đặt** như trên.
- [ ] **Step 4:** Chạy `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~Drive|FullyQualifiedName~Security"` và `dotnet test tests/CloudDms.IntegrationTests --filter "FullyQualifiedName~FileAcl"` → PASS.
- [ ] **Step 5: Commit** `feat(drive): quyen Drive ca nhan/Kho chung, siet quyen doc file`

---

### Task 7: Upload theo phần quota: chọn phần, reserve, trả quota, trạng thái khoá

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/Quota/Allocation/IQuotaPlacementService.cs`, `QuotaPlacementService.cs`
- Modify: `src/CleanArchCqrs.Application/Features/Files/Commands/UploadFile/UploadQuota.cs` (thay `ReserveAsync/ReleaseAsync`)
- Modify: `.../UploadFile/UploadFileCommand.cs`, `UploadFileCommandHandler.cs:115-213,281-286,368-369,438-480` (bỏ `EnsureCloudFolderAsync`, bỏ `StorageProviderIdOverride`)
- Modify: `.../BeginMultipartUpload/MultipartUploadService.cs:99-175,395-432` (thêm `Drive` và `DepartmentId` vào `requestHash` idempotency)
- Modify: `src/CleanArchCqrs.Application/Features/Files/Commands/UploadFile/UploadAuthorization.cs:48,66-80,122`:
  - Bỏ phép join `Tenant.StorageProviderId` → `StorageProviders` (dòng 71-72). Provider giờ do phần quota quyết định, nên tài khoản gốc bị tắt không còn chặn upload.
  - Kiểm tra folder đích bằng `IDriveAccessService.EnsureCanManageAsync` thay cho `acl.ResolveFolderAsync`.
- Modify: `src/CleanArchCqrs.Application/Common/Interfaces/IMultipartObjectStorage.cs:10` thành `BeginAsync(string key, string contentType, string? parentFolderId, CancellationToken ct)`. Google (`GoogleDriveStorageService.cs:248`) và OneDrive (`OneDriveStorageService.cs:408`) tạo session trong `parentFolderId`; S3 bỏ qua tham số này. Sửa mọi fake của `IMultipartObjectStorage` trong `tests/`. Inspect/recovery tìm theo tên trên toàn Drive (không phụ thuộc vị trí), nên không cần đổi.
- Modify: `AllocateDepartmentSharedQuotaCommand`, `GetDepartmentSharedQuotaQuery` (Task 4): `IsUploadLocked` tính bằng `IQuotaPlacementService.IsUploadLockedAsync`
- Modify: `src/CleanArchCqrs.Infrastructure/Persistence/MySqlQuotaReleaseWriter.cs`, `Workers/MultipartUploadRecoveryWorker.cs:57`
- Create: `src/CleanArchCqrs.API/Controllers/DriveScopeParser.cs`: `public static class DriveScopeParser { public static bool TryParse(string? value, out DriveKind kind); }`. Null hoặc rỗng → `Personal`; `personal`/`shared` không phân biệt hoa thường; giá trị khác → `false`. Task 9 và 10 dùng lại.
- Modify: `src/CleanArchCqrs.API/Controllers/FilesController.cs:70-190` (form/body thêm `drive`, `departmentId`, parse bằng `DriveScopeParser`)
- Modify: query của `GET api/users/me/quota` (`UserQuotaController` → handler) thêm `IsUploadLocked`
- Test: `tests/CleanArchCqrs.Tests/Quota/Allocation/QuotaPlacementServiceTests.cs`, `tests/CloudDms.IntegrationTests/Quota/AllocationReserveIntegrationTests.cs`; cập nhật `tests/CleanArchCqrs.Tests/Quota/QuotaConcurrencyAndRefundTests.cs`, `QuotaGrantExpiryUploadBlockTests.cs`

**Interfaces:**
- Consumes: `IDriveAccessService`, `DriveRef` (Task 6); `IExternalFolderService`, `StorageNode` (Task 5); `QuotaAllocationPlanner` (Task 2).
- Produces:
```csharp
public interface IQuotaPlacementService
{
    // Ném UploadQuotaExceededException("Đã vượt hạn mức lưu trữ, không thể tải lên.") khi IsLocked ở bất kỳ cấp nào,
    // hoặc ("Không còn phần dung lượng nào đủ chỗ cho tệp này.") khi PickForUpload trả null.
    Task<QuotaAllocation> PickAsync(DriveRef drive, long sizeBytes, CancellationToken ct);
    // true khi ở bất kỳ cấp nào (chủ Drive, Department, Tenant) có UsedBytes >= QuotaBytes. Dùng cho cờ isUploadLocked.
    Task<bool> IsUploadLockedAsync(DriveRef drive, CancellationToken ct);
}
// UploadQuota (thay ReserveAsync/ReleaseAsync cũ):
public Task ReserveAllocationAsync(Guid allocationId, long bytes, CancellationToken ct, long? providerBytes = null);
public Task ReleaseAllocationAsync(Guid allocationId, long bytes, CancellationToken ct, long? providerBytes = null);
```
- `UploadFileCommand` thêm `DriveKind Drive = DriveKind.Personal`, `Guid? DepartmentId`.
- Begin upload-session request thêm cùng hai trường đó.

Hành vi:
- **Xác định Drive:**
  - Có `FolderId`: đọc folder (chưa bị xoá), rồi `EnsureCanManageAsync(folder.DriveKind, folder.DriveOwnerId)`.
  - Không có `FolderId`: dùng `ResolveAsync(Drive, DepartmentId)`.
  - Bỏ fallback "thư mục cá nhân / gốc Tenant".
- **`ChainFreeBytes`** của một phần lá = `min(Granted − Used)` trên phần lá và mọi tổ tiên của nó.
- **`IsLocked`** xét ở cả ba nơi:
  - tổng của chủ Drive (User: `UserStorageQuota`; Shared: `Department.SharedQuota/SharedUsed`)
  - `Department` tổng
  - `Tenant` tổng
- **Thứ tự upload thường:**
  1. Chọn phần (`PickAsync`) trước khi gửi byte.
  2. Lưu `intent.QuotaAllocationId`.
  3. `EnsureFolderAsync(provider của phần, StorageNode.ForFolder(...) hoặc DriveRoot)`.
  4. Upload.
  5. Khi commit: `ReserveAllocationAsync`. Thất bại thì intent `Abandoned`, trả lỗi, **không** chọn lại.
  6. Ghi `FileEntry.QuotaAllocationId`, `DriveKind`, `DriveOwnerId`, `StorageProviderId` = provider của phần.
- **Upload-session (resumable):** chọn và reserve lúc begin, lưu `session.QuotaAllocationId`. Phiên bản mới (`ReplaceFileId`) dùng `QuotaAllocationId` của file cũ, chỉ reserve phần chênh lệch.
- **`ReserveAllocationAsync`:**
  - Conditional `UsedBytes += bytes` trên phần lá và từng tổ tiên, với điều kiện `UsedBytes <= GrantedBytes − bytes`.
  - Cập nhật các tổng: User hoặc Shared, Department, Tenant (có điều kiện như hiện nay).
  - Cập nhật `StorageProvider.UsedCapacityBytes`.
  - Bất kỳ bước nào trả 0 dòng thì ném `UploadQuotaExceededException`. Transaction của caller sẽ rollback.
- **`ReleaseAllocationAsync`:** trừ không điều kiện, kẹp ở 0, trên cùng các cột đó.
- **Gốc của tổng cần trừ** suy từ `OwnerKind` của phần lá:
  - `User` → `UserStorageQuota` của `OwnerId`
  - `DepartmentShared` → `Department.SharedUsedBytes`
- **`MySqlQuotaReleaseWriter.ReleaseAsync(file)`** = `ReleaseAllocationAsync(file.QuotaAllocationId!.Value, file.SizeBytes)`. `QuotaAllocationId == null` thì chỉ trả về provider (giữ hành vi cũ cho file seed).
- **Bỏ** ngữ nghĩa "`QuotaBytes = 0` là không giới hạn".

- [ ] **Step 1: Viết test:**
```csharp
// Unit (InMemory)
[Fact] Pick_FollowsSpecExample_2GBToOneDrive_Then500MBToGoogle()
[Fact] Pick_LockedWhenUserTotalUsedExceedsQuota_EvenIfAPartHasRoom()  // spec 6.3: G free 4GB nhưng tổng used 16 > quota 14 → lỗi
[Fact] Pick_NotLocked_WhenOnlyOnePartOverused()                       // spec 6.4 dòng cuối
[Fact] Pick_LockedWhenDepartmentAggregateOver()                       // phòng "chia vượt" sau khi bị giảm
[Fact] Pick_UserWithZeroQuota_Rejected()
[Fact] Upload_ByTenantAdmin_Rejected()
[Fact] Upload_ToSharedDrive_ByEmployee_Rejected()
[Fact] Upload_RecordsAllocationDriveAndProvider()
[Fact] Upload_CreatesPhysicalPathOnChosenProvider()                    // mock storage nhận parentFolderId = folder vật lý của folder đích
[Fact] BeginSession_PassesPhysicalParentFolderToMultipartStorage()
[Fact] Upload_WhenTenantsOriginalProviderInactive_UsesNextAllocation()
[Fact] Upload_IntoSharedFolderCreatedByFormerAdmin_ByCurrentAdmin_Succeeds()
[Fact] SharedQuotaDto_IsUploadLocked_WhenDepartmentAggregateOver()
[Fact] PurgeFile_ReleasesToRecordedAllocationChain()
[Theory] [InlineData(null,true,DriveKind.Personal)] [InlineData("SHARED",true,DriveKind.DepartmentShared)] [InlineData("team",false,default(DriveKind))]
         DriveScopeParser_ParsesScopes(string? v, bool ok, DriveKind kind)
// Integration (MySQL)
[Fact] ConcurrentReserves_OnPartWithRoomForOne_ExactlyOneSucceeds()
[Fact] Reserve_FailsWhenAncestorPartFull()
```
- [ ] **Step 2: Chạy test, phải FAIL.**
- [ ] **Step 3: Cài đặt** như trên. Sửa mọi chỗ gọi `ReserveAsync/ReleaseAsync` cũ: `grep -rn "\.ReserveAsync(\|\.ReleaseAsync(" src/`.
- [ ] **Step 4:** Chạy `dotnet test tests/CleanArchCqrs.Tests` (toàn bộ) và `dotnet test tests/CloudDms.IntegrationTests --filter "FullyQualifiedName~Quota|FullyQualifiedName~File"` → PASS.
- [ ] **Step 5: Commit** `feat(quota): upload chon phan quota cap truoc dung truoc`

---

### Task 8: `IStorageService`: di chuyển item và xoá folder

**Files:**
- Modify: `src/CleanArchCqrs.Application/Common/Interfaces/IStorageService.cs`
- Modify: `src/CleanArchCqrs.Infrastructure/Services/Storage/GoogleDriveStorageService.cs`, `OneDriveStorageService.cs`, `LocalStorageService.cs`, `S3StorageService.cs`
- Modify: mọi lớp giả lập `IStorageService` trong `tests/` (ví dụ `StorageGate` trong `QuotaWriterIntegrationTests.cs`). Tìm bằng `grep -rln ": IStorageService\|IStorageService," tests/`
- Test: `tests/CleanArchCqrs.Tests/Drive/LocalStorageMoveDeleteTests.cs`; mở rộng `tests/CleanArchCqrs.Tests/Quota/FolderProvisioning/StorageAdapterFolderIdempotencyTests.cs` theo đúng cách nó đang test adapter Google/OneDrive

**Interfaces:**
- Produces:
```csharp
Task MoveItemAsync(string itemId, string newParentFolderId, CancellationToken cancellationToken = default);
Task DeleteFolderAsync(string folderId, CancellationToken cancellationToken = default); // not-found = thành công
```
Cài đặt:
- Google: `Files.Get(fields=parents)` rồi `Files.Update` với `AddParents`/`RemoveParents`. Xoá dùng `Files.Delete`; 404 coi như xong.
- OneDrive: PATCH `parentReference.id`; DELETE item, 404 coi như xong.
- Local: `Directory.Move`/`File.Move`, xoá đệ quy. Kiểm tra đường dẫn đích nằm trong `_basePath`.
- S3: ném `NotSupportedException("Kho S3 chưa hỗ trợ cây thư mục.")`.
- Đồng thời xác minh: `DeleteFileAsync` của Google/OneDrive trả `true` khi gặp 404. Nếu chưa thì sửa, vì Task 10 xoá folder vật lý trước khi pipeline xoá file.

- [ ] **Step 1: Viết test:**
```csharp
[Fact] Local_MoveFolder_MovesDirectory()
[Fact] Local_MoveOutsideBasePath_Throws()
[Fact] Local_DeleteFolder_Missing_IsNoOp()
[Fact] GoogleDrive_MoveItem_SendsAddAndRemoveParents()
[Fact] GoogleDrive_DeleteFolder_404_IsSuccess()
[Fact] GoogleDrive_DeleteFile_404_ReturnsTrue()
[Fact] OneDrive_MoveItem_PatchesParentReference()
```
- [ ] **Step 2: Chạy test, phải FAIL.**
- [ ] **Step 3: Cài đặt.**
- [ ] **Step 4:** Chạy `dotnet build` (0 lỗi, kể cả project test) và `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~Storage"` → PASS.
- [ ] **Step 5: Commit** `feat(storage): di chuyen item va xoa folder tren provider`

---

### Task 9: Folder: tạo, xem con, đổi tên, di chuyển (cả file)

**Files:**
- Create (Application, `Features/Drive/`):
  - `Commands/CreateFolder/{CreateFolderCommand,CreateFolderCommandValidator}.cs`
  - `Commands/RenameFolder/…`, `Commands/MoveFolder/…`, `Commands/RenameFile/…`, `Commands/MoveFile/…`
  - `Queries/GetDriveChildren/GetDriveChildrenQuery.cs`
  - `DTOs/{FolderDto,DriveFileDto,BreadcrumbItemDto,DriveChildrenDto}.cs`
  - `Services/FolderNameRules.cs`
  - `Services/IPhysicalMoveService.cs`, `PhysicalMoveService.cs`
- Create (API): `src/CleanArchCqrs.API/Controllers/FoldersController.cs` (`api/folders`), `DriveController.cs` (`api/drive`)
- Modify: `src/CleanArchCqrs.API/Controllers/FilesController.cs` (`PATCH {id}`, `POST {id}/move`)
- Modify: `src/CleanArchCqrs.Application/Features/Files/Commands/ManageAccess/FileMutationService.cs:150-156,269+`: nhánh `AccessMutationKind.MoveFolder` (đường di chuyển folder cũ, chỉ sửa DB, không có ranh giới Drive) bị **chặn**, ném `BusinessRuleException("Hãy dùng chức năng di chuyển thư mục mới.")`. Xoá `MoveFolderAsync` private.
- Test: `tests/CleanArchCqrs.Tests/Drive/FolderCommandsTests.cs`, `FolderNameRulesTests.cs`, `PhysicalMoveServiceTests.cs`

**Interfaces:**
- Consumes: `IDriveAccessService` (Task 6), `IExternalFolderService` (Task 5), `IStorageService.MoveItemAsync` (Task 8).
- Produces:
  - `CreateFolderCommand(string Name, Guid? ParentFolderId, DriveKind Drive, Guid? DepartmentId) : IRequest<Result<FolderDto>>`
  - `RenameFolderCommand(Guid FolderId, string Name) : IRequest<Result<FolderDto>>`
  - `MoveFolderCommand(Guid FolderId, Guid? TargetParentFolderId) : IRequest<Result<FolderDto>>`
  - `RenameFileCommand(Guid FileId, string Name) : IRequest<Result<DriveFileDto>>`
  - `MoveFileCommand(Guid FileId, Guid? TargetFolderId) : IRequest<Result<DriveFileDto>>`
  - `GetDriveChildrenQuery(DriveKind Drive, Guid? DepartmentId, Guid? FolderId) : IRequest<Result<DriveChildrenDto>>`
  - `static class FolderNameRules { string? Validate(string name); string NextFreeName(string name, IEnumerable<string> siblings); }`. `NextFreeName("A", ["A","a (1)"]) == "A (2)"`, so sánh không phân biệt hoa thường.
  - `IPhysicalMoveService.MoveAsync(StorageNode moved, StorageNode? newParent, DriveRef drive, CancellationToken ct)`. Với mỗi `ExternalFolder` (hoặc file `StorageKey` trên provider của file) đang tồn tại của item: ensure folder cha mới trên **cùng provider**, rồi `MoveItemAsync`. Nếu một provider lỗi thì đảo ngược các provider đã chuyển, ném `BusinessRuleException("Không thể di chuyển trên kho lưu trữ, vui lòng thử lại.")`. Nếu đảo ngược cũng lỗi thì `LogError` kèm Id. Task 10 dùng lại service này khi khôi phục hoặc purge.

Hành vi:
- Create đặt `Folder.OwnerId` = người gọi, cho cả hai loại Drive. `FileAclQuery.ResolveFolderAsync` cần trường này; quyền với Kho chung đi theo quy tắc Drive (Task 6), không theo `OwnerId`.
- Lỗi nghiệp vụ trả `Result.Failure(message)`; từ chối truy cập ném `DriveAccessDeniedException`.
- Tên folder: trim; 1–255 ký tự; không chứa `/ \ : * ? " < > |`; không phải `.`/`..`. Sai thì "Tên thư mục không hợp lệ."
- Trùng tên folder anh em (chưa xoá, cùng Drive):
  - Create/Rename: lỗi "Đã có thư mục cùng tên trong thư mục này."
  - Move: tự đổi bằng `NextFreeName`.
- Tên file không cần duy nhất (giữ hành vi upload hiện tại). Rename file chỉ đổi DB vì tên vật lý của file là theo intent.
- Move:
  - Đích phải cùng Drive, chưa bị xoá.
  - Folder không được đi vào chính nó hoặc con cháu. Lỗi "Không thể di chuyển thư mục vào chính nó hoặc thư mục con của nó."
  - Đích trong thùng rác: lỗi "Thư mục đích không tồn tại hoặc đã bị xoá."
- Sau move:
  - Tăng `AuthorizationVersion` của folder/file được chuyển và của mọi file trong cây con.
  - Ghi `DocumentOutboxMessage` `EventType = "DocumentPermissionsChanged"` cho mỗi file bị ảnh hưởng, với IdempotencyKey riêng từng file (Global Constraints).
  - Thứ tự: thao tác provider trước, cập nhật DB sau. DB lỗi thì đảo ngược provider.
- `GetDriveChildren`:
  - Chỉ lấy mục chưa xoá.
  - Folder sắp theo tên, file theo `CreatedAt desc`.
  - Breadcrumb đi từ gốc xuống folder hiện tại, không gồm gốc Drive.
- `POST api/folders` không gửi `drive` thì mặc định `personal`. FE hiện gọi `{ name, parentId }`. Khi có `parentId`, Drive lấy theo folder cha.

- [ ] **Step 1: Viết test:**
```csharp
[Theory] [InlineData("")] [InlineData("   ")] [InlineData("a/b")] [InlineData("..")] [InlineData("x:y")]
         FolderName_Invalid_Rejected(string name)                               // Review Focus 1
[Fact] FolderName_256Chars_Rejected()
[Fact] NextFreeName_AppendsSuffix_CaseInsensitive()
[Fact] CreateFolder_AtPersonalRoot_SetsDriveFields_NoProviderCall()             // tạo vật lý là lazy
[Fact] CreateFolder_DuplicateSiblingName_Rejected()
[Fact] CreateFolder_SameNameAsTrashedSibling_Allowed()
[Fact] CreateFolder_InSharedDrive_ByEmployee_Denied()
[Fact] CreateFolder_InTrashedParent_Rejected()                                  // Review Focus 2
[Fact] CreateFolder_SetsOwnerIdToCaller()
[Fact] LegacyManageAccess_MoveFolder_Rejected()
[Fact] RenameFolder_OnlyChangesDb()
[Fact] MoveFolder_IntoOwnDescendant_Rejected()
[Fact] MoveFolder_IntoTrashedFolder_Rejected()                                  // Review Focus 3
[Fact] MoveFile_IntoTrashedFolder_Rejected()                                    // Review Focus 3
[Fact] MoveFolder_AcrossDrives_Rejected()
[Fact] MoveFolder_NameClash_GetsSuffix()
[Fact] MoveFolder_WithPhysicalCopiesOnTwoProviders_MovesOnBoth()
[Fact] MoveFolder_SecondProviderFails_RevertsFirst_DbUnchanged()
[Fact] MoveFolder_BumpsAuthorizationVersionOfDescendantFiles_AndWritesPermissionsChangedOutbox()
[Fact] GetDriveChildren_ReturnsBreadcrumbFoldersFiles_ExcludesTrashed()
```
- [ ] **Step 2: Chạy test, phải FAIL.**
- [ ] **Step 3: Cài đặt** command, query, validator, service, controller.
- [ ] **Step 4:** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~Drive"` → PASS.
- [ ] **Step 5: Commit** `feat(drive): tao/doi ten/di chuyen folder va file`

---

### Task 10: Thùng rác: xoá, khôi phục, xoá vĩnh viễn, dọn sạch, xem

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/Drive/Services/IDriveTrashService.cs`, `DriveTrashService.cs`
- Create:
  - `.../Drive/Commands/TrashFolder/…`, `RestoreFolder/…`, `PurgeFolder/…`, `EmptyTrash/…`
  - `.../Drive/Queries/GetDriveTrash/GetDriveTrashQuery.cs`
  - `.../Drive/DTOs/TrashItemDto.cs`
- Modify: `src/CleanArchCqrs.Application/Features/Files/Commands/ManageAccess/FileMutationService.cs:58-77`
- Modify: `FoldersController.cs`, `DriveController.cs` (route trong bảng hợp đồng)
- Test: `tests/CleanArchCqrs.Tests/Drive/DriveTrashTests.cs`

**Interfaces:**
- Consumes: `IDriveAccessService` (Task 6), `IQuotaReleaseWriter` (Task 7), `IStorageService.DeleteFolderAsync` (Task 8), `IPhysicalMoveService` và `FolderNameRules` (Task 9).
- Produces (service **không** dùng `ICurrentUserService`, để worker ở Task 11 dùng lại được):
```csharp
public interface IDriveTrashService
{
    Task TrashFolderAsync(Guid folderId, Guid actorUserId, CancellationToken ct);
    Task<Folder> RestoreFolderAsync(Guid folderId, CancellationToken ct);
    Task PurgeFolderAsync(Guid folderId, CancellationToken ct);   // chỉ folder IsDeleted && TrashedWithFolderId == null
    Task PurgeFileAsync(Guid fileId, CancellationToken ct);       // chỉ file Binned && TrashedWithFolderId == null
    Task<IReadOnlyList<TrashItemDto>> ListAsync(DriveKind kind, Guid driveOwnerId, DateTime nowUtc, CancellationToken ct);
}
```
- Commands: `TrashFolderCommand(Guid FolderId)`, `RestoreFolderCommand(Guid FolderId) : IRequest<Result<FolderDto>>`, `PurgeFolderCommand(Guid FolderId)`, `EmptyTrashCommand(DriveKind Drive, Guid? DepartmentId)`, `GetDriveTrashQuery(DriveKind Drive, Guid? DepartmentId) : IRequest<Result<IReadOnlyList<TrashItemDto>>>`. Tất cả kiểm tra quyền bằng `IDriveAccessService` rồi gọi service.

Hành vi:
- **Trash:**
  - Folder: `IsDeleted = true`, `DeletedAt`, `DeletedByUserId`, `TrashedWithFolderId = null`.
  - Mọi con cháu **chưa** bị xoá: đánh dấu như trên, nhưng `TrashedWithFolderId = folderId`.
  - File con cháu: thêm `Lifecycle = Binned`, `AuthorizationVersion++`, `ActiveSearchGenerationId = null`, outbox `"DocumentBinned"`.
  - Không gọi provider. Không trả quota.
- **Restore:**
  - Khôi phục folder và các mục có `TrashedWithFolderId == folderId`. File: `Lifecycle = Active`, outbox `"DocumentRestored"`.
  - Nếu cha của folder đang bị xoá hoặc không còn: `ParentFolderId = null`, **và di chuyển vật lý** về gốc Drive bằng `IPhysicalMoveService.MoveAsync(node, null, drive)`. Nếu không chuyển vật lý, lần purge cha sau đó sẽ xoá mất mục vừa khôi phục.
  - Tên trùng: `NextFreeName`.
- **Purge (folder X):**
  1. Gom cây con của X.
  2. **Cứu các mục con đang nằm trong thùng rác một cách độc lập** (`IsDeleted && TrashedWithFolderId == null`, tức là bị xoá trước X). Chúng còn thời hạn 30 ngày riêng và không được mất theo X:
     - Đặt `ParentFolderId`/`FolderId` = null.
     - Di chuyển vật lý về gốc Drive bằng `IPhysicalMoveService`.
     - Vẫn giữ trạng thái trong thùng rác với `DeletedAt` cũ.
     - Bỏ chúng (cùng cây con của chúng) ra khỏi tập purge.
  3. File trong tập purge: `Lifecycle = Purging`. Nếu `QuotaReleasedAt` null thì `IQuotaReleaseWriter.ReleaseAsync`, đặt `QuotaReleasedAt`. Outbox `"DocumentDeleted"`. Dùng lại pipeline xoá object hiện có.
  4. **Đọc trước** danh sách `(StorageProviderId, ExternalFolderId)` của X, rồi mới xoá các dòng `Folder` và `ExternalFolder` của tập purge.
  5. Sau commit, best-effort: `DeleteFolderAsync` cho danh sách đã đọc ở bước 4 (lỗi chỉ log).
- **`FileMutationService.ChangeLifecycleAsync`:**
  - Từ chối thao tác trên file có `TrashedWithFolderId != null` với `AuthorizationChangedException`. File đó chỉ đi theo folder.
  - Khi restore một file mà folder của nó đang bị xoá hoặc không còn: `FolderId = null` và di chuyển vật lý về gốc Drive (`IPhysicalMoveService`).
- **`ListAsync`:** gồm folder và file của Drive có `TrashedWithFolderId == null` và đang bị xoá.
  - `SizeBytes` của folder = tổng file trong cây.
  - `DaysLeft = max(0, 30 − (int)Math.Floor((nowUtc − DeletedAt).TotalDays))`.
  - Sắp theo `DeletedAt desc`.
- **Empty:** purge mọi mục trên cùng của Drive.

- [ ] **Step 1: Viết test:**
```csharp
[Fact] TrashFolder_MarksSubtree_WithTrashedWithFolderId_FilesBinned_QuotaStillCounted()
[Fact] TrashFolder_KeepsPreviouslyTrashedChildIndependent()      // con đã xoá trước vẫn TrashedWithFolderId = null
[Fact] RestoreFolder_RestoresOnlyItemsTrashedWithIt()
[Fact] RestoreFolder_ParentTrashed_MovesToDriveRoot()
[Fact] RestoreFolder_NameClash_GetsSuffix()
[Fact] PurgeFolder_ReleasesQuotaOnRecordedAllocations_DeletesRows()
[Fact] PurgeFolder_CallsDeleteFolderOnEachProviderMapping()
[Fact] PurgeFolder_ProviderDeleteFails_StillCommitsDb()
[Fact] PurgeFolder_IndependentlyTrashedChild_IsMovedToRootPhysically_AndKeepsDeletedAt()   // spec §5 anti-goal 3
[Fact] RestoreFolder_ParentTrashed_MovesPhysicallyToDriveRoot()
[Fact] FileRestore_WhenTrashedWithFolder_Rejected()
[Fact] FileRestore_FolderGone_MovesToRoot_PhysicallyToo()
[Fact] ListTrash_ShowsTopLevelOnly_WithDaysLeft()                 // DeletedAt = now−10.5 ngày → DaysLeft 20
[Fact] EmptyTrash_PurgesAllTopLevelItems()
[Fact] TrashOps_OnOtherUsersDrive_Denied()
```
- [ ] **Step 2: Chạy test, phải FAIL.**
- [ ] **Step 3: Cài đặt.**
- [ ] **Step 4:** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~Drive|FullyQualifiedName~Files"` → PASS.
- [ ] **Step 5: Commit** `feat(drive): thung rac cho folder va file`

---

### Task 11: Worker tự xoá hẳn sau 30 ngày

**Files:**
- Create: `src/CleanArchCqrs.Infrastructure/Workers/TrashPurgeWorker.cs`
- Modify: `src/CleanArchCqrs.Infrastructure/DependencyInjection/DependencyInjection.cs` (`AddHostedService`)
- Test: `tests/CleanArchCqrs.Tests/Drive/TrashPurgeWorkerTests.cs`

**Interfaces:**
- Consumes: `IDriveTrashService.PurgeFolderAsync/PurgeFileAsync` (Task 10), `DriveDefaults.TrashRetentionDays` (Task 1).
- Produces: `public sealed class TrashPurgeWorker(IServiceScopeFactory scopes, ILogger<TrashPurgeWorker> logger) : BackgroundService`, với `public Task<int> ProcessAsync(DateTime nowUtc, CancellationToken ct)`. Hàm trả số mục đã purge. Chạy theo `PeriodicTimer` 1 giờ, mỗi vòng tối đa 100 mục. Lỗi một mục thì log rồi chạy tiếp (mẫu `QuotaGrantExpiryWorker`).

- [ ] **Step 1: Viết test:**
```csharp
[Fact] Process_PurgesTopLevelItemsOlderThan30Days()               // DeletedAt = now−30d−1m → purged
[Fact] Process_KeepsItemsYoungerThan30Days()                      // now−29d → giữ
[Fact] Process_IgnoresItemsTrashedWithFolder()
[Fact] Process_OneFailure_ContinuesWithOthers()
```
- [ ] **Step 2: Chạy test, phải FAIL.**
- [ ] **Step 3: Cài đặt** và đăng ký hosted service.
- [ ] **Step 4:** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~TrashPurgeWorker"` → PASS.
- [ ] **Step 5: Commit** `feat(drive): worker tu xoa han sau 30 ngay`

---

### Task 12: Bàn giao vào Kho chung, dọn mã cũ, seed, xoá cột cũ, chạy toàn bộ

**Files:**
- Modify: `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/OffboardDepartmentAdmin/OffboardDepartmentAdminCommandHandler.cs:330-360`, `AssignVacantDepartmentLead/AssignVacantDepartmentLeadCommandHandler.cs`
- Modify: `src/CleanArchCqrs.Application/Features/Users/Queries/GetMyFiles/GetMyFilesQueryHandler.cs` (bỏ logic `personalFolder`; lọc `DriveKind == Personal && DriveOwnerId == userId` cho filter `mine`)
- Modify: `src/CleanArchCqrs.Infrastructure/Persistence/DbInitializer.cs:340-440`
- Modify: các entity, cấu hình, DTO còn đọc `Tenant.StorageProviderId`, `Tenant/Department/User.ExternalStorageFolderId`, `Folder.CloudFolderId`. Tìm bằng `grep -rn "ExternalStorageFolderId\|CloudFolderId\|\.StorageProviderId" src/ --include=*.cs` (trừ `FileEntry.StorageProviderId`, `QuotaAllocation.StorageProviderId`, `ExternalFolder.StorageProviderId`).
- Create: migration `DropSingleProviderColumns`
- Test: `tests/CleanArchCqrs.Tests/TenantAdmin/OffboardHandoverToSharedDriveTests.cs`

**Interfaces:**
- Consumes: mọi task trước.

Hành vi:
- **Offboard:** folder bàn giao được tạo với `DriveKind = DepartmentShared`, `DriveOwnerId = departmentId`, `ParentFolderId = null`, `OwnerId` = người cũ.
  - Chỉ chuyển folder và file `DriveKind == Personal && DriveOwnerId == oldAdmin.Id` vào đó. Đổi `DriveKind/DriveOwnerId` của chúng sang Kho chung. Di chuyển vật lý các folder cấp gốc và file ở gốc Drive cá nhân sang folder bàn giao bằng `IPhysicalMoveService` (Task 9).
  - Tăng `AuthorizationVersion` và ghi outbox `"DocumentPermissionsChanged"`.
  - `InterimHandoverFolderId` vẫn trỏ tới folder này.
  - Bỏ mọi tra cứu "gốc Tenant/gốc Department".
- **Quota khi offboard** thay cho đoạn hiện tại đang gán tay (dòng 291-299 và 400-480):
  - Gọi `IQuotaAllocationService.TransferOwnerAsync(User, oldAdmin.Id, DepartmentShared, departmentId)`. Toàn bộ phần quota của Trưởng phòng cũ (cả phần đã dùng) chuyển sang Kho chung, nơi chứa file bàn giao. File vẫn trỏ đúng phần nên purge sau này trả quota đúng chỗ.
  - **Bỏ** việc cộng `reclaimedQuotaBytes`/`transferredBytes` vào `UserStorageQuota` của người tiếp nhận, và bỏ `VacantLeadQuotaBytes`: người tiếp nhận quản lý file qua Kho chung. Trường `ReclaimedQuotaBytes` trong DTO kết quả = tổng `GrantedBytes` đã chuyển.
  - Chạy trong transaction Serializable (Global Constraints).
- **Seed:**
  - Tạo phần quota cấp Tenant cho tenant mẫu trên provider mặc định.
  - Tạo phần con cho department và employee mẫu qua `IQuotaAllocationService`, hoặc tạo dòng trực tiếp với số khớp.
  - Bỏ `UserStorageQuota` của TenantAdmin.
  - Không tạo dòng `Folder` gốc nào.
- **Xoá cột:** `Tenant.StorageProviderId` (+ navigation `StorageProvider.Tenants`), `ExternalStorageFolderId` ×3, `Folder.CloudFolderId`. Mọi chỗ đọc các cột này chuyển sang `QuotaAllocation`/`ExternalFolder`, hoặc bỏ trường khỏi DTO. `DepartmentStorageSummaryDto` bỏ `StorageProvider*`, vì người dùng không thấy provider.

- [ ] **Step 1: Viết test:**
```csharp
[Fact] Offboard_CreatesHandoverFolderInSharedDrive_MovesOnlyPersonalItems()
[Fact] Offboard_HandoverFiles_KeepQuotaAllocation()
[Fact] Offboard_TransfersOldAdminAllocationsToSharedDrive_AggregatesMatchAllocations()  // Σ Granted phần DepartmentShared == Department.SharedQuotaBytes; UserStorageQuota cũ = 0/0
[Fact] Offboard_PurgeHandoverFile_ReleasesSharedDriveUsage()
[Fact] AssignVacantLead_NewAdminCanReadHandoverFiles()   // qua AccessPolicyEvaluator (Task 6)
[Fact] GetMyFiles_Mine_ReturnsOnlyOwnPersonalDriveFiles()
```
- [ ] **Step 2: Chạy test, phải FAIL.**
- [ ] **Step 3: Cài đặt**, xoá cột, tạo migration `DropSingleProviderColumns`.
- [ ] **Step 4: Kiểm chứng toàn bộ:**
  - `dotnet build dotnet-clean-architecture-cqrs-starter.sln` → 0 error.
  - `dotnet test tests/CleanArchCqrs.Tests` → 0 failed.
  - `dotnet test tests/CloudDms.UnitTests` → 0 failed (gồm test kiến trúc tầng).
  - `dotnet test tests/CloudDms.IntegrationTests` → 0 failed (cần Docker; nếu môi trường không có Docker thì báo rõ là chưa chạy được).
  - Reset DB dev và chạy API với `Database:InitializeOnStartup=true` → migrate + seed không lỗi.
- [ ] **Step 5: Commit** `refactor(drive): ban giao vao Kho chung, bo cot don provider`
