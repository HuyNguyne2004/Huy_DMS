# SPEC: Offboard Department Admin & Data Transfer (Vô hiệu hóa Trưởng phòng & Chuyển giao Dữ liệu vào Kho Chung)

- **Feature Slug:** `offboard-department-admin`
- **Module:** `UserLifecycle`
- **Version:** `1.4.0`
- **Status:** `PENDING HUMAN REVIEW`
- **Spec Depth:** `DETAILED`
- **Methodology Profile:**
  - Depth: `DETAILED`
  - Rationale: Nghiệp vụ vô hiệu hóa tài khoản lãnh đạo phòng ban (`DepartmentAdmin`) trong phân hệ Quản lý Vòng đời Người dùng (`UserLifecycle`), thu hồi quyền truy cập tức thì (Zero-Day Access Revocation), gom toàn bộ tài sản số cá nhân (Files & Folders) vào Kho dùng chung của Phòng ban (`DepartmentShared`) dưới Thư mục Bàn giao chuyên biệt, bảo tồn dấu vết sở hữu gốc (`OwnerId`), điều chuyển hạn mức Quota sang Kho chung, di chuyển vật lý cấp Storage Adapter, đồng bộ sự kiện Outbox và hỗ trợ 3 kịch bản kế nhiệm tường minh (`DepartmentAdminOffboardScenario`).
  - Risk Posture: `HIGH` (Bảo mật tài khoản, quyền truy cập tài liệu mật doanh nghiệp, toàn vẹn Quota và tính liên tục trong vận hành phòng ban).
  - Review Route: `Architecture & Security Review Mandatory`
  - Decision Owner: Product Owner & Tech Lead (`@architecture-team`)

---

## 1. Context & Business Goal

### 1.1 Bối cảnh (Context)
Trong môi trường doanh nghiệp đa tổ chức (Multi-Tenant), Trưởng phòng ban (`DepartmentAdmin`) là mắt xích quản trị trọng yếu:
- Nắm giữ tài liệu mật, kế hoạch chiến lược và tài sản số cá nhân phục vụ công tác điều hành phòng ban.
- Sở hữu hạn mức lưu trữ (Quota) được cấp phát từ ngân sách dung lượng của tổ chức.
- Là người quản lý cấp cơ sở đối với các nhân viên và kho dùng chung của phòng ban (`DepartmentShared`).

Khi một Trưởng phòng nghỉ việc, chuyển công tác hoặc bị miễn nhiệm:
1. **Rủi ro An ninh Thông tin (Data Exfiltration & Unauthorized Access):** Nếu không thu hồi quyền truy cập tức thì, tài khoản cũ có thể tiếp tục sử dụng JWT token còn hiệu lực để tải xuống hoặc xóa tài liệu quan trọng của doanh nghiệp.
2. **Rủi ro Thất thoát Dữ liệu (Data Orphanage):** Nếu tài liệu cá nhân bị phân tán hoặc lưu giữ trong thư mục riêng của người khác mà không đưa vào Kho dùng chung của phòng ban, các nhân sự còn lại và người kế nhiệm sẽ không thể tiếp cận để tiếp tục công việc.
3. **Rò rỉ Hạn mức Lưu trữ (Quota Leakage):** Nếu xóa người dùng mà không chuyển giao hạn mức Quota sang Kho chung phòng ban, dung lượng được cấp phát sẽ bị đóng băng hoặc âm dung lượng tổ chức.

### 1.2 Mục tiêu Nghiệp vụ (Business Goals)
Tính năng cung cấp cho Quản trị viên Tổ chức (`TenantAdmin`) công cụ điều hành toàn diện, đóng gói quy trình nghỉ việc trong một Database Transaction nguyên tử (`Atomic Transaction`):
1. **Ngắt quyền truy cập tức thì (Zero-Day Access Revocation):** Khóa tài khoản (`IsActive = false`), tăng phiên cấp quyền (`AuthorizationVersion`) để vô hiệu hóa tức thì mọi JWT Access Token đang lưu hành, thu hồi toàn bộ Refresh Tokens và hủy các phiên tải dở dang qua `IDataHandoverEngine`.
2. **Bàn giao Dữ liệu vào Kho dùng chung của Phòng ban (`DepartmentShared`):** Gom toàn bộ tệp tin (`FileEntry`) và thư mục (`Folder`) cá nhân của Trưởng phòng cũ vào một Thư mục Bàn giao `[Bàn giao] {FullName} - {yyyy-MM-dd}` nằm trong **Kho dùng chung của Phòng ban (`DriveKind = DriveKind.DepartmentShared`, `DriveOwnerId = DepartmentId`)**.
3. **Bảo tồn Dấu vết Kiểm toán (Audit Trail Preservation):** Giữ nguyên `OwnerId = oldAdmin.Id` trên mọi file và folder để lưu vết tác giả gốc; cập nhật `DriveKind = DepartmentShared` và `OwningDepartmentId = DepartmentId`.
4. **Bảo toàn Hạn mức Lưu trữ (Zero Quota Leakage via Quota Allocation):** Chuyển giao toàn bộ Quota từ chủ sở hữu cá nhân sang Kho dùng chung phòng ban (`_quotaAllocationService.TransferOwnerAsync(QuotaOwnerKind.User, oldAdmin.Id, QuotaOwnerKind.DepartmentShared, deptId)`).
5. **Kế thừa & Điều hành phòng ban linh hoạt (3 Kịch bản Tường minh):**
   - *Kịch bản 1 (`InviteNewLead`):* Mời Trưởng phòng Mới từ bên ngoài qua Gmail, tạo tài khoản chờ kích hoạt (48h). Người mới khi kích hoạt sẽ toàn quyền quản trị phòng ban và tiếp quản Kho chung (chứa Thư mục Bàn giao).
   - *Kịch bản 2 (`InterimHold`):* Phòng ban tạm thời khuyết Trưởng phòng. Tài liệu chuyển vào Kho chung phòng ban, lưu vết `Department.InterimHandoverFolderId = handoverFolder.Id`, các TenantAdmin chịu trách nhiệm giám sát chung và có thể bổ nhiệm Lead mới sau.
   - *Kịch bản 3 (`DesignatedEmployee`):* Thăng chức ngay 1 nhân viên trong cùng phòng ban lên duy nhất vai trò `DepartmentAdmin`, tăng `AuthorizationVersion` nhận quyền tức thì.

