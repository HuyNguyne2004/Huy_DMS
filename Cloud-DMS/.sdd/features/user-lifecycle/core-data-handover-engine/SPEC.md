# SPEC: Core Data Handover Engine (Cỗ máy Bàn giao Dữ liệu & Thu hồi Quyền Dùng chung)

- **Feature Slug:** `core-data-handover-engine`
- **Module:** `UserLifecycle`
- **Version:** `1.1.0`
- **Status:** `PENDING HUMAN REVIEW`
- **Spec Depth:** `DETAILED`
- **Methodology Profile:**
  - Depth: `DETAILED`
  - Rationale: Cung cấp dịch vụ cốt lõi dùng chung (`IDataHandoverEngine`) xử lý các thao tác nhạy cảm an ninh cao (Zero-Day Access Revocation, Token Purge, In-flight Session Cleanup) và giải thuật duyệt cây thư mục khối lượng lớn theo lô (Batch File/Folder Transfer chống N+1) với mô hình Đích đến Linh hoạt (Personal Drive hoặc Department-Shared Drive) trong kiến trúc Clean Architecture & Multi-Tenant.
  - Risk Posture: `HIGH` (Bảo mật tài khoản, toàn vẹn cây thư mục, hiệu năng CSDL chống N+1, bảo tồn liên kết thùng rác, tính nguyên tử của giao dịch).
  - Review Route: `Architecture & Security Review Mandatory`

---

## 1. Context & Goal

Trong hệ thống Quản lý Tài liệu Doanh nghiệp (Cloud-DMS), các quy trình nghỉ việc và chuyển giao vị trí (`OffboardEmployee`, `OffboardDepartmentAdmin`, `AssignVacantDepartmentLead`, `OffboardTenantAdmin`) đều có chung hai tác vụ kỹ thuật nặng nề và phức tạp nhất:
1. **Thu hồi quyền tức thì & Dọn dẹp phiên (Pha 1 — `RevokeUserAccessAsync` - COMPLETED):** Vô hiệu hóa tài khoản, tăng phiên cấp quyền để chặn JWT cũ trong 0 giây, xóa Refresh Tokens, hủy upload sessions pending và giải phóng quota giữ chỗ.
2. **Chuyển giao toàn bộ tài sản số linh hoạt đích đến (Pha 2 — `TransferUserAssetsAsync`):** Tạo Thư mục Bàn giao chuẩn, duyệt toàn bộ cây thư mục con và tệp tin, chuyển đổi sang đích đến phù hợp (**Kho cá nhân** của người tiếp quản HOẶC **Kho dùng chung** của phòng ban), bảo tồn lịch sử tác giả (`OwnerId`), bảo lưu chia sẻ nội bộ, xử lý thùng rác, và phát sinh outbox event.

Mục tiêu của **`core-data-handover-engine`** là đóng gói toàn bộ thuật toán và nghiệp vụ kỹ thuật này vào một dịch vụ duy nhất: **`IDataHandoverEngine`**, giúp loại bỏ 100% mã trùng lặp giữa các Role Handlers, tối ưu hóa hiệu năng truy vấn CSDL và bảo đảm chuẩn an ninh cao nhất trên toàn hệ thống.

---

## 2. Actors, Consumers & Target Entities

- **Direct Consumers (Các thành phần gọi trực tiếp):**
  - `OffboardDepartmentAdminCommandHandler`: Bàn giao toàn bộ tài liệu Trưởng phòng vào Kho chung phòng ban (`DriveKind.DepartmentShared`, `DriveOwnerId = DepartmentId`).
  - `OffboardEmployeeCommandHandler`: Bàn giao tài liệu Nhân viên vào Kho cá nhân người tiếp nhận (`DriveKind.Personal`, `DriveOwnerId = TargetUserId`) HOẶC gom về Kho chung phòng ban.
  - `AssignVacantDepartmentLeadCommandHandler`: Bàn giao Thư mục tạm giữ của phòng ban sang Trưởng phòng mới.
  - `OffboardTenantAdminCommandHandler`: Tương lai.
