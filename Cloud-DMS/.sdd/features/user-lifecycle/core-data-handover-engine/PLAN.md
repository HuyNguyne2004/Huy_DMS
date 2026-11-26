# SDD Phase 2: Architecture Plan — Core Data Handover Engine (Pha 2: TransferUserAssetsAsync)

- **Feature Slug:** `core-data-handover-engine`
- **Module:** `UserLifecycle`
- **Target Component:** `IDataHandoverEngine.TransferUserAssetsAsync` (Cỗ máy Bàn giao Tài sản số Linh hoạt Đích đến Dùng chung)
- **Version:** `1.1.0`
- **Status:** `PENDING HUMAN REVIEW`
- **Inherited Depth:** `DETAILED`
- **Spec Reference:** [`SPEC.md`](file:///d:/Ky/9/DoAn_2/Cloud-DMS/.sdd/features/user-lifecycle/core-data-handover-engine/SPEC.md) (v1.1.0 `APPROVED`)
- **Architecture Profile:** `.NET 8 / EF Core 8 / MySQL Clean Architecture (Domain -> Application -> Infrastructure)`

---

## 1. Architectural Approach & Design Patterns

### 1.1. Triết lý "Vỏ riêng — Ruột chung" (Separation of Concerns)
Phần chuyển giao tài sản số (Files & Folders) được trừu tượng hóa và đóng gói thành một phương thức hạt nhân đa năng: `TransferUserAssetsAsync` trong `IDataHandoverEngine`:
- **Ruột chung (Core Handover Engine):**
  - Chịu trách nhiệm 100% về: thuật toán duyệt cây thư mục theo lô (Level-by-Level BFS) chống N+1, re-parenting thông minh, bảo toàn dấu vết tác giả (`OwnerId`), bảo lưu và thu hồi `FileShare`, xử lý tệp tin trong thùng rác (`IgnoreQueryFilters`), phát sinh Outbox event (`DocumentPermissionsChanged`), và trích xuất danh sách nodes cho Physical Move.
- **Vỏ riêng (Feature Command Handlers):**
  - `OffboardDepartmentAdminCommandHandler`: Xác thực quyền `TenantAdmin`, gọi `RevokeUserAccessAsync`, gọi `TransferUserAssetsAsync` với `DestinationDriveKind = DepartmentShared`, điều chuyển Quota Allocation sang Kho chung, xử lý kịch bản Email mời / Thăng chức Lead.
  - `OffboardEmployeeCommandHandler`: Xác thực quyền `DepartmentAdmin`, gọi `RevokeUserAccessAsync`, gọi `TransferUserAssetsAsync` với `DestinationDriveKind = Personal` (của đồng nghiệp/Lead) HOẶC `DepartmentShared`, điều chuyển Quota cá nhân.

### 1.2. Destination Specification Pattern (Tham số hóa Điểm đến Linh hoạt)
Thay vì code cứng `TargetUserId`, Engine sử dụng bản ghi tham số `TransferAssetsRequest`:
```csharp
public sealed record TransferAssetsRequest(
    Guid TenantId,
    Guid SourceUserId,
    string SourceUserFullName,
    DriveKind DestinationDriveKind,     // Personal HOẶC DepartmentShared
    Guid DestinationDriveOwnerId,      // TargetUserId (nếu Personal) HOẶC DepartmentId (nếu DeptShared)
    Guid? OwningDepartmentId           // DepartmentId quản lý dữ liệu
);
```
Nhờ mô hình này, một hàm duy nhất có thể chuyển dữ liệu vào bất kỳ không gian nào (Kho cá nhân hoặc Kho chung phòng ban) mà không cần phân nhánh mã nguồn lặp lại.

### 1.3. Thuật toán Duyệt Cây Thư mục theo Lô (Batch BFS Query chống N+1)
1. **Một truy vấn gom cụm duy nhất:** Truy vấn tất cả các folder cá nhân của người cũ bằng `.Where(f => f.DriveKind == DriveKind.Personal && f.DriveOwnerId == sourceUserId).IgnoreQueryFilters()`.
2. **In-memory Tree Graph:** Sử dụng cấu trúc `HashSet<Guid> personalFolderIds` để phân loại:
   - **Root Personal Folders:** Là các folder `!f.IsDeleted` mà không có cha (`!ParentFolderId.HasValue`) hoặc cha của nó không nằm trong tập folder của người cũ (`!personalFolderIds.Contains(ParentFolderId.Value)`). Chỉ các folder này mới được re-parent vào Thư mục Bàn giao (`ParentFolderId = handoverFolder.Id`).
   - **Child Folders:** Giữ nguyên liên kết cha-con hiện tại, chỉ cập nhật `DriveKind`, `DriveOwnerId`, `DepartmentId`.
   - **Trashed Folders (`IsDeleted == true`):** Cập nhật `DriveKind` và `DriveOwnerId` để đồng bộ Quota pool nhưng **không re-parent** nhằm giữ nguyên cấu trúc thùng rác.
3. **Loose Root Files Re-parenting:** Các file không nằm trong bất kỳ folder con nào của người cũ sẽ được gắn trực tiếp vào Thư mục Bàn giao (`FolderId = handoverFolder.Id`).

---

## 2. REQ-to-Component Mapping

| Requirement (SPEC EARS) | Hành vi kỹ thuật | Entity & Thuộc tính tác động |
| :--- | :--- | :--- |
| **EARS-06, 07** (Container Provisioning) | Khởi tạo Thư mục Bàn giao `[Bàn giao] {FullName} - {Date}` tại điểm đến | Bảng `Folders` (`DriveKind`, `DriveOwnerId`, `DepartmentId`, `OwnerId = sourceUserId`, `ParentFolderId = null`) |
| **EARS-08, 09** (Root Folders Relocation & Batch BFS) | Re-parent Root Folders vào container; cập nhật `DriveKind`, `DriveOwnerId`, `DepartmentId` cho toàn bộ folders | Bảng `Folders` (`ParentFolderId`, `DriveKind`, `DriveOwnerId`, `DepartmentId`, `UpdatedAt`) |
| **EARS-10** (Batch Files Transfer & Loose Files) | Re-parent Loose Files vào container; cập nhật `DriveKind`, `DriveOwnerId`, `OwningDepartmentId`, `AuthorizationVersion++` | Bảng `FileEntries` (`FolderId`, `DriveKind`, `DriveOwnerId`, `OwningDepartmentId`, `AuthorizationVersion`, `UpdatedAt`) |
| **EARS-11** (Audit Trail Preservation) | Giữ nguyên `OwnerId = sourceUserId` trên cả `Folder` và `FileEntry` | `Folder.OwnerId`, `FileEntry.OwnerId` (Không thay đổi) |
| **EARS-12** (Trashed Items Consistency) | Dùng `.IgnoreQueryFilters()`; cập nhật `DriveKind` cho items xóa mềm nhưng không re-parent | `Folder.DriveKind`, `FileEntry.DriveKind` (Filter: `IsDeleted == true`) |
| **EARS-13, 14** (FileShare Preservation & Revocation) | Giữ nguyên shares người cũ chia sẻ; xóa shares người khác chia sẻ cho người cũ | Bảng `FileShares` (`RemoveRange(Where(SharedWithUserId == sourceUserId))`) |
| **EARS-15** (Outbox Event Synchronization) | Thêm bản ghi `DocumentOutboxMessage` loại `DocumentPermissionsChanged` | Bảng `DocumentOutboxMessages` (`Status = Pending`, `EventType = DocumentPermissionsChanged`) |
| **EARS-16** (Physical Move Candidate Extraction) | Trích xuất `RootFoldersToMove` và `LooseFilesToMove` vào DTO kết quả | `TransferAssetsResult` (Phục vụ tầng Caller di chuyển vật lý ngoài transaction) |
| **EARS-17** (Source User Not Found) | Kiểm tra tồn tại user, ném `ArgumentException` nếu không tìm thấy | Preflight check `_context.Users.AnyAsync` |
| **EARS-18** (Self Transfer in Personal Mode) | Kiểm tra `DestinationDriveKind == Personal && SourceUserId == DestinationDriveOwnerId` | Preflight check, ném `ArgumentException` |

---

## 3. Data Flow Diagram

```mermaid
sequenceDiagram
    autonumber
    actor Caller as Feature Command Handler
    participant Engine as DataHandoverEngine
    participant DB as IApplicationDbContext (MySQL)

    Caller->>Engine: TransferUserAssetsAsync(request, ct, autoSaveChanges: false)
    
    Engine->>DB: 1. Kiểm tra SourceUser tồn tại & chống Self-transfer
    alt Dữ liệu không hợp lệ
        Engine-->>Caller: Throw ArgumentException
    end

    Engine->>DB: 2. Tạo Thư mục Bàn giao Container: [Bàn giao] {FullName} - {yyyy-MM-dd}
    
    Engine->>DB: 3. Quét Folders cá nhân (.IgnoreQueryFilters()):
    Note over Engine: Xác định Root Folders (không có cha trong tập)<br/>Cập nhật DriveKind, DriveOwnerId, DepartmentId<br/>Re-parent Root Folders vào Container (bỏ qua trashed)

    Engine->>DB: 4. Quét Files cá nhân (.IgnoreQueryFilters()):
    Note over Engine: Xác định Loose Files (không nằm trong folder)<br/>Cập nhật DriveKind, DriveOwnerId, OwningDepartmentId<br/>Re-parent Loose Files vào Container (bỏ qua trashed)<br/>Tăng AuthorizationVersion++

    Engine->>DB: 5. Thu hồi chia sẻ: RemoveRange(FileShares.Where(SharedWithUserId == sourceUserId))
    Engine->>DB: 6. Ghi Outbox: AddRange(DocumentOutboxMessages with "DocumentPermissionsChanged")

    opt Nếu autoSaveChanges == true
        Engine->>DB: SaveChangesAsync(ct)
    end

    Engine-->>Caller: Trả về TransferAssetsResult (Thống kê, RootFolders, LooseFiles)
    
    opt Caller di chuyển vật lý (Best-effort ngoài Transaction)
        Caller->>Caller: _physicalMoveService.MoveAsync (RootFolders)
        Caller->>Caller: storageService.MoveItemAsync (LooseFiles)
    end
```

---

## 4. Components & Layer Structure

### 4.1. Application Layer (Contracts)
- **File:** `src/CleanArchCqrs.Application/Common/Interfaces/IDataHandoverEngine.cs`
```csharp
namespace CleanArchCqrs.Application.Common.Interfaces;

public sealed record TransferAssetsRequest(
    Guid TenantId,
    Guid SourceUserId,
    string SourceUserFullName,
    DriveKind DestinationDriveKind,
    Guid DestinationDriveOwnerId,
    Guid? OwningDepartmentId
);

public sealed record TransferAssetsResult(
    Guid SourceUserId,
    Guid HandoverFolderId,
    string HandoverFolderName,
    int TransferredFilesCount,
    long TransferredBytes,
    int TransferredFoldersCount,
    IReadOnlyList<Folder> RootFoldersToMove,
    IReadOnlyList<FileEntry> LooseFilesToMove,
    DateTime TransferredAt
);

public interface IDataHandoverEngine
{
    Task<RevokeAccessResult> RevokeUserAccessAsync(
        Guid userId, 
        CancellationToken ct = default, 
        bool autoSaveChanges = false);

    Task<TransferAssetsResult> TransferUserAssetsAsync(
        TransferAssetsRequest request,
        CancellationToken ct = default,
        bool autoSaveChanges = false);
}
```

### 4.2. Infrastructure Layer (Implementation)
- **File:** `src/CleanArchCqrs.Infrastructure/Services/DataHandoverEngine.cs`
  - Đã có sẵn DI Scoped từ Pha 1.
  - Mở rộng thêm phương thức `TransferUserAssetsAsync` hiện thực đầy đủ quy trình 8 bước:
    1. Preflight validation (User existence, anti-self transfer).
    2. Container handover folder creation.
    3. Folders querying, re-parenting, and DriveKind transition (handling trashed items).
    4. Files querying, re-parenting loose files, DriveKind transition, and `AuthorizationVersion++`.
    5. Cleanup incoming `FileShares`.
    6. Batch creation of `DocumentOutboxMessage` (`DocumentPermissionsChanged`).
    7. Conditional `SaveChangesAsync`.
    8. Package and return `TransferAssetsResult`.

### 4.3. Test Project (Unit Tests)
- **File:** `tests/CleanArchCqrs.Tests/UserLifecycle/DataHandoverEngineTransferTests.cs`
  - 8 test cases chuyên biệt kiểm chứng 100% các nhánh rẽ và kịch bản (Kho chung, Kho cá nhân, Thùng rác, Outbox, Exception).

---

## 5. State-Change Classification & Checkpoints

| Thao tác Entity | Trạng thái trước | Trạng thái sau | Checkpoint xác thực |
| :--- | :--- | :--- | :--- |
| **Thư mục Bàn giao Container** | Chưa tồn tại | Khởi tạo mới với `Name = [Bàn giao]...` | Thuộc đúng `DestinationDriveKind` và `DestinationDriveOwnerId`. |
| **Root Personal Folders** | `ParentFolderId = null` hoặc Folder khác | `ParentFolderId = handoverFolder.Id` | Gắn đúng vào container bàn giao. |
| **Child Folders** | `ParentFolderId = X` | Giữ nguyên `ParentFolderId = X` | Không phá vỡ phân cấp cây thư mục con. |
| **Trashed Folders & Files** | `DriveKind = Personal`, `IsDeleted = true` | `DriveKind = DestinationDriveKind`, `IsDeleted = true` | Chuyển Quota pool nhưng **không đổi cha**. |
| **Loose Root Files** | `FolderId = null` | `FolderId = handoverFolder.Id` | Gắn vào container bàn giao. |
| **Files trong Folder** | `FolderId = Y` | Giữ nguyên `FolderId = Y` | Không bị kéo ra khỏi folder cha của nó. |
| **OwnerId của Files & Folders** | `OwnerId = sourceUserId` | `OwnerId = sourceUserId` | **Bắt buộc giữ nguyên để lưu vết kiểm toán.** |
| **DocumentOutboxMessages** | Chưa có | Bản ghi `DocumentPermissionsChanged` | 1 outbox message tương ứng cho mỗi file được chuyển. |
| **FileShares** | Người khác share cho sourceUser | Bị xóa khỏi bảng `FileShares` | Không còn quyền truy cập file người khác. |

---

## 6. Consistency Map (Ma trận Kiểm chứng 8 Test Cases)

| Requirement | Mục tiêu kiểm thử | Phương thức Test | Verification Command |
| :--- | :--- | :--- | :--- |
| **EARS-06, 07, 08, 09, 10** | Bàn giao sang Kho chung phòng ban (`DepartmentShared`) | `Transfer_Should_CreateContainer_And_RelocateRoots_InSharedDrive` | `dotnet test --filter FullyQualifiedName~DataHandoverEngineTransferTests` |
| **EARS-06, 07, 08, 09, 10** | Bàn giao sang Kho cá nhân của người nhận (`Personal`) | `Transfer_Should_CreateContainer_And_RelocateRoots_InPersonalDrive` | `dotnet test --filter FullyQualifiedName~DataHandoverEngineTransferTests` |
| **EARS-08, 10** | Xử lý Loose Root Files và bảo lưu Child Files trong thư mục | `Transfer_Should_RelocateLooseFiles_And_PreserveChildFiles` | `dotnet test --filter FullyQualifiedName~DataHandoverEngineTransferTests` |
| **EARS-11** | Bảo toàn Audit Trail (`OwnerId = sourceUserId`) | `Transfer_Should_PreserveOwnerId_ForAuditTrail` | `dotnet test --filter FullyQualifiedName~DataHandoverEngineTransferTests` |
| **EARS-12** | Đồng bộ Thùng rác (`IsDeleted = true`) không re-parent | `Transfer_Should_UpdateDriveKind_ForTrashedItems_WithoutReparenting` | `dotnet test --filter FullyQualifiedName~DataHandoverEngineTransferTests` |
| **EARS-13, 14** | Bảo lưu Outgoing FileShares & xóa Incoming FileShares | `Transfer_Should_PreserveOutgoingShares_And_RemoveIncomingShares` | `dotnet test --filter FullyQualifiedName~DataHandoverEngineTransferTests` |
| **EARS-15** | Phát sinh Outbox Message `DocumentPermissionsChanged` | `Transfer_Should_GenerateOutboxMessages_ForDownstreamSync` | `dotnet test --filter FullyQualifiedName~DataHandoverEngineTransferTests` |
| **EARS-17, 18** | Ngoại lệ khi User không tồn tại hoặc Self-transfer Personal | `Transfer_WhenInvalidInput_Should_ThrowArgumentException` | `dotnet test --filter FullyQualifiedName~DataHandoverEngineTransferTests` |

---

## 7. Dependencies & Implementation Sequence (4 Bước Thực thi)

1. **Bước 1 — Cập nhật Contract (`IDataHandoverEngine.cs`):**
   - Bổ sung record `TransferAssetsRequest`, `TransferAssetsResult` và phương thức `TransferUserAssetsAsync`.
   - Lệnh verify: `dotnet build "Cloud-DMS\src\CleanArchCqrs.Application\CleanArchCqrs.Application.csproj"`
2. **Bước 2 — Triển khai Phương thức trong Infrastructure (`DataHandoverEngine.cs`):**
   - Viết code thực hiện 8 bước cho `TransferUserAssetsAsync` tối ưu hóa batch query.
   - Lệnh verify: `dotnet build "Cloud-DMS\src\CleanArchCqrs.Infrastructure\CleanArchCqrs.Infrastructure.csproj"`
3. **Bước 3 — Xây dựng Bộ Unit Test Suite (`DataHandoverEngineTransferTests.cs`):**
   - Tạo file test với đầy đủ 8 test cases kiểm chứng trọn vẹn EARS-06 đến EARS-18.
   - Lệnh verify: `dotnet test "Cloud-DMS\tests\CleanArchCqrs.Tests\CleanArchCqrs.Tests.csproj" --filter "FullyQualifiedName~DataHandoverEngineTransferTests"`
4. **Bước 4 — Tích hợp & Refactor Handlers tiêu thụ:**
   - Cập nhật `OffboardDepartmentAdminCommandHandler.cs` để gọi `_dataHandoverEngine.TransferUserAssetsAsync`, loại bỏ hơn 100 dòng code thủ công.
   - Chạy toàn bộ test suites hồi quy: `dotnet test "Cloud-DMS\tests\CleanArchCqrs.Tests\CleanArchCqrs.Tests.csproj" --filter "FullyQualifiedName~Offboard|FullyQualifiedName~DataHandover"`

---

## 8. Risks & Mitigations

1. **Rủi ro Cây thư mục sâu gây quá tải bộ nhớ:**
   - *Nguy cơ:* Người dùng có hàng nghìn thư mục lồng nhau.
   - *Biện pháp:* Truy vấn toàn bộ danh sách thư mục của user bằng một câu lệnh đơn giản theo `DriveOwnerId`, chỉ lấy các cột cần thiết (Projection). Sau đó xử lý phân loại Root/Child trên In-memory RAM cực nhanh (O(N)), không gọi thêm bất kỳ câu truy vấn lồng nhau nào.
2. **Rủi ro Bỏ sót Tệp tin trong Thùng rác:**
   - *Nguy cơ:* Nếu EF Core áp dụng Global Query Filter `IsDeleted == false`, các file rác sẽ bị bỏ lại trong không gian cũ, gây sai lệch thống kê dung lượng Quota pool.
   - *Biện pháp:* Bắt buộc áp dụng `.IgnoreQueryFilters()` trên cả hai truy vấn `Folders` và `FileEntries`.
3. **Rủi ro Xung đột IDOR (Chuyển nhầm tổ chức khác):**
   - *Biện pháp:* Preflight check bắt buộc xác nhận `SourceUser.TenantId == request.TenantId`.

---

## 9. AI Recommendation và Human Final Review

### AI Recommendation
- **Status:** `PENDING HUMAN REVIEW`
- **Đề xuất:** Phê duyệt bản kế hoạch kiến trúc PLAN.md v1.1.0 cho phương thức `TransferUserAssetsAsync` thuộc `core-data-handover-engine`. Kế hoạch bao phủ trọn vẹn 14 yêu cầu EARS mới (EARS-06 đến EARS-19), chuẩn bị sẵn sàng cho bước lập `TASKS.md` và thực thi mã nguồn.

### Human Final Review
- **Status:** `APPROVED`
- **Reviewer:** Authorized Human Reviewer (Project Owner)
- **Decision:** APPROVED
- **Reviewed At:** 2026-10-30T00:35:00+07:00
- **Notes / Adjustments:** Phê duyệt kế hoạch triển khai Pha 2: TransferUserAssetsAsync cho Core Data Handover Engine.