---

## 2. Actors & Authorization Matrix

### 2.1 Ma trận Vai trò & Quyền hạn

| Actor | Vai trò | Điều kiện Tiền đề | Quyền hạn trong Use-case |
| :--- | :--- | :--- | :--- |
| **Caller (TenantAdmin)** | Quản trị viên Tổ chức | Có JWT hợp lệ, thuộc cùng `TenantId`, có claim `user.manage` hoặc `department.manage`. | Thực thi lệnh offboard; chọn 1 trong 3 kịch bản bàn giao; xem kết quả chi tiết. |
| **Offboarded User** | Trưởng phòng nghỉ việc | `IsActive = true`, có role `DepartmentAdmin`, thuộc cùng `TenantId` và `DepartmentId`. | Bị khóa tài khoản tức thì, thu hồi toàn bộ token, gỡ role `DepartmentAdmin`, chuyển toàn bộ dữ liệu vào Kho chung. |
| **Target User (Kịch bản 1)** | Trưởng phòng Mới bên ngoài | Email chưa kích hoạt trong hệ thống. | Nhận Gmail mời kích hoạt trong 48 giờ; sau khi kích hoạt trở thành `DepartmentAdmin` quản trị Kho chung. |
| **Target User (Kịch bản 2)** | Không áp dụng (Interim) | Không yêu cầu chỉ định cá nhân tiếp nhận. | Tài sản số nằm trong Kho chung phòng ban; phòng ban chuyển trạng thái khuyết Trưởng phòng. |
| **Target User (Kịch bản 3)** | Nhân viên nội bộ thăng chức | `IsActive = true`, có role `Employee`, cùng `TenantId` và cùng `DepartmentId` với Trưởng phòng cũ. | Được gỡ bỏ role cũ, cấp duy nhất role `DepartmentAdmin`, tăng `AuthorizationVersion`, tiếp quản điều hành Kho chung. |
| **Unauthorized User** | Khách / User tổ chức khác | Token không hợp lệ hoặc khác `TenantId`. | Bị từ chối với mã lỗi `401 Unauthorized` hoặc `403 Forbidden` (chống Cross-Tenant IDOR). |

---

## 3. Functional Requirements (EARS)

### Nhóm 1: Xác thực & Khóa Quyền Truy cập Tức thì (Zero-Day Revocation)
- **EARS-01 (Event-driven):** `WHEN` TenantAdmin gửi yêu cầu `OffboardDepartmentAdminCommand` hợp lệ, hệ thống `SHALL` lập tức cập nhật trạng thái của người nghỉ việc sang `IsActive = false` và tăng giá trị `AuthorizationVersion` lên 1 đơn vị thông qua Core Handover Engine (`IDataHandoverEngine.RevokeUserAccessAsync`).
- **EARS-02 (Ubiquitous):** Hệ thống `SHALL` từ chối ngay lập tức mọi yêu cầu HTTP mang JWT Access Token có `claim.auth_ver < User.AuthorizationVersion` của tài khoản người nghỉ việc với mã lỗi `401 Unauthorized`.
- **EARS-03 (Event-driven):** `WHEN` tài khoản bị vô hiệu hóa, hệ thống `SHALL` xóa toàn bộ `RefreshToken` và hủy bỏ các `EmailVerificationToken` chưa sử dụng (`IsUsed = true`) của tài khoản đó.
- **EARS-04 (Event-driven / In-flight Cleanup):** `WHEN` vô hiệu hóa tài khoản, hệ thống `SHALL` tự động chuyển trạng thái toàn bộ các phiên tải lên (`FileUploadSession`) đang ở trạng thái `Pending` hoặc `Completing` của người đó sang `Failed`, đưa `ReservedBytes = 0` và giải phóng `QuotaReservation` tương ứng sang `Released` (`SizeBytes = 0`).