- **Target Entities (Thực thể chịu tác động):**
  - `User`: Trạng thái `IsActive`, `AuthorizationVersion`, `DepartmentId`.
  - `Folder` & `FileEntry`: Cập nhật `DriveKind`, `DriveOwnerId`, `ParentFolderId`/`FolderId`, `OwningDepartmentId`, `AuthorizationVersion++`, giữ nguyên `OwnerId`.
  - `RefreshToken` & `EmailVerificationToken`: Xóa và vô hiệu hóa (`IsUsed = true`).
  - `FileUploadSession` & `QuotaReservation`: Trạng thái `Failed`, `Released`.
  - `FileShare`: Bảo lưu chia sẻ nội bộ, thu hồi chia sẻ tới người cũ.
  - `DocumentOutboxMessage`: Bản ghi sự kiện `DocumentPermissionsChanged`.

---

## 3. Functional Requirements (EARS)

### Nhóm 1: Thu hồi Quyền hạn Tức thì & Dọn dẹp Phiên (`RevokeUserAccessAsync` - Pha 1 COMPLETED)
- **EARS-01 (Event-driven):** `WHEN` caller gọi `RevokeUserAccessAsync(userId)`, hệ thống `SHALL` đặt `user.IsActive = false` và tăng giá trị `user.AuthorizationVersion` lên 1 đơn vị.
- **EARS-02 (Event-driven):** `WHEN` thu hồi quyền hạn, hệ thống `SHALL` xóa toàn bộ các bản ghi `RefreshToken` của `userId` và đánh dấu `IsUsed = true` cho toàn bộ các `EmailVerificationToken` chưa sử dụng của tài khoản đó.
- **EARS-03 (Event-driven / Session Cleanup):** `WHEN` thu hồi quyền hạn, hệ thống `SHALL` cập nhật trạng thái toàn bộ các `FileUploadSession` đang ở trạng thái `Pending` hoặc `Completing` của user sang `Failed`, đồng thời đưa `ReservedBytes = 0` và `QuotaReservedBytes = 0`.
- **EARS-04 (Event-driven / Quota Reservation Cleanup):** `WHEN` thu hồi quyền hạn, hệ thống `SHALL` chuyển đổi toàn bộ `QuotaReservation` đang ở trạng thái `Pending` của user sang trạng thái `Released` và đưa `SizeBytes = 0`.
- **EARS-05 (Event-driven / Quota Reclaim):** `WHEN` thu hồi quyền hạn, hệ thống `SHALL` thu hồi hạn mức cá nhân của user (`userQuota.QuotaBytes = 0`, `userQuota.UsedBytes = 0`) và trả về tổng số byte hạn mức ban đầu (`ReclaimedQuotaBytes`) trong kết quả để caller tái phân bổ.

### Nhóm 2: Khởi tạo Thư mục Bàn giao Container (`TransferUserAssetsAsync`)
- **EARS-06 (Event-driven / Destination Resolution):** `WHEN` caller gọi `TransferUserAssetsAsync(request)`, hệ thống `SHALL` chấp nhận `TransferAssetsRequest` chứa cấu hình đích đến:
  - Nếu `DestinationDriveKind == DriveKind.DepartmentShared`, đích đến là Kho chung phòng ban với `DriveOwnerId = DestinationDriveOwnerId` (ID phòng ban).
  - Nếu `DestinationDriveKind == DriveKind.Personal`, đích đến là Kho cá nhân của người nhận với `DriveOwnerId = DestinationDriveOwnerId` (ID người nhận).
- **EARS-07 (Event-driven / Provision Handover Container):** Hệ thống `SHALL` khởi tạo một `Folder` mới trong CSDL với tên định dạng `[Bàn giao] {SourceUserFullName} - {yyyy-MM-dd}` gắn vào không gian đích với:
  - `DriveKind = request.DestinationDriveKind`
  - `DriveOwnerId = request.DestinationDriveOwnerId`
  - `DepartmentId = request.OwningDepartmentId`
  - `OwnerId = request.SourceUserId` (ghi nhận người tạo gốc)
  - `ParentFolderId = null` (thư mục cấp cao nhất của container bàn giao).