### Nhóm 2: Bàn giao Dữ liệu vào Kho dùng chung của Phòng ban (`DepartmentShared`)
- **EARS-05 (Event-driven):** `WHEN` thực thi bàn giao dữ liệu, hệ thống `SHALL` tự động tạo một thư mục cấp cao trong **Kho dùng chung của Phòng ban** (`DriveKind = DriveKind.DepartmentShared`, `DriveOwnerId = DepartmentId`) với tên định dạng `[Bàn giao] {OffboardedUser.FullName} - {yyyy-MM-dd}`.
- **EARS-06 (Event-driven / Audit Preservation):** `WHEN` chuyển giao dữ liệu, hệ thống `SHALL` chuyển `DriveKind` của toàn bộ các `Folder` và `FileEntry` cá nhân (`DriveKind.Personal`) của người cũ sang `DriveKind.DepartmentShared`, gán `DriveOwnerId = DepartmentId` và `OwningDepartmentId = DepartmentId`, đồng thời **giữ nguyên `OwnerId = oldAdmin.Id`** để bảo toàn lịch sử tác giả tạo tệp tin. Các Root Folders và Loose Root Files chưa nằm trong thư mục con nào `SHALL` được re-parent trực tiếp vào Thư mục Bàn giao vừa tạo.
- **EARS-07 (State-driven):** `WHILE` chuyển giao dữ liệu, hệ thống `SHALL` bảo lưu toàn bộ các liên kết chia sẻ nội bộ (`FileShare`) của các file bàn giao để các thành viên khác trong phòng ban tiếp tục làm việc bình thường.
- **EARS-08 (Event-driven):** `WHEN` hoàn tất chuyển giao, hệ thống `SHALL` thu hồi toàn bộ quyền truy cập của người nghỉ việc đối với các tệp tin được người khác chia sẻ cho người đó (`FileShares` có `SharedWithUserId == oldAdmin.Id`).
- **EARS-20 (Event-driven / Physical Move):** `WHEN` giao dịch CSDL hoàn tất thành công, hệ thống `SHALL` thực hiện di chuyển vật lý cấp adapter (`_physicalMoveService.MoveAsync` và `storageService.MoveItemAsync`) cho các Root Folders và Loose Root Files sang thư mục bàn giao trên Storage Provider tương ứng theo cơ chế best-effort ngoài transaction.
- **EARS-21 (Event-driven / Outbox Sync):** `WHEN` chuyển giao tệp tin sang Kho chung, hệ thống `SHALL` thêm bản ghi `DocumentOutboxMessage` với `EventType = "DocumentPermissionsChanged"` cho mỗi tệp tin để đồng bộ quyền downstream.
- **EARS-22 (State-driven / Trashed Items):** `WHILE` quét các thư mục và tệp tin cá nhân (`IgnoreQueryFilters`), hệ thống `SHALL` cập nhật `DriveKind = DriveKind.DepartmentShared` cho cả các mục đã bị xóa mềm (`IsDeleted == true`), nhưng `SHALL NOT` re-parent các mục này vào Thư mục Bàn giao nhằm bảo tồn cấu trúc phân cấp thùng rác.

### Nhóm 3: Điều phối Quota & 3 Kịch bản Điều hành Phòng ban
- **EARS-09 (Event-driven / Quota Rebalance):** `WHEN` vô hiệu hóa Trưởng phòng, hệ thống `SHALL` chuyển đổi toàn bộ hạn mức Quota từ chủ sở hữu cá nhân sang Kho dùng chung phòng ban thông qua `IQuotaAllocationService.TransferOwnerAsync(QuotaOwnerKind.User, oldAdmin.Id, QuotaOwnerKind.DepartmentShared, deptId)`.
- **EARS-10a (Event-driven / Kịch bản 1: InviteNewLead):** `WHERE` TenantAdmin chọn `Scenario = InviteNewLead` (hoặc truyền `NewAdminEmail`), hệ thống `SHALL` khởi tạo tài khoản `User` mới với `Email = NewAdminEmail`, gán vai trò `DepartmentAdmin`, liên kết với `DepartmentId` của phòng ban ở trạng thái `IsActive = false`, sinh `EmailVerificationToken` và gửi Gmail mời kích hoạt tài khoản (thời hạn 48 giờ); kết quả trả về xác nhận `IsNewDepartmentLeadAssigned = true`. Khi kích hoạt tài khoản thành công, Trưởng phòng mới sở hữu toàn quyền quản trị phòng ban và quản lý toàn bộ Kho chung phòng ban (bao gồm Thư mục Bàn giao).
- **EARS-10b (Event-driven / Kịch bản 3: DesignatedEmployee):** `WHERE` TenantAdmin chọn `Scenario = DesignatedEmployee` (hoặc truyền `TargetUserId` là Nhân viên cùng phòng), hệ thống `SHALL` gỡ bỏ toàn bộ vai trò cũ (`Employee` hoặc các vai trò khác) khỏi `UserRoles` của `TargetUser`, thăng chức cho `TargetUser` lên duy nhất vai trò `DepartmentAdmin`, tăng `AuthorizationVersion` để làm mới quyền hạn tức thì, và xác nhận `IsNewDepartmentLeadAssigned = true`.
- **EARS-11 (Event-driven / Kịch bản 2: InterimHold):** `WHERE` TenantAdmin chọn `Scenario = InterimHold` (hoặc truyền `TargetUserId` là TenantAdmin trong kịch bản legacy), hệ thống `SHALL` bảo lưu trọn vẹn toàn bộ hạn mức Quota ban đầu của Trưởng phòng cũ (`totalGranted`) và ghi nhận vào `Department.VacantLeadQuotaBytes` cùng `Department.VacantLeadUserId = oldAdmin.Id`, đồng thời cập nhật `UserStorageQuotas` của Lead khuyết duy trì `QuotaBytes = totalGranted` và `UsedBytes = totalUsed`. Điều này bảo toàn nguyên vẹn ngân sách định mức của vị trí Trưởng phòng (ví dụ 10 GB) để tự động chuyển sang cho Trưởng phòng mới khi bổ nhiệm, không yêu cầu TenantAdmin cấp tay thủ công, đồng thời thỏa mãn ràng buộc toàn vẹn CSDL `UsedBytes <= QuotaBytes`. Kết quả trả về xác nhận `IsNewDepartmentLeadAssigned = false` và lưu vết `Department.InterimHandoverFolderId = handoverFolder.Id`.
- **EARS-12 (Event-driven / Audit Log):** `WHEN` quy trình hoàn tất thành công, hệ thống `SHALL` ghi một bản ghi `AuditLog` loại `OFFBOARD_DEPARTMENT_ADMIN` chứa chi tiết: `OffboardedUserId`, `TargetUserId`, số file chuyển giao, tổng số byte chuyển giao, và ID của Thư mục Bàn giao.

### Nhóm 4: Xử lý Điều kiện Ngoại lệ (Unwanted Behaviors)
- **EARS-13 (Unwanted / Cross-Tenant IDOR):** `IF` `TenantId` trong request không khớp với `TenantId` từ JWT Token của caller, hoặc `DepartmentAdminId` / `TargetUserId` không thuộc cùng `TenantId`, `THEN` hệ thống `SHALL` từ chối với lỗi `403 Forbidden` (`"Không có quyền thao tác trên tổ chức khác."`).
- **EARS-14 (Unwanted / User Not Found or Inactive):** `IF` `DepartmentAdminId` không tồn tại hoặc đã ở trạng thái `IsActive = false`, `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Tài khoản Trưởng phòng cần vô hiệu hóa không tồn tại hoặc đã bị khóa trước đó."`).
- **EARS-15 (Unwanted / Self Handover):** `IF` `DepartmentAdminId == TargetUserId`, `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Không thể tự bàn giao dữ liệu cho chính người đang nghỉ việc."`).
- **EARS-16 (Unwanted / Target User Inactive):** `IF` `TargetUser` được chỉ định không tồn tại hoặc đang bị khóa (`IsActive = false`), `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Người tiếp nhận bàn giao không tồn tại hoặc đang bị vô hiệu hóa."`).
- **EARS-17 (Unwanted / Designated Employee Cross-Department):** `IF` `TargetUser` là Nhân viên nhưng không thuộc cùng `DepartmentId` với Trưởng phòng nghỉ việc, `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Nhân sự được chỉ định nhận bàn giao phải thuộc cùng phòng ban với Trưởng phòng đang nghỉ việc."`).
- **EARS-18 (Unwanted / Invalid Scenario Input):** `IF` `Scenario == InviteNewLead` nhưng thiếu `NewAdminEmail`, HOẶC `Scenario == DesignatedEmployee` nhưng thiếu `TargetUserId`, HOẶC (khi không truyền `Scenario`) thiếu cả hai hoặc truyền cả hai, `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest`.
- **EARS-19 (Unwanted / New Admin Email Conflict):** `IF` `NewAdminEmail` đã tồn tại trong hệ thống và đang hoạt động (`IsActive = true`), `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Email '{NewAdminEmail}' đã tồn tại trong hệ thống. Vui lòng chọn người dùng có sẵn hoặc sử dụng email khác."`).
- **EARS-23 (Unwanted / Department Missing):** `IF` Trưởng phòng nghỉ việc không thuộc bất kỳ phòng ban hợp lệ nào trong Tenant, `THEN` hệ thống `SHALL` rollback giao dịch và trả về `400 BadRequest` (`"Không tìm thấy phòng ban trực thuộc của Trưởng phòng."`).
- **EARS-24 (Unwanted / Role Inconsistency):** `IF` tài khoản `DepartmentAdminId` không mang vai trò `DepartmentAdmin`, `THEN` hệ thống `SHALL` rollback và từ chối xử lý (`400 BadRequest`).