### Nhóm 3: Duyệt Đệ quy & Di chuyển Cây Thư mục theo Lô (Batch Re-parenting)
- **EARS-08 (Event-driven / Root Folders Relocation):** Hệ thống `SHALL` xác định tất cả các thư mục gốc (`Root Personal Folders`) của người cũ — là các folder chưa bị xóa (`IsDeleted == false`) mà không có cha hoặc cha của nó không thuộc quyền sở hữu của người cũ — và chuyển chúng làm thư mục con trực tiếp của Thư mục Bàn giao Container vừa tạo (`ParentFolderId = handoverFolder.Id`).
- **EARS-09 (Event-driven / Level-by-Level BFS Batch Query):** Hệ thống `SHALL` truy vấn toàn bộ các thư mục cá nhân của người cũ bằng một lệnh truy vấn gom theo chủ sở hữu (`DriveKind == DriveKind.Personal && DriveOwnerId == sourceUserId`), cập nhật `DriveKind = DestinationDriveKind`, `DriveOwnerId = DestinationDriveOwnerId`, `DepartmentId = OwningDepartmentId`, và `UpdatedAt = UtcNow`, triệt tiêu hoàn toàn vấn đề truy vấn N+1.
- **EARS-10 (Event-driven / Batch Files Ownership Transfer):** Hệ thống `SHALL` cập nhật toàn bộ các `FileEntry` cá nhân của người cũ sang `DriveKind = DestinationDriveKind`, `DriveOwnerId = DestinationDriveOwnerId`, `OwningDepartmentId = OwningDepartmentId`, và tăng `AuthorizationVersion++`. Đối với các file lẻ nằm ngoài bất kỳ thư mục con nào (`Loose Root Files`), hệ thống `SHALL` chuyển `FolderId = handoverFolder.Id`.

### Nhóm 4: Bảo tồn Dấu vết & Xử lý Thùng rác (Audit & Trashed Items)
- **EARS-11 (State-driven / Audit Trail Preservation):** `WHILE` chuyển giao dữ liệu, hệ thống `SHALL` giữ nguyên giá trị `OwnerId = sourceUserId` trên cả `Folder` và `FileEntry` để bảo tồn lịch sử kiểm toán (Audit Trail) ai là tác giả ban đầu của tệp tin.
- **EARS-12 (State-driven / Trashed Items Consistency):** `WHILE` quét các thư mục và tệp tin (`IgnoreQueryFilters`), hệ thống `SHALL` cập nhật `DriveKind` và `DriveOwnerId` cho cả các mục bị xóa mềm (`IsDeleted == true`) để đảm bảo toàn vẹn Quota pool của không gian lưu trữ đích, nhưng `SHALL NOT` re-parent các mục này vào Thư mục Bàn giao nhằm bảo tồn cấu trúc phân cấp thùng rác.

### Nhóm 5: Bảo tồn & Thu hồi Liên kết Chia sẻ (`FileShare`)
- **EARS-13 (State-driven):** `WHILE` chuyển giao dữ liệu, hệ thống `SHALL` bảo lưu toàn bộ các bản ghi `FileShare` mà `sourceUserId` đã chia sẻ cho các thành viên khác trong phòng ban để công việc cộng tác không bị gián đoạn.
- **EARS-14 (Event-driven):** `WHEN` hoàn tất chuyển giao dữ liệu, hệ thống `SHALL` xóa toàn bộ các bản ghi `FileShare` mà người khác đã chia sẻ cho `sourceUserId` (`SharedWithUserId == sourceUserId`).

### Nhóm 6: Sự kiện Outbox & Di chuyển Vật lý (Outbox & Physical Move Alignment)
- **EARS-15 (Event-driven / Outbox Sync):** `WHEN` chuyển giao các tệp tin, hệ thống `SHALL` thêm một bản ghi `DocumentOutboxMessage` với `EventType = "DocumentPermissionsChanged"` và `IdempotencyKey = $"offboard-{sourceUserId}-{file.Id}"` cho mỗi tệp tin để các worker hạ tầng cập nhật chỉ mục tìm kiếm và phân quyền downstream.
- **EARS-16 (Event-driven / Physical Move Preparation):** Kết quả trả về `TransferAssetsResult` `SHALL` cung cấp danh sách `IReadOnlyList<Folder> RootFoldersToMove` và `IReadOnlyList<FileEntry> LooseFilesToMove` để caller thực hiện di chuyển vật lý trên Storage Provider (Google Drive, S3, Local Disk) ngoài transaction CSDL theo cơ chế best-effort.

### Nhóm 7: Xử lý Điều kiện Ngoại lệ (Unwanted Behaviors)
- **EARS-17 (Unwanted / Source User Not Found):** `IF` `sourceUserId` không tồn tại trong CSDL hoặc khác `TenantId`, `THEN` Engine `SHALL` ném `ArgumentException` (`"Người dùng cần chuyển giao tài sản số không tồn tại hoặc không thuộc tổ chức."`).
- **EARS-18 (Unwanted / Self Transfer in Personal Mode):** `IF` `DestinationDriveKind == DriveKind.Personal` và `sourceUserId == DestinationDriveOwnerId`, `THEN` Engine `SHALL` ném `ArgumentException` (`"Không thể tự bàn giao dữ liệu cho chính người đang nghỉ việc."`).
- **EARS-19 (Unwanted / Transaction Rollback):** `IF` caller quản lý transaction (`autoSaveChanges: false`), bất kỳ lỗi CSDL nào phát sinh `SHALL` được caller rollback 100% để đảm bảo tính nguyên tử tuyệt đối.

---

## 4. Non-Functional Requirements (NFR)

- **NFR-PERF-01 (Hiệu năng xử lý theo lô):** Quá trình truy vấn, đổi metadata và reparenting cho tập dữ liệu thông thường (<= 500 files, <= 50 folders) trong transaction CSDL phải hoàn tất trong vòng <= 1200ms.
- **NFR-PERF-02 (Triệt tiêu N+1):** Sử dụng tối đa 3-4 câu truy vấn SQL gom cụm cho toàn bộ quá trình bàn giao bất kể số lượng file/folder (Batch Bulk Query).
- **NFR-MEM-01 (Bảo vệ bộ nhớ RAM):** Engine chỉ đọc và cập nhật metadata, không tải nội dung nhị phân (File Stream/Bytes) vào RAM.
- **NFR-TX-01 (Tính linh hoạt Transaction):** Phương thức nhận tham số `bool autoSaveChanges = false` (mặc định), cho phép Caller tự do kết hợp nhiều thao tác nghiệp vụ trong cùng một transaction duy nhất.

---

## 5. Software Contract & Interface Design

### Interface & DTO Contracts (Application Layer)
```csharp
namespace CleanArchCqrs.Application.Common.Interfaces;

public record RevokeAccessResult(
    Guid UserId,
    int RevokedRefreshTokensCount,
    int RevokedEmailTokensCount,
    int AbortedUploadSessionsCount,
    int ReleasedQuotaReservationsCount,
    long ReclaimedQuotaBytes,
    DateTime RevokedAt
);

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
    /// <summary>
    /// Pha 1 (Đã hoàn thành): Thu hồi quyền truy cập tức thì (Zero-Day Revocation), xóa tokens và hủy các phiên upload pending.
    /// </summary>
    Task<RevokeAccessResult> RevokeUserAccessAsync(
        Guid userId, 
        CancellationToken ct = default, 
        bool autoSaveChanges = false);

    /// <summary>
    /// Pha 2: Chuyển giao toàn bộ Files và Folders của sourceUser sang không gian đích (Personal hoặc DepartmentShared)
    /// dưới Thư mục Bàn giao Container cô lập, bảo tồn OwnerId, đồng bộ thùng rác, và sinh outbox event.
    /// </summary>
    Task<TransferAssetsResult> TransferUserAssetsAsync(
        TransferAssetsRequest request,
        CancellationToken ct = default,
        bool autoSaveChanges = false);
}
```

---

## 6. Acceptance Criteria (BDD Gherkin Scenarios)

### Kịch bản 1: Thu hồi quyền truy cập tức thì (RevokeUserAccessAsync - Đã hoàn thành 5/5 Tests PASS)
```gherkin
Scenario: Engine thu hồi quyền truy cập của người dùng thành công
  Given Người dùng "user_old@acme.com" đang hoạt động (AuthorizationVersion = 1)
  And Người dùng có 2 RefreshToken còn hạn và 1 FileUploadSession đang Pending (ReservedBytes = 500MB)
  And Người dùng có Quota cá nhân là 10GB
  When Engine thực thi RevokeUserAccessAsync cho "user_old@acme.com"
  Then tài khoản "user_old@acme.com" chuyển sang IsActive = false
  And AuthorizationVersion của "user_old@acme.com" tăng lên 2
  And 2 RefreshToken bị xóa khỏi CSDL
  And FileUploadSession chuyển sang trạng thái Failed và QuotaReservedBytes = 0
  And Quota cá nhân của "user_old@acme.com" được đặt về 0
  And kết quả trả về ReclaimedQuotaBytes = 10GB
```