---

## 4. Non-Functional Requirements (NFR)

- **NFR-SEC-01 (Zero-Day Revocation):** Độ trễ từ chối JWT Access Token cũ bằng 0 giây (Middleware kiểm tra tức thì `claim.auth_ver < user.AuthorizationVersion` tại request pipeline).
- **NFR-DATA-01 (Toàn vẹn Quota Không rò rỉ):** Đảm bảo sai số Quota bằng 0 byte (`Zero Quota Leakage`): Toàn bộ hạn mức đã cấp cho Trưởng phòng cũ dịch chuyển nguyên vẹn sang Quota Kho chung phòng ban (`DepartmentShared`).
- **NFR-PERF-01 (Thời gian phản hồi CSDL):** Toàn bộ giao dịch CSDL (khóa tài khoản, dọn token/session, tạo thư mục bàn giao, đổi `DriveKind` của files/folders và tái phân bổ Quota) hoàn tất trong vòng <= 2000ms.
- **NFR-TX-01 (Tính nguyên tử Atomic):** Thao tác CSDL đóng gói trong một Database Transaction duy nhất (`IsolationLevel.Serializable` với Execution Strategy có retry). Nếu có bất kỳ lỗi logic nào xảy ra, toàn bộ trạng thái CSDL rollback 100%.
- **NFR-RES-01 (Tính kiên cường của Physical Move):** Các thao tác di chuyển vật lý trên Storage Provider (Google Drive, S3, Local Disk) và gửi Gmail mời kích hoạt được thực thi **sau khi CSDL commit thành công**, bọc trong `try/catch` với `CancellationToken.None` để không gây rollback CSDL nếu hạ tầng mạng gián đoạn.

---

## 5. Data Model & Error Contract

### 5.1 Enums & Command Model (Application Layer)

```csharp
namespace CleanArchCqrs.Application.Features.TenantAdmin.Commands.OffboardDepartmentAdmin;

/// <summary>
/// Các hình thức kế nhiệm và bàn giao khi Trưởng phòng nghỉ việc.
/// </summary>
public enum DepartmentAdminOffboardScenario
{
    /// <summary>Mời Trưởng phòng Mới bên ngoài qua Gmail (Kịch bản 1)</summary>
    InviteNewLead = 1,

    /// <summary>Thăng chức Nhân viên nội bộ cùng phòng ban (Kịch bản 3)</summary>
    DesignatedEmployee = 2,

    /// <summary>Tạm khuyết Trưởng phòng & Dữ liệu chuyển vào Kho chung phòng ban (Kịch bản 2)</summary>
    InterimHold = 3
}

public record OffboardDepartmentAdminCommand(
    Guid TenantId,
    Guid DepartmentAdminId,
    Guid? TargetUserId = null,
    string? NewAdminEmail = null,
    string? NewAdminFirstName = null,
    string? NewAdminLastName = null,
    string? NewAdminPhoneNumber = null,
    string? HandoverReason = null,
    DepartmentAdminOffboardScenario? Scenario = null
) : IRequest<Result<OffboardDepartmentAdminResultDto>>;
```

### 5.2 Response DTO

```csharp
namespace CleanArchCqrs.Application.Features.TenantAdmin.Commands.OffboardDepartmentAdmin;

public record OffboardDepartmentAdminResultDto(
    Guid OffboardedUserId,
    Guid? TargetUserId,
    Guid HandoverFolderId,
    string HandoverFolderName,
    int TransferredFilesCount,
    long TransferredBytes,
    int TransferredFoldersCount,
    int AbortedUploadSessionsCount,
    long ReclaimedQuotaBytes,
    bool IsNewDepartmentLeadAssigned,
    DateTime OffboardedAt
);
```

### 5.3 HTTP API Specification
- **Method:** `POST`
- **Route:** `/api/tenant/{tenantId}/department-admins/offboard` (hoặc alias `/api/tenant/{tenantId}/offboard-department-admin`)
- **Authorization:** Bearer JWT Token (`Policy: user.manage` hoặc `department.manage`)

#### Request Body Schema (JSON)
```json
{
  "departmentAdminId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "scenario": "INVITE_EMAIL",
  "newAdminEmail": "new_lead@gmail.com",
  "newAdminFirstName": "An",
  "newAdminLastName": "Nguyễn Văn",
  "newAdminPhoneNumber": "0901234567",
  "targetUserId": null,
  "handoverReason": "Nghỉ việc / Chuyển giao công tác"
}
```

#### Success Response Schema (200 OK)
```json
{
  "isSuccess": true,
  "value": {
    "offboardedUserId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    "targetUserId": "7cb85f64-5717-4562-b3fc-2c963f66afb7",
    "handoverFolderId": "8da85f64-5717-4562-b3fc-2c963f66afc8",
    "handoverFolderName": "[Bàn giao] Nguyễn Văn A - 2026-10-30",
    "transferredFilesCount": 42,
    "transferredBytes": 104857600,
    "transferredFoldersCount": 5,
    "abortedUploadSessionsCount": 1,
    "reclaimedQuotaBytes": 5368709120,
    "isNewDepartmentLeadAssigned": true,
    "offboardedAt": "2026-10-30T14:30:00Z"
  },
  "error": null
}
```

#### Error Response Schema (400 Bad Request / 403 Forbidden)
```json
{
  "isSuccess": false,
  "value": null,
  "error": "Nhân sự được chỉ định nhận bàn giao phải thuộc cùng phòng ban với Trưởng phòng đang nghỉ việc."
}
```

---

## 6. State Transition Matrix

| Thực thể | Thuộc tính | Trạng thái Trước khi Offboard | Trạng thái Sau khi Offboard | Ghi chú |
| :--- | :--- | :--- | :--- | :--- |
| **OldAdmin (User)** | `IsActive` | `true` | `false` | Khóa tài khoản vĩnh viễn |
| | `AuthorizationVersion` | `V` | `V + 1` | Vô hiệu hóa toàn bộ JWT cũ |
| | `DepartmentId` | `deptId` | `null` | Tách khỏi phòng ban |
| | `UserRoles` | Có role `DepartmentAdmin` | Đã gỡ role `DepartmentAdmin` | Thu hồi vai trò lãnh đạo |
| **Personal Folder** | `DriveKind` | `DriveKind.Personal` | `DriveKind.DepartmentShared` | Chuyển vào Kho chung |
| | `DriveOwnerId` | `oldAdmin.Id` | `deptId` | Chủ quản là phòng ban |
| | `OwnerId` | `oldAdmin.Id` | `oldAdmin.Id` | **Bảo tồn Audit Trail** |
| | `ParentFolderId` | `null` (nếu là Root) | `handoverFolder.Id` | Gom vào Thư mục Bàn giao |
| **Personal FileEntry** | `DriveKind` | `DriveKind.Personal` | `DriveKind.DepartmentShared` | Chuyển vào Kho chung |
| | `FolderId` | `null` (nếu là Loose File) | `handoverFolder.Id` | Gom vào Thư mục Bàn giao |
| | `OwnerId` | `oldAdmin.Id` | `oldAdmin.Id` | **Bảo tồn Audit Trail** |
| | `OwningDepartmentId` | `deptId` | `deptId` | Xác định phòng ban sở hữu |
| **Department** | `InterimHandoverFolderId` | `null` | `handoverFolder.Id` (Kịch bản 2) / `null` (Kịch bản 1, 3) | Đánh dấu khuyết Lead |
| **QuotaAllocation** | `OwnerKind` / `OwnerId` | `User` / `oldAdmin.Id` | `DepartmentShared` / `deptId` | Zero Quota Leakage |

---

## 7. Acceptance Criteria (BDD Gherkin Scenarios)

### Kịch bản 1: Mời Trưởng phòng Mới qua Email (`InviteNewLead`)
```gherkin
Scenario: TenantAdmin mời Trưởng phòng mới qua Gmail và bàn giao toàn bộ tài sản vào Kho chung
  Given TenantAdmin thuộc tổ chức "Acme Corp"
  And Trưởng phòng "old_lead@acme.com" của phòng "Kỹ Thuật" nghỉ việc
  And Trưởng phòng mới "new_lead@gmail.com" chưa từng tồn tại trong hệ thống
  When TenantAdmin gửi yêu cầu Offboard với Scenario = "InviteNewLead" và NewAdminEmail là "new_lead@gmail.com"
  Then tài khoản "old_lead@acme.com" bị vô hiệu hóa (IsActive = false, AuthorizationVersion tăng 1)
  And toàn bộ RefreshToken của "old_lead@acme.com" bị xóa
  And toàn bộ FileUploadSession pending của "old_lead@acme.com" chuyển sang Failed (ReservedBytes = 0)
  And hệ thống khởi tạo tài khoản mới cho "new_lead@gmail.com" với vai trò "DepartmentAdmin" của phòng "Kỹ Thuật" ở trạng thái IsActive = false
  And hệ thống tạo Thư mục Bàn giao "[Bàn giao] Lead Cũ - {Hôm nay}" trong KHO CHUNG phòng "Kỹ Thuật" (DriveKind = DepartmentShared)
  And toàn bộ files/folders của "old_lead@acme.com" chuyển sang DriveKind = DepartmentShared với OwnerId giữ nguyên "old_lead@acme.com"
  And toàn bộ Quota của "old_lead@acme.com" chuyển sang Quota Kho chung phòng ban
  And hệ thống phát sinh EmailVerificationToken 48h và gửi Gmail mời kích hoạt tới "new_lead@gmail.com"
  And trả về mã HTTP 200 OK với IsNewDepartmentLeadAssigned = true
```