### Kịch bản 2: Bàn giao vào Kho dùng chung phòng ban (Department-Shared Destination)
```gherkin
Scenario: Chuyển giao toàn bộ dữ liệu của Trưởng phòng cũ vào Kho chung phòng ban
  Given Trưởng phòng "old_lead@acme.com" sở hữu 2 thư mục gốc và 5 files cá nhân trong Tenant "Acme Corp"
  And Phòng ban có ID là "dept_tech_id"
  When Engine thực thi TransferUserAssetsAsync với DestinationDriveKind = DepartmentShared và DestinationDriveOwnerId = dept_tech_id
  Then hệ thống tạo thư mục "[Bàn giao] Old Lead - {Hôm nay}" với DriveKind = DepartmentShared và DriveOwnerId = dept_tech_id
  And 2 thư mục gốc của "old_lead@acme.com" có ParentFolderId = handoverFolder.Id
  And toàn bộ files và folders được chuyển sang DriveKind = DepartmentShared và DriveOwnerId = dept_tech_id
  And OwnerId của các files và folders vẫn giữ nguyên là "old_lead@acme.com"
  And hệ thống sinh DocumentOutboxMessage loại "DocumentPermissionsChanged" cho 5 files
  And kết quả trả về đúng số lượng files và folders đã chuyển
```

### Kịch bản 3: Bàn giao vào Kho cá nhân của người nhận (Personal Destination)
```gherkin
Scenario: Chuyển giao toàn bộ dữ liệu của Nhân viên nghỉ việc sang kho của Đồng nghiệp tiếp nhận
  Given Nhân viên "staff_a@acme.com" sở hữu 1 thư mục gốc "Báo cáo" và 3 files rời rạc
  And Người tiếp nhận là "staff_b@acme.com" trong cùng phòng ban
  When Engine thực thi TransferUserAssetsAsync với DestinationDriveKind = Personal và DestinationDriveOwnerId = staff_b.Id
  Then hệ thống tạo thư mục "[Bàn giao] Staff A - {Hôm nay}" với DriveKind = Personal và DriveOwnerId = staff_b.Id
  And thư mục gốc "Báo cáo" và 3 files rời rạc được gắn vào thư mục bàn giao vừa tạo
  And toàn bộ files và folders được chuyển sang DriveKind = Personal và DriveOwnerId = staff_b.Id
  And OwnerId vẫn giữ nguyên là "staff_a@acme.com"
  And toàn bộ FileShare mà "staff_a@acme.com" đã chia sẻ cho các đồng nghiệp khác được bảo lưu
  And kết quả trả về thành công
```

### Kịch bản 4: Toàn vẹn Thùng rác (Trashed Items Integrity)
```gherkin
Scenario: Tệp tin và thư mục trong thùng rác được đồng bộ DriveKind nhưng không bị re-parent
  Given Người dùng có 1 file đang hoạt động và 1 file đang ở trong thùng rác (IsDeleted = true)
  When Engine thực thi TransferUserAssetsAsync
  Then cả 2 file đều được cập nhật DriveKind sang DestinationDriveKind để bảo toàn Quota pool
  And file đang hoạt động được chuyển FolderId = handoverFolder.Id
  And file trong thùng rác KHÔNG bị đổi FolderId để giữ nguyên phân cấp thùng rác
```

---

## 7. Out of Scope

- Xóa vĩnh viễn tệp tin vật lý khỏi Cloud Storage (S3/GDrive/OneDrive).
- Tự động quyết định ai là người tiếp nhận — Việc quyết định Target là trách nhiệm của Feature Handler (TenantAdmin/DepartmentAdmin).
- Điều chuyển hạn mức Quota — Engine chỉ trích xuất số liệu; việc cấp/bớt Quota là trách nhiệm của Feature Handler phối hợp với Quota Allocation Service.

---

## 8. Adversarial Quality Pass (Phân tích Rủi ro & Tấn công)

### 1. Pre-mortem (Giả định Thất bại & Biện pháp Phòng ngừa)
- **Rủi ro 1: Lỗi N+1 làm nghẽn CSDL khi nhân sự có hàng nghìn folder con:**
  - *Biện pháp:* Engine truy vấn toàn bộ folders theo `DriveOwnerId` của user trong 1 câu lệnh SQL duy nhất, sau đó tổ chức đồ thị cây thư mục trên bộ nhớ (In-memory tree traversal) để xác định root folders, loại trừ hoàn toàn các vòng lặp query lồng nhau.