### Kịch bản 2: Tạm khuyết Trưởng phòng & Lưu dữ liệu vào Kho chung (`InterimHold`)
```gherkin
Scenario: TenantAdmin tạm thời để phòng ban khuyết Trưởng phòng và lưu tài sản vào Kho chung
  Given TenantAdmin thuộc tổ chức "Acme Corp"
  And Trưởng phòng "lead@acme.com" của phòng "Tài Chính" nghỉ việc
  When TenantAdmin gửi yêu cầu Offboard với Scenario = "InterimHold" mà không chọn TargetUserId
  Then tài khoản "lead@acme.com" bị vô hiệu hóa và ngắt quyền tức thì
  And toàn bộ files/folders cá nhân của người cũ được chuyển vào Kho chung phòng "Tài Chính"
  And phòng ban "Tài Chính" lưu vết InterimHandoverFolderId trỏ tới Thư mục Bàn giao
  And kết quả trả về xác nhận IsNewDepartmentLeadAssigned = false
  And trả về mã HTTP 200 OK
```

### Kịch bản 3: Thăng chức Nhân viên nội bộ cùng phòng ban (`DesignatedEmployee`)
```gherkin
Scenario: TenantAdmin chỉ định nhân viên cùng phòng ban nhận bàn giao thì nhân viên đó thăng chức Trưởng phòng
  Given TenantAdmin thuộc tổ chức "Acme Corp"
  And Trưởng phòng "lead@acme.com" của phòng "Nhân Sự" nghỉ việc
  And Nhân viên "senior_staff@acme.com" thuộc phòng "Nhân Sự" đang hoạt động
  When TenantAdmin gửi yêu cầu Offboard với Scenario = "DesignatedEmployee" và TargetUserId là "senior_staff@acme.com"
  Then tài khoản "lead@acme.com" bị vô hiệu hóa và ngắt quyền tức thì
  And toàn bộ files/folders của người cũ được chuyển vào Kho chung phòng "Nhân Sự"
  And "senior_staff@acme.com" bị gỡ bỏ vai trò "Employee" và thăng chức thành duy nhất "DepartmentAdmin"
  And AuthorizationVersion của "senior_staff@acme.com" tăng lên 1
  And kết quả trả về xác nhận IsNewDepartmentLeadAssigned = true
  And trả về mã HTTP 200 OK
```

### Kịch bản 4: Từ chối khi chỉ định Nhân viên thuộc phòng ban khác
```gherkin
Scenario: TenantAdmin chỉ định nhân viên của phòng ban khác để thăng chức
  Given Trưởng phòng "lead_it@acme.com" thuộc phòng "IT"
  And Nhân viên "staff_sales@acme.com" thuộc phòng "Sales"
  When TenantAdmin gửi yêu cầu Offboard với Scenario = "DesignatedEmployee" và TargetUserId là "staff_sales@acme.com"
  Then hệ thống từ chối yêu cầu với mã HTTP 400 BadRequest
  And thông báo lỗi: "Nhân sự được chỉ định nhận bàn giao phải thuộc cùng phòng ban với Trưởng phòng đang nghỉ việc."
  And không có dữ liệu nào trong CSDL bị thay đổi
```

### Kịch bản 5: Từ chối Cross-Tenant IDOR
```gherkin
Scenario: Quản trị viên của Tenant A cố tình offboard Trưởng phòng của Tenant B
  Given Caller mang JWT có TenantId = "TenantA"
  And Trưởng phòng thuộc TenantId = "TenantB"
  When Caller gửi request OffboardDepartmentAdmin
  Then hệ thống từ chối với mã HTTP 403 Forbidden
  And thông báo lỗi: "Không có quyền thao tác trên tổ chức khác."
```

---

## 8. Out of Scope

- Xóa tệp tin vật lý trên Storage Provider (GDrive, OneDrive, S3, Local Disk) — Tất cả tài liệu được bảo tồn toàn vẹn.
- Bàn giao dữ liệu xuyên tổ chức (Cross-Tenant Transfer).
- Tự động xóa vĩnh viễn tài khoản khỏi CSDL (Database Hard-Delete).
- Thay đổi cấu trúc quyền chia sẻ bên ngoài tổ chức (Public Shares).

---

## 9. Adversarial Quality Pass (Phân tích Rủi ro & Tấn công)

### 9.1 Pre-mortem (Giả định Thất bại & Biện pháp Phòng ngừa)
- **Rủi ro 1: Tấn công tái sử dụng Token (Token Replay Attack sau khi nghỉ việc):**
  - *Biện pháp:* `AuthorizationVersion` được tăng trong cùng database transaction. Middleware kiểm tra `claim.auth_ver < user.AuthorizationVersion` từ chối tức thì ở tầng HTTP request với độ trễ 0 giây.
- **Rủi ro 2: Treo transaction do số lượng tệp tin lớn hoặc Storage Provider timeout:**
  - *Biện pháp:* CSDL metadata cập nhật trong transaction có deadline 100 giây. Physical Move trên Storage Provider được bọc `try/catch` chạy độc lập ngoài transaction với `CancellationToken.None` để không làm rollback dữ liệu CSDL đã commit.