- **Rủi ro 2: Thất thoát dữ liệu trong thùng rác gây lệch Quota:**
  - *Biện pháp:* Dùng `.IgnoreQueryFilters()` để bắt trọn cả `IsDeleted == true`, bảo đảm toàn bộ dung lượng file rác được chuyển sang không gian mới mà không làm hỏng trải nghiệm khôi phục thùng rác.
- **Rủi ro 3: Bất nhất giữa CSDL và Storage Provider:**
  - *Biện pháp:* CSDL commit trước; danh sách folder/file cần di chuyển vật lý được trả về trong DTO để Handler thực hiện ngoài transaction theo cơ chế best-effort với `try/catch` riêng biệt.

---

## 9. Feature Lock

- **Locked scope:** Interface `IDataHandoverEngine`, phương thức `RevokeUserAccessAsync` (Pha 1), và phương thức `TransferUserAssetsAsync` (Pha 2: duyệt đệ quy cây thư mục chống N+1, hỗ trợ cả Personal và DepartmentShared, bảo toàn `OwnerId`, xử lý thùng rác, bảo lưu chia sẻ, sinh outbox event).
- **Deferred work:** Tự động nén tệp tin thành zip archive; khôi phục tự động cây thư mục khi tái tuyển dụng.
- **Change path:** `/sdd-update --feature=core-data-handover-engine --artifact=spec --bump=<patch|minor|major> --reason="..."`
- **Lock boundary:** Phân hệ `UserLifecycle` / Dịch vụ `core-data-handover-engine`.

---

## 10. Change Impact Record (v1.1.0)

- **Changed intent, requirement, architecture, or task assumption:** 
  1. Mở rộng `TransferUserAssetsAsync` từ mô hình cứng `TargetUserId` sang **Mô hình Điểm đến Linh hoạt (`TransferAssetsRequest`)** hỗ trợ cả `DriveKind.Personal` (cho Employee handover) và `DriveKind.DepartmentShared` (cho DeptAdmin handover hoặc gom về kho chung).
  2. Bổ sung EARS-11 (Bảo toàn `OwnerId` gốc cho Audit Trail).
  3. Bổ sung EARS-12 (Đồng bộ `IsDeleted` trashed items qua `IgnoreQueryFilters`).
  4. Bổ sung EARS-15 (Tạo Outbox message `DocumentPermissionsChanged`).
  5. Bổ sung EARS-16 (Trích xuất danh sách nodes cho Physical Move ngoài transaction).
- **Feature Lock boundary affected:** Locked scope (Extension of Phase 2 Asset Transfer Contract).
- **Material state-change classification:** none (Dịch vụ nội bộ dùng chung, tương thích ngược với Phase 1).
- **Downstream artifacts invalidated:** `PLAN.md`, `TASKS.md` của `core-data-handover-engine`.
- **Required trace, test, and sync actions:** Viết bộ test suite `DataHandoverEngineTransferTests` kiểm chứng 100% cho `TransferUserAssetsAsync`.
- **Review follow-up:** PENDING HUMAN REVIEW (Minor release v1.1.0).

---

## 11. AI Recommendation và Human Final Review

### AI Recommendation
- **Status:** `PENDING HUMAN REVIEW`
- **Đề xuất:** Phê duyệt SPEC.md v1.1.0 cho `core-data-handover-engine`: Chuẩn hóa phương thức `TransferUserAssetsAsync` dùng chung cho toàn bộ các kịch bản bàn giao (Employee và DeptAdmin) với mô hình Đích đến Linh hoạt, bảo tồn Audit Trail, xử lý thùng rác và Outbox Event. Kính trình Human Reviewer xem xét và phê duyệt.

### Human Final Review
- **Status:** `APPROVED`
- **Reviewer:** Authorized Human Reviewer (Project Owner)
- **Decision:** APPROVED
- **Reviewed At:** 2026-10-29T23:25:00+07:00
- **Notes / Adjustments:** Phê duyệt SPEC v1.1.0 của Core Data Handover Engine để làm căn cứ triển khai Pha 2.