- **Rủi ro 3: Bất nhất Quota giữa Cá nhân và Kho chung (Quota Pool Drift):**
  - *Biện pháp:* `_quotaAllocationService.TransferOwnerAsync` chuyển đổi nguyên tử toàn bộ granted allocation từ User sang DepartmentShared trong cùng transaction.

### 9.2 Domain Walkthrough & Finding Dispositions
1. **Concurrency Collision:** Hai TenantAdmin cùng offboard một Trưởng phòng cùng lúc.
   - *Disposition:* Áp dụng `IsolationLevel.Serializable` kèm Execution Strategy. Giao dịch đến sau sẽ thấy `IsActive == false` và bị chặn bởi EARS-14.
2. **Trashed Items Retention:** Các file đang ở thùng rác của Trưởng phòng cũ.
   - *Disposition:* EARS-22 quét `.IgnoreQueryFilters()`, cập nhật `DriveKind = DepartmentShared` để Quota pool chính xác, nhưng không re-parent vào thư mục bàn giao để giữ nguyên cây phân cấp thùng rác.
3. **Orphaned Interim Files khi bổ nhiệm Lead mới:**
   - *Disposition:* Tính năng kế nhiệm `assign-vacant-department-lead` (v1.1.0) nhận diện folder đã ở `DepartmentShared` và giữ nguyên vị trí trong Kho chung, bảo toàn Audit Trail của người cũ.

---

## 10. Feature Lock

- **Locked scope:** Quy trình vô hiệu hóa Trưởng phòng, chuyển giao dữ liệu cá nhân vào Kho dùng chung của Phòng ban (`DepartmentShared`), bảo toàn `OwnerId`, di chuyển vật lý cấp adapter, điều chuyển Quota qua `QuotaAllocationService`, và điều phối trạng thái điều hành phòng ban qua 3 kịch bản tường minh (`InviteNewLead`, `DesignatedEmployee`, `InterimHold`).
- **Deferred work:** Tự động nén zip lưu trữ Glacier; khôi phục tự động cây thư mục khi nhân sự tái tuyển dụng.
- **Change path:** `/sdd-update --feature=offboard-department-admin --artifact=spec --bump=<patch|minor|major> --reason="..."`
- **Lock boundary:** Phân hệ `UserLifecycle` / Usecase `offboard-department-admin`.

---

## 11. Change Impact Record (v1.4.0)

- **Changed intent, requirement, architecture, or task assumption:** 
  1. Đồng bộ giao diện (Frontend Modal) với Backend: Loại bỏ dropdown chọn TenantAdmin ở Kịch bản Interim; chuẩn hóa giao diện thể hiện rõ dữ liệu được đưa vào **Kho dùng chung của Phòng ban (`DepartmentShared`)**.
  2. Bổ sung enum tường minh `DepartmentAdminOffboardScenario` (`InviteNewLead`, `DesignatedEmployee`, `InterimHold`) vào Command và Request payload.
  3. Cập nhật `OffboardDepartmentAdminResultDto.TargetUserId` thành `Guid?` hỗ trợ kịch bản không chỉ định người tiếp nhận cụ thể.
  4. Đồng bộ logic kế thừa trong `AssignVacantDepartmentLeadCommandHandler`: Không giật file/folder từ Kho chung về thành thư mục cá nhân khi bổ nhiệm Lead mới, bảo toàn Audit Trail.
  5. Mở rộng chi tiết 8 thành phần Spec, ma trận phân quyền, BDD Scenarios, NFR đo lường được và Adversarial Quality Pass theo chuẩn SDD Phase 1.
- **Feature Lock boundary affected:** Locked scope (Data destination & Scenario contract alignment).
- **Material state-change classification:** none (Spec-to-Code Alignment, toàn bộ unit tests PASS).
- **Downstream artifacts invalidated:** `PLAN.md`, `TASKS.md`.
- **Review follow-up:** PENDING HUMAN REVIEW (Minor release v1.4.0).

---

## 12. AI Recommendation và Human Final Review

### AI Recommendation
- **Methodology Profile:** `DETAILED`
- **Status:** `PENDING HUMAN REVIEW`
- **Đề xuất:** Cập nhật SPEC.md lên Version 1.4.0 với mức độ chi tiết cao nhất (DETAILED), hoàn thiện đầy đủ 8 thành phần đặc tả, ma trận phân quyền, EARS requirements, State Transition Matrix, BDD Gherkin scenarios và Adversarial Quality Pass đồng bộ 100% giữa Giao diện người dùng (FE), Backend Command Handler, API Request Contract và phân hệ Kế thừa Bổ nhiệm Lead. Kính trình Human Reviewer xem xét và phê duyệt.

### Human Final Review
- **Status:** `PENDING`
- **Reviewer:** Authorized Human Reviewer (Project Owner)
- **Decision:** PENDING
- **Reviewed At:** 
- **Notes / Adjustments:** 
