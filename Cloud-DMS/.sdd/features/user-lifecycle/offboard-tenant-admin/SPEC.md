# SPEC: Offboard Tenant Admin & Governance Handover (Vô hiệu hóa Quản trị viên Tổ chức & Chuyển giao Quyền Quản trị Tenant)

- **Feature Slug:** `offboard-tenant-admin` (alias: `offboard-tenant`)
- **Module:** `UserLifecycle` (phối hợp với phân hệ `SystemAdmin`)
- **Version:** `1.0.0`
- **Status:** `APPROVED & LOCKED`
- **Spec Depth:** `DETAILED`
- **Methodology Profile:**
  - Depth: `DETAILED`
  - Rationale: Nghiệp vụ vô hiệu hóa Quản trị viên Tổ chức (`TenantAdmin`) thuộc cấp cao nhất của một doanh nghiệp trong mô hình Multi-Tenancy; do Quản trị viên Toàn hệ thống (`SystemAdmin`) thực hiện. Yêu cầu ngắt quyền truy cập tức thì (Zero-Day Access Revocation), bảo toàn nguyên vẹn 100% cấu trúc phòng ban và hạn mức Quota của Tenant, tuân thủ nguyên tắc **Zero File Transfer by Design** (do TenantAdmin không quản lý file cá nhân), và điều phối 2 luồng chuyển giao quyền lực quản trị: (1) SystemAdmin tiếp quản lâm thời (`InterimTakeover`), và (2) Mời Quản trị viên Tổ chức mới qua Email (`InviteNewTenantAdmin`).
  - Risk Posture: `HIGH` (Bảo mật tài khoản cấp cao, tính liên tục của tổ chức trong Multi-Tenancy, bảo toàn Quota và phòng chống tấn công IDOR).
  - Review Route: `Architecture & Security Review Mandatory`
  - Decision Owner: Product Owner & Tech Lead (`@architecture-team`)

---

## 1. Context & Business Goal

### 1.1 Bối cảnh (Context)
Trong kiến trúc Multi-Tenant của Cloud-DMS:
- Mỗi tổ chức khách hàng được đại diện bởi một thực thể `Tenant`.
- `TenantAdmin` là tài khoản quản trị cao nhất của tổ chức đó, chịu trách nhiệm: (1) Điều phối hạn mức lưu trữ (`StorageQuota`) từ tổng quỹ của Tenant xuống các phòng ban; (2) Tạo và cơ cấu các phòng ban (`Departments`); (3) Bổ nhiệm các Trưởng phòng ban (`DepartmentAdmin`).
- **Đặc thù kiến trúc cốt lõi:** `TenantAdmin` **không trực tiếp upload, quản lý file hay sở hữu Drive cá nhân**. Toàn bộ tài sản số (tệp tin, thư mục) được quản lý và lưu trữ ở cấp độ phòng ban (`DepartmentAdmin`) và nhân viên (`Employee`).

Khi một `TenantAdmin` nghỉ việc, bị bãi nhiệm hoặc tổ chức thay đổi người đại diện:
1. **Rủi ro An ninh Thông tin & Tranh chấp Quyền lực:** Nếu không thu hồi quyền truy cập tức thì, tài khoản cũ vẫn có thể sử dụng JWT Token còn hạn để xem cơ cấu tổ chức, thay đổi phân bổ Quota, xóa phòng ban hoặc can thiệp trái phép vào nhân sự của tổ chức.
2. **Khoảng trống Quản trị (Governance Vacuum):** Nếu TenantAdmin cũ bị khóa mà không có cơ chế chuyển giao rõ ràng, Tenant sẽ rơi vào tình trạng "vô chủ", không ai có thẩm quyền tạo phòng ban mới hay duyệt/cấp thêm dung lượng cho các phòng ban.
3. **Hiểu sai về Dữ liệu File:** Việc cố tình áp dụng logic bàn giao file/folder cá nhân của nhân viên thông thường lên `TenantAdmin` sẽ dẫn đến lỗi tìm kiếm dữ liệu không tồn tại, sinh thư mục rác hoặc làm xáo trộn kho tài liệu của doanh nghiệp.

### 1.2 Mục tiêu Nghiệp vụ (Business Goals)
Tính năng cung cấp cho Quản trị viên Toàn hệ thống (`SystemAdmin`) một công cụ quản trị chuẩn hóa, đóng gói trong một Database Transaction nguyên tử (`Atomic Transaction`):
1. **Ngắt quyền truy cập tức thì (Zero-Day Access Revocation):** Khóa tài khoản (`IsActive = false`), tăng `AuthorizationVersion` để vô hiệu hóa ngay lập tức mọi JWT Access Token đang lưu hành của người cũ trong vòng 0 giây, xóa sạch Refresh Tokens và hủy các mã mời email còn hiệu lực.
2. **Đặc thù — Không chuyển giao tài liệu số (Zero File Transfer by Design):** Không duyệt cây thư mục, không đổi `OwnerId` hay `DriveKind` của file/folder, không tạo Thư mục Bàn giao giả. Toàn bộ cây thư mục và tệp tin của các phòng ban và nhân viên trong Tenant **được giữ nguyên vẹn 100%**, không bị xáo trộn.
3. **Bảo toàn Hạn mức Lưu trữ & Cấu trúc Tổ chức (Quota & Department Preservation):** Giữ nguyên trạng tổng Quota của Tenant (`Tenant.StorageQuotaBytes`), Quota đã cấp cho các phòng ban (`Department.StorageQuotaBytes`), và các hoạt động thường nhật của toàn bộ nhân sự bên dưới.
4. **Hai luồng Chuyển giao Quyền Quản trị Tường minh (2 Governance Scenarios):**
   - *Kịch bản 1 (`InterimTakeover` — Tiếp quản Lâm thời):* Áp dụng khi chưa có nhân sự mới thay thế ngay. SystemAdmin tạm thời tiếp quản quyền điều hành Tenant, lưu vết trạng thái trực tiếp trên bảng `Tenants` (`Tenant.IsInterimManaged = true`, `Tenant.VacantAdminUserId = oldAdmin.Id`, `Tenant.InterimManagedByUserId = systemAdmin.Id`) — cơ chế tương đồng 1:1 với `Department.VacantLeadUserId` trong `assign-vacant-department-lead`, đồng thời tách `oldAdmin.TenantId = null` để đưa tài khoản vào trạng thái tự do sẵn sàng điều chuyển sang Tenant khác.
   - *Kịch bản 2 (`InviteNewTenantAdmin` — Mời Quản trị viên Mới):* SystemAdmin nhập email người mới, hệ thống tự động khởi tạo tài khoản mới (hoặc tái sử dụng tài khoản cũ nếu email đã có sẵn trong bảng `Users` nhưng đang ở trạng thái tự do `TenantId == null` / `IsActive == false`), gán vào Tenant với vai trò `TenantAdmin`, sinh mã mời an toàn 64 ký tự (hạn 48 giờ) và gửi Gmail mời kích hoạt qua `IEmailService.SendTenantAdminInvitationAsync`.

---

## 2. Actors & Authorization Matrix

### 2.1 Ma trận Vai trò & Thẩm quyền

| Actor | Vai trò | Điều kiện Tiền đề | Quyền hạn trong Use-case |
| :--- | :--- | :--- | :--- |
| **Caller (SystemAdmin)** | Quản trị viên Toàn hệ thống (Super Admin) | Có JWT hợp lệ mang claim role `SystemAdmin`. | Thực thi lệnh offboard TenantAdmin; chọn 1 trong 2 kịch bản bàn giao; xem kết quả chi tiết. Thẩm quyền xuyên Tenant (`Cross-Tenant Authority`). |
| **Offboarded TenantAdmin** | Quản trị viên Tổ chức bị vô hiệu hóa | Thuộc đúng `TenantId` chỉ định, có role `TenantAdmin`. | Bị khóa tài khoản tức thì (`IsActive = false`), tăng `AuthorizationVersion`, xóa Refresh Tokens, gỡ role `TenantAdmin`. |
| **Successor (Kịch bản 1: InterimTakeover)** | `SystemAdmin` (Người gọi) | Là chính SystemAdmin đang thực hiện. | Tiếp quản điều hành lâm thời của Tenant. Không cần gán role mới vì SystemAdmin đã có thẩm quyền tối cao. |
| **Successor (Kịch bản 2: InviteNewTenantAdmin)** | Quản trị viên Tổ chức mới | Nhận lời mời qua Gmail, chưa kích hoạt. | Nhận Gmail chứa liên kết kích hoạt 48 giờ; kích hoạt và đặt mật khẩu lần đầu qua `AcceptInvitation` để trở thành `TenantAdmin` chính thức. |
| **DepartmentAdmin / Employee** | Cấp dưới trực thuộc Tenant | Là nhân sự trong các phòng ban của Tenant. | **Không có quyền gọi lệnh này** (bị từ chối `403 Forbidden`). Dữ liệu file và quyền hạn cá nhân không bị ảnh hưởng. |
| **Unauthorized Caller** | Người dùng nặc danh / Token giả mạo | Token không hợp lệ hoặc thiếu role `SystemAdmin`. | Bị từ chối với mã lỗi `401 Unauthorized` hoặc `403 Forbidden`. |

---

## 3. Functional Requirements (EARS)

### Nhóm 1: Xác thực & Khóa Quyền Truy cập Tức thì (Zero-Day Revocation)
- **EARS-01 (Event-driven):** `WHEN` `SystemAdmin` gửi yêu cầu `OffboardTenantAdminCommand` hợp lệ, hệ thống `SHALL` cập nhật trạng thái của tài khoản TenantAdmin cũ sang `IsActive = false` và tăng giá trị `User.AuthorizationVersion` lên 1 đơn vị trong cùng một Database Transaction.
- **EARS-02 (Ubiquitous):** Hệ thống `SHALL` từ chối ngay lập tức mọi yêu cầu HTTP tiếp theo mang JWT Access Token có `claim.auth_ver < User.AuthorizationVersion` của tài khoản TenantAdmin cũ với mã lỗi `401 Unauthorized`.
- **EARS-03 (Event-driven):** `WHEN` vô hiệu hóa tài khoản TenantAdmin cũ, hệ thống `SHALL` xóa toàn bộ bản ghi `RefreshToken` liên quan và đánh dấu vô hiệu (`IsUsed = true`) toàn bộ các `EmailVerificationToken` chưa sử dụng của tài khoản đó.
- **EARS-04 (Event-driven / Role Removal & Tenant Detachment):** `WHEN` vô hiệu hóa tài khoản TenantAdmin cũ, hệ thống `SHALL` gỡ bỏ bản ghi liên kết vai trò `TenantAdmin` trong bảng `UserRoles` của tài khoản đó, đồng thời đặt `User.TenantId = null` để tách tài khoản khỏi tổ chức cũ, nhưng `SHALL` bảo lưu nguyên vẹn 100% bản ghi danh tính người dùng trong bảng `Users` (giữ nguyên `Email`, `FirstName`, `LastName`, `PhoneNumber`, `PasswordHash`), sẵn sàng để SystemAdmin điều chuyển và tái bổ nhiệm vào Tenant khác trong tương lai.
- **EARS-05 (Event-driven / In-flight Cleanup):** `WHEN` vô hiệu hóa tài khoản, hệ thống `SHALL` tự động chuyển trạng thái toàn bộ các phiên tải lên (`FileUploadSession`) đang ở trạng thái `Pending` hoặc `Completing` của tài khoản đó (nếu có) sang `Failed`, đồng thời giải phóng mọi `QuotaReservation` tương ứng sang `Released`.

### Nhóm 2: Bảo toàn File & Hạn mức Quota (Zero File Transfer & Quota Preservation)
- **EARS-06 (Ubiquitous / Zero File Transfer):** Hệ thống `SHALL NOT` thực hiện bất kỳ thao tác tạo Thư mục Bàn giao, duyệt cây thư mục, cập nhật `OwnerId`, thay đổi `DriveKind` hoặc di chuyển vật lý nào đối với các tệp tin trong hệ thống khi offboard TenantAdmin.
- **EARS-07 (State-driven / Department & File Integrity):** `WHILE` thực hiện lệnh offboard TenantAdmin, hệ thống `SHALL` bảo lưu nguyên trạng 100% dữ liệu tệp tin (`FileEntry`), thư mục (`Folder`), liên kết chia sẻ (`FileShare`), cơ cấu phòng ban (`Department`) và quyền truy cập của toàn bộ các Trưởng phòng (`DepartmentAdmin`) và Nhân viên (`Employee`) trong Tenant.
- **EARS-08 (State-driven / Quota Conservation):** `WHILE` thực hiện lệnh offboard TenantAdmin, hệ thống `SHALL` giữ nguyên giá trị `Tenant.StorageQuotaBytes` và `Tenant.StorageUsedBytes`, đảm bảo không có bất kỳ byte dung lượng nào bị suy hao hoặc tính toán sai lệch.

### Nhóm 3: Hai Luồng Chuyển Giao Quyền Quản trị Tenant (Governance Scenarios)
- **EARS-09 (Event-driven / Kịch bản 1: InterimTakeover):** `WHERE` SystemAdmin chọn `Scenario = InterimTakeover`, hệ thống `SHALL` cập nhật bản ghi `Tenant` trong bảng `Tenants`:
  1. Đặt cờ `tenant.IsInterimManaged = true`;
  2. Gán `tenant.VacantAdminUserId = oldAdmin.Id` (cơ chế lưu vết tương tự `department.VacantLeadUserId` trong `assign-vacant-department-lead`);
  3. Gán `tenant.InterimManagedByUserId = currentSystemAdmin.Id` và `tenant.InterimStartedAt = DateTime.UtcNow`;
  4. Đặt `oldAdmin.TenantId = null` (tách khỏi Tenant cũ, đưa về danh sách unassigned user sẵn sàng điều chuyển trong bảng `Users`);
  5. Ghi nhận bản ghi `AuditLog` loại `OFFBOARD_TENANT_ADMIN`.
  Kết quả trả về xác nhận `IsNewAdminInvited = false`, `IsInterimTakeover = true` và `InterimManagedByEmail = CurrentSystemAdminEmail`.
- **EARS-10 (Event-driven / Kịch bản 2: InviteNewTenantAdmin):** `WHERE` SystemAdmin chọn `Scenario = InviteNewTenantAdmin` và cung cấp `NewAdminEmail`, `NewAdminFirstName`, `NewAdminLastName`, hệ thống `SHALL`:
  1. Khởi tạo tài khoản `User` mới với `Email = NewAdminEmail`, `FirstName`, `LastName`, `PhoneNumber` tương ứng;
  2. Gán `TenantId = tenant.Id`, `DepartmentId = null`, trạng thái ban đầu `IsActive = false`, `EmailConfirmed = false`;
  3. Gán vai trò `TenantAdmin` trong bảng `UserRoles`;
  4. Khởi tạo ví hạn mức cá nhân `UserStorageQuota` với `QuotaBytes = 0L` (đồng bộ với quy chuẩn tạo TenantAdmin ban đầu);
  5. Sinh token mời ngẫu nhiên 64 ký tự lưu vào `EmailVerificationToken` với `TokenType = "TenantAdminInvitation"`, thời hạn hết hạn 48 giờ;
  6. Gửi Gmail mời kích hoạt qua `IEmailService.SendTenantAdminInvitationAsync`;
  7. Trả về kết quả xác nhận `IsNewAdminInvited = true` cùng `NewAdminUserId` và `NewAdminEmail`.
- **EARS-11 (Event-driven / Reassign Existing Inactive User):** `WHERE` SystemAdmin chọn `Scenario = InviteNewTenantAdmin`, `IF` `NewAdminEmail` trùng với một tài khoản đã tồn tại trong CSDL nhưng đang không thuộc Tenant nào (`TenantId == null` hoặc đang `IsActive == false`), `THEN` hệ thống `SHALL` tái sử dụng bản ghi `User` này (giữ nguyên `Id`, `Email`, `FirstName`, `LastName`, `PhoneNumber`), gán `TenantId = tenant.Id`, gán vai trò `TenantAdmin`, sinh mã mời kích hoạt hoặc cập nhật trạng thái theo quy trình bổ nhiệm, mà `SHALL NOT` thay đổi hay làm biến dạng địa chỉ email gốc.
- **EARS-12 (Event-driven / Audit Log):** `WHEN` quy trình hoàn tất thành công ở bất kỳ kịch bản nào, hệ thống `SHALL` ghi một bản ghi `AuditLog` loại `OFFBOARD_TENANT_ADMIN` chứa chi tiết: `TenantId`, `TenantCode`, `OffboardedAdminId`, `OffboardedAdminEmail`, `Scenario` (InterimTakeover HOẶC InviteNewTenantAdmin), `NewAdminId` (nếu có), và `PerformerUserId` (SystemAdmin thực hiện).
- **EARS-21 (State-driven / Settle Vacant Tenant upon Successor Activation):** `WHEN` một Quản trị viên Tổ chức mới được bổ nhiệm thành công cho Tenant đang khuyết Lead (kích hoạt qua Email hoặc gán có sẵn), hệ thống `SHALL` tự động reset các trường trạng thái trên bảng `Tenants`: đặt `tenant.IsInterimManaged = false`, `tenant.VacantAdminUserId = null`, `tenant.InterimManagedByUserId = null`, `tenant.InterimStartedAt = null`.
- **EARS-22 (Event-driven / Cross-Tenant Reassignment):** `WHERE` SystemAdmin điều chuyển tài khoản cựu TenantAdmin (`VacantAdminUserId` lưu trong bảng `Tenants` hoặc tra cứu theo `Email` trong bảng `Users`) sang làm quản trị viên cho một Tenant khác (`Tenant B`), hệ thống `SHALL` lấy thông tin gốc từ bảng `Users`, cập nhật `User.TenantId = tenantB.Id`, gán vai trò `TenantAdmin`, kích hoạt lại tài khoản `User.IsActive = true`, và tăng `User.AuthorizationVersion++` để cấp quyền mới tức thì.

### Nhóm 4: Xử lý Điều kiện Ngoại lệ (Unwanted Behaviors)
- **EARS-13 (Unwanted / Forbidden Caller):** `IF` người gọi không mang vai trò `SystemAdmin`, `THEN` hệ thống `SHALL` từ chối yêu cầu với mã lỗi `403 Forbidden` (`"Chỉ Quản trị viên Toàn hệ thống (SystemAdmin) mới có quyền vô hiệu hóa Quản trị viên Tổ chức."`).
- **EARS-14 (Unwanted / Tenant Not Found):** `IF` `TenantId` cung cấp không tồn tại trong CSDL, `THEN` hệ thống `SHALL` từ chối với mã lỗi `404 NotFound` (`"Không tìm thấy tổ chức với ID đã cung cấp."`).
- **EARS-15 (Unwanted / TenantAdmin Mismatch):** `IF` `TenantAdminId` cung cấp không thuộc về `TenantId` chỉ định hoặc không mang vai trò `TenantAdmin`, `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Tài khoản chỉ định không phải là Quản trị viên của tổ chức này."`).
- **EARS-16 (Unwanted / TenantAdmin Already Inactive in Solo Flow):** `IF` tài khoản `TenantAdminId` đã bị vô hiệu hóa trước đó (`IsActive = false`) VÀ SystemAdmin chọn `Scenario = InterimTakeover`, `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Quản trị viên tổ chức này đã bị vô hiệu hóa trước đó. Không thể tiếp quản lại nếu không có thay đổi."`).
- **EARS-17 (Unwanted / Missing New Admin Info):** `IF` `Scenario == InviteNewTenantAdmin` nhưng thiếu một trong các trường bắt buộc (`NewAdminEmail`, `NewAdminFirstName`, `NewAdminLastName`), `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Vui lòng cung cấp đầy đủ Email, Họ và Tên của Quản trị viên mới."`).
- **EARS-18 (Unwanted / New Admin Email Already Active):** `IF` `Scenario == InviteNewTenantAdmin` và `NewAdminEmail` đã thuộc về một tài khoản đang hoạt động (`IsActive = true`) trong toàn hệ thống, `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Email '{NewAdminEmail}' đã được sử dụng bởi một tài khoản đang hoạt động trong hệ thống. Vui lòng sử dụng email khác."`).
- **EARS-19 (Unwanted / Self Offboard Attempt):** `IF` SystemAdmin truyền `TenantAdminId` là chính `UserId` của SystemAdmin đang gọi, `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"SystemAdmin không thể tự vô hiệu hóa chính mình thông qua quy trình quản trị Tenant."`).
- **EARS-20 (Unwanted / Invalid Scenario Enum):** `IF` giá trị `Scenario` không nằm trong danh sách enum hợp lệ (`InterimTakeover` hoặc `InviteNewTenantAdmin`), `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Kịch bản chuyển giao quyền quản trị không hợp lệ."`).

---

## 4. Non-Functional Requirements (NFR)

- **NFR-SEC-01 (Zero-Day Revocation Latency):** Độ trễ vô hiệu hóa JWT Access Token cũ bằng 0 giây thông qua cơ chế kiểm tra `claim.auth_ver < user.AuthorizationVersion` tại Middleware xác thực.
- **NFR-SEC-02 (Secret Protection):** Mã mời kích hoạt tài khoản (`EmailVerificationToken`) phải được sinh ngẫu nhiên 64 ký tự mật mã bảo mật (`Guid.NewGuid() + Guid.NewGuid()`), có thời hạn hiệu lực chính xác 48 giờ.
- **NFR-DATA-01 (Zero Quota & File Drift):** Sai số Quota và file bằng 0. Không thay đổi bất kỳ bản ghi nào trong bảng `FileEntries` và `Folders`. `Tenant.StorageQuotaBytes` bảo toàn nguyên vẹn.
- **NFR-PERF-01 (Response Time <= 1000ms):** Do không phải duyệt cây thư mục hay chuyển giao file, thời gian phản hồi của lệnh `OffboardTenantAdmin` qua API phải đạt `<= 1000ms` ở mức phân vị P95 trong điều kiện tải bình thường.
- **NFR-TX-01 (Tính nguyên tử Atomic):** Toàn bộ các thao tác CSDL (khóa tài khoản cũ, gỡ role, dọn session/token, tạo user mới, sinh token mời và ghi audit log) phải được bọc trong một Database Transaction duy nhất (`IsolationLevel.ReadCommitted` hoặc `Serializable` nếu cần). Nếu có bất kỳ lỗi logic nào xảy ra, toàn bộ trạng thái CSDL rollback 100%.
- **NFR-RES-01 (Resilient Email Dispatch):** Việc gửi Gmail mời kích hoạt qua `IEmailService` được thực hiện **sau khi CSDL commit thành công**, bọc trong `try/catch` để nếu mạng SMTP chập chờn, giao dịch tạo tài khoản không bị hỏng và cho phép gửi lại sau (`ResendInvitation`).

---

## 5. Data Model & Command Contract

### 5.0 Schema Extensions on Tenant Entity (Tương đồng với Department.VacantLeadUserId trong assign-vacant-department-lead)

Mô hình lưu trữ trạng thái khuyết Lead và tiếp quản lâm thời trên thực thể `Tenant` (bảng `Tenants`) kế thừa nguyên lý đã thiết kế tại [assign-vacant-department-lead](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.sdd/features/user-lifecycle/assign-vacant-department-lead/SPEC.md):

```csharp
namespace CleanArchCqrs.Domain.Entities;

public class Tenant : BaseEntity
{
    // ... Các trường hiện có ...

    /// <summary>
    /// Đánh dấu Tenant đang trong giai đoạn khuyết TenantAdmin chính thức và được SystemAdmin tiếp quản lâm thời.
    /// Tương đương với trạng thái khuyết Lead trên Department.
    /// </summary>
    public bool IsInterimManaged { get; set; } = false;

    /// <summary>
    /// Lưu trữ UserId của TenantAdmin cũ bị offboard trong giai đoạn khuyết Admin (tương đương Department.VacantLeadUserId).
    /// Giúp SystemAdmin truy vết và dễ dàng tái bổ nhiệm hoặc điều chuyển sang Tenant khác.
    /// Reset về null sau khi có TenantAdmin mới tiếp quản chính thức.
    /// </summary>
    public Guid? VacantAdminUserId { get; set; }

    /// <summary>
    /// Lưu trữ UserId của SystemAdmin đang chịu trách nhiệm tiếp quản lâm thời.
    /// </summary>
    public Guid? InterimManagedByUserId { get; set; }

    /// <summary>
    /// Thời điểm bắt đầu tiếp quản lâm thời.
    /// </summary>
    public DateTime? InterimStartedAt { get; set; }
}
```

### 5.1 Enums & Command Models (Application Layer)

```csharp
namespace CleanArchCqrs.Application.Features.UserLifecycle.Commands.OffboardTenantAdmin;

/// <summary>
/// Các hình thức chuyển giao quyền quản trị khi TenantAdmin nghỉ việc.
/// </summary>
public enum TenantAdminOffboardScenario
{
    /// <summary>Kịch bản 1: SystemAdmin trực tiếp tiếp quản điều hành lâm thời</summary>
    InterimTakeover = 1,

    /// <summary>Kịch bản 2: Mời Quản trị viên Tổ chức Mới qua Gmail</summary>
    InviteNewTenantAdmin = 2
}

/// <summary>
/// Command vô hiệu hóa TenantAdmin và chuyển giao quyền điều hành Tenant.
/// </summary>
public record OffboardTenantAdminCommand(
    Guid TenantId,
    Guid TenantAdminId,
    TenantAdminOffboardScenario Scenario,
    string? NewAdminEmail = null,
    string? NewAdminFirstName = null,
    string? NewAdminLastName = null,
    string? NewAdminPhoneNumber = null,
    string? Reason = null
) : IRequest<Result<OffboardTenantAdminResultDto>>;
```

### 5.2 Result DTO

```csharp
namespace CleanArchCqrs.Application.Features.UserLifecycle.Commands.OffboardTenantAdmin;

public class OffboardTenantAdminResultDto
{
    public Guid TenantId { get; set; }
    public string TenantName { get; set; } = string.Empty;
    public string TenantCode { get; set; } = string.Empty;
    public Guid OffboardedAdminId { get; set; }
    public string OffboardedAdminEmail { get; set; } = string.Empty;
    public TenantAdminOffboardScenario Scenario { get; set; }
    public bool IsSuccess { get; set; } = true;
    public string Message { get; set; } = string.Empty;

    // Chi tiết khi chọn Kịch bản 1: Tiếp quản lâm thời
    public bool IsInterimTakeover { get; set; }
    public string? InterimManagedByEmail { get; set; }

    // Chi tiết khi chọn Kịch bản 2: Mời người mới
    public bool IsNewAdminInvited { get; set; }
    public Guid? NewAdminUserId { get; set; }
    public string? NewAdminEmail { get; set; }
    public DateTime? InvitationExpiresAt { get; set; }

    public DateTime OffboardedAt { get; set; } = DateTime.UtcNow;
}
```

### 5.3 REST API Endpoint Contract

```http
POST /api/admin/tenants/{tenantId}/offboard-admin
Authorization: Bearer <SystemAdmin_JWT_Token>
Content-Type: application/json

// Payload Kịch bản 1: Tiếp quản lâm thời
{
  "tenantAdminId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "scenario": 1,
  "reason": "TenantAdmin cũ đã nghỉ việc; SystemAdmin tạm thời điều hành chờ bổ nhiệm mới"
}

// Payload Kịch bản 2: Mời người mới kế nhiệm
{
  "tenantAdminId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "scenario": 2,
  "newAdminEmail": "new.lead@company.com",
  "newAdminFirstName": "Văn",
  "newAdminLastName": "Nguyễn",
  "newAdminPhoneNumber": "0912345678",
  "reason": "Chuyển giao quyền đại diện tổ chức cho nhân sự mới"
}
```

#### Mã phản hồi HTTP (HTTP Status Codes):
- `200 OK`: Offboard và chuyển giao quyền quản trị thành công, trả về `OffboardTenantAdminResultDto`.
- `400 Bad Request`: Thiếu dữ liệu bắt buộc, sai kịch bản, email người mới đã tồn tại và đang active, hoặc `TenantAdminId` không thuộc Tenant.
- `401 Unauthorized`: Chưa đăng nhập hoặc token đã hết hạn / bị thu hồi.
- `403 Forbidden`: Người gọi không có role `SystemAdmin`.
- `404 Not Found`: Không tìm thấy `TenantId` hoặc `TenantAdminId`.

---

## 6. Acceptance Criteria (BDD Given-When-Then)

### Kịch bản 1: SystemAdmin tiếp quản lâm thời khi chưa có người thay thế (Happy Path)
```gherkin
GIVEN một Tenant có Id "T1" và Quản trị viên "A1" đang hoạt động (IsActive = true, Role = TenantAdmin)
AND người gọi là SystemAdmin "S1" có JWT Token hợp lệ
WHEN SystemAdmin gửi POST /api/admin/tenants/T1/offboard-admin với:
  | tenantAdminId | A1               |
  | scenario      | InterimTakeover  |
  | reason        | "Nghỉ việc"      |
THEN hệ thống trả về mã HTTP 200 OK
AND tài khoản "A1" được cập nhật TenantId = null, IsActive = false, AuthorizationVersion được tăng thêm 1
AND các RefreshToken của "A1" bị xóa, role TenantAdmin của "A1" bị gỡ bỏ khỏi UserRoles
AND bản ghi Tenant "T1" được cập nhật IsInterimManaged = true, VacantAdminUserId = A1.Id, InterimManagedByUserId = S1.Id, InterimStartedAt != null
AND KHÔNG CÓ bất kỳ file hay folder nào bị di chuyển hoặc đổi chủ sở hữu
AND StorageQuotaBytes của Tenant "T1" vẫn giữ nguyên giá trị ban đầu
AND kết quả trả về IsInterimTakeover = true, InterimManagedByEmail = "S1@domain.com"
AND hệ thống ghi nhận một bản ghi AuditLog loại "OFFBOARD_TENANT_ADMIN"
```

### Kịch bản 2: Mời TenantAdmin mới qua Email kế nhiệm (Happy Path)
```gherkin
GIVEN một Tenant có Id "T1" và Quản trị viên "A1" đang hoạt động
AND người gọi là SystemAdmin "S1"
AND email "new.admin@tenant.com" chưa từng tồn tại trong hệ thống
WHEN SystemAdmin gửi POST /api/admin/tenants/T1/offboard-admin với:
  | tenantAdminId       | A1                       |
  | scenario            | InviteNewTenantAdmin     |
  | newAdminEmail       | "new.admin@tenant.com"   |
  | newAdminFirstName   | "Minh"                   |
  | newAdminLastName    | "Trần"                   |
THEN hệ thống trả về mã HTTP 200 OK
AND tài khoản "A1" bị khóa tức thì (IsActive = false, AuthVersion++)
AND một tài khoản User mới được tạo với:
  | Email               | "new.admin@tenant.com"   |
  | TenantId            | T1                       |
  | IsActive            | false                    |
  | Role                | TenantAdmin              |
AND một EmailVerificationToken được tạo với thời hạn 48 giờ
AND hệ thống kích hoạt gửi Gmail mời kích hoạt qua SendTenantAdminInvitationAsync
AND kết quả trả về IsNewAdminInvited = true cùng NewAdminUserId
```

### Kịch bản 3: Bổ nhiệm TenantAdmin mới từ một tài khoản người dùng cũ có sẵn trong hệ thống (User Reassignment)
```gherkin
GIVEN email "former.admin@domain.com" đã tồn tại trong bảng Users nhưng đang ở trạng thái không thuộc Tenant nào (TenantId = null hoặc IsActive = false)
WHEN SystemAdmin thực hiện offboard TenantAdmin cũ và mời "former.admin@domain.com" làm TenantAdmin mới
THEN hệ thống giữ nguyên vẹn địa chỉ email "former.admin@domain.com" và thông tin cá nhân (FullName, PhoneNumber)
AND hệ thống cập nhật User.TenantId = T1, gán vai trò TenantAdmin
AND sinh token mời kích hoạt gửi qua Gmail
AND kết quả trả về liên kết đúng Id của tài khoản người dùng cũ đó mà không tạo thêm bản ghi User trùng lặp
```

### Kịch bản 4: Người gọi không phải SystemAdmin (Security Protection)
```gherkin
GIVEN người gọi là TenantAdmin "T_OTHER" hoặc Employee "E1"
WHEN người gọi cố gắng gửi POST /api/admin/tenants/T1/offboard-admin
THEN hệ thống từ chối ngay lập tức với mã HTTP 403 Forbidden
AND không có bất kỳ thay đổi nào xảy ra trong CSDL
```

### Kịch bản 5: Email người mới đã tồn tại và đang hoạt động (Data Integrity)
```gherkin
GIVEN email "active.user@tenant.com" đang thuộc về một tài khoản đang hoạt động (IsActive = true)
WHEN SystemAdmin thực hiện offboard và mời "active.user@tenant.com"
THEN hệ thống từ chối với mã HTTP 400 BadRequest
AND thông báo lỗi nêu rõ email đã được sử dụng
AND giao dịch rollback 100%, TenantAdmin cũ vẫn giữ nguyên trạng thái hoạt động
```

### Kịch bản 6: Điều chuyển cựu TenantAdmin sang quản trị một Tenant khác (Cross-Tenant Reassignment)
```gherkin
GIVEN cựu TenantAdmin "A1" đang được lưu vết trong hệ thống (đã offboard khỏi Tenant "T1", TenantId = null, IsActive = false, ID lưu tại T1.VacantAdminUserId và bảng Users)
AND SystemAdmin "S1" muốn điều chuyển và bổ nhiệm "A1" quản lý Tenant mới "T2"
WHEN SystemAdmin thực hiện gán "A1" cho Tenant "T2" (qua AssignUserRoles hoặc bổ nhiệm mới)
THEN hệ thống giữ nguyên vẹn Id, Email, PasswordHash và thông tin cá nhân (FullName, PhoneNumber) của "A1" từ bảng Users
AND cập nhật A1.TenantId = T2.Id, cấp vai trò TenantAdmin trong bảng UserRoles
AND đặt A1.IsActive = true và tăng A1.AuthorizationVersion lên 1 đơn vị
AND tài khoản "A1" có thể đăng nhập ngay và toàn quyền quản trị Tenant "T2" mà không bị phân mảnh danh tính
```

---

## 7. Adversarial Quality Pass (Pre-mortem & Domain Walkthrough)

### 7.1 Pre-mortem Analysis (Giả định Thất bại & Biện pháp Phòng ngừa)
1. **Sự cố giả định 1: Tenant bị "bỏ quên" ở trạng thái tiếp quản lâm thời vô thời hạn.**
   - *Impact:* Doanh nghiệp không có người phụ trách chính, SystemAdmin bị quá tải vì phải kiêm nhiệm phê duyệt cho nhiều Tenant.
   - *Mitigation:* Cung cấp trường trạng thái quản trị rõ ràng trong API lấy danh sách Tenant (`GetTenantsQuery`) hiển thị cờ `IsInterimManaged = true` để trên Dashboard của SystemAdmin luôn có cảnh báo "Cần bổ nhiệm Quản trị viên chính thức".
2. **Sự cố giả định 2: Sự cố hạ tầng Gmail (SMTP Timeout) làm rollback giao dịch offboard.**
   - *Impact:* TenantAdmin cũ vẫn không bị khóa, người mới không được tạo, gây ức chế cho SystemAdmin khi thực hiện offboard khẩn cấp.
   - *Mitigation:* Tách pha gửi email ra ngoài Database Transaction. Sau khi CSDL commit thành công (`IsActive = false`, User mới và Token đã lưu), lệnh gửi mail chạy trong khối `try/catch`. Nếu gửi mail thất bại, hệ thống vẫn trả về `200 OK` kèm cảnh báo `"Tài khoản đã tạo nhưng gửi email thất bại, vui lòng nhấn Gửi lại lời mời"`.
3. **Sự cố giả định 3: Race condition khi hai SystemAdmin cùng mở modal và bấm offboard đồng thời.**
   - *Impact:* Một bên mời người A, một bên tiếp quản lâm thời, dẫn đến trạng thái dữ liệu hỗn loạn.
   - *Mitigation:* Đọc tài khoản TenantAdmin cũ với kiểm tra trạng thái: Nếu `oldAdmin.IsActive == false` thì từ chối ngay với `400 BadRequest` ("Tài khoản quản trị viên này đã được xử lý bởi phiên làm việc khác").

### 7.2 Domain Walkthrough
- Đã kiểm tra luồng xác thực: Bắt buộc role `SystemAdmin`.
- Đã kiểm tra tính toán Quota: `StorageQuotaBytes` giữ nguyên, không cộng trừ sai lệch.
- Đã kiểm tra tính toàn vẹn của tệp tin: Không có lời gọi nào đến `TransferUserAssetsAsync`, không ảnh hưởng đến `FileEntry` hay `Folder`.
- Đã kiểm tra tính kế thừa: Khi người mới kích hoạt qua `AcceptInvitation`, họ sẽ nhận toàn quyền điều hành tổ chức.

---

## 8. Out of Scope & Feature Lock

### 8.1 Ngoài phạm vi (Out of Scope)
- Xóa vĩnh viễn (Hard-delete) tài khoản TenantAdmin cũ khỏi CSDL.
- Khóa toàn bộ tổ chức (`Tenant.IsActive = false`) hoặc giải thể Tenant (đây là tính năng riêng biệt).
- Can thiệp vào cấu trúc phòng ban bên trong hoặc file tài liệu của các nhân sự khác trong Tenant.
- Thay đổi cấu hình kết nối Storage Provider của Tenant trong luồng này.

### 8.2 Feature Lock
```markdown
## Feature Lock
- Locked scope: Quy trình Offboard TenantAdmin với 2 kịch bản tường minh (InterimTakeover & InviteNewTenantAdmin), cơ chế Zero File Transfer by Design, bảo toàn Quota/Department, Zero-Day Access Revocation, và mở rộng Schema Tenant lưu vết khuyết Lead (VacantAdminUserId).
- Deferred work:
  1. Tính năng giải thể toàn bộ Tenant (Decommission Tenant) bao gồm đóng băng toàn bộ phòng ban.
  2. Bổ sung tính năng chuyển giao quyền cho một TenantAdmin thứ 2 có sẵn trong tổ chức (hiện tại mỗi Tenant chỉ có 1 primary TenantAdmin).
  3. Tính năng Bổ nhiệm Quản trị viên cho Tenant đang khuyết Lead (`assign-vacant-tenant-admin`) — Pha 2 kế nhiệm sau giai đoạn tiếp quản lâm thời, kế thừa kiến trúc tương tự `assign-vacant-department-lead`.
- Change path: /sdd-update --feature=offboard-tenant-admin --artifact=spec --bump=<patch|minor|major> --reason="..."
- Lock boundary: Phân hệ UserLifecycle và SystemAdmin; không làm ảnh hưởng đến các phân hệ Files, Drive hay DepartmentAdmin khác.
```

---

## AI Agent Recommendation

- **Status:** `PENDING HUMAN REVIEW`
- **Scope:** SDD Phase 1 Specification cho Feature `offboard-tenant-admin` (`.sdd/features/user-lifecycle/offboard-tenant-admin/SPEC.md`).
- **Recommendation:** Phê duyệt tài liệu SPEC.md với đầy đủ 8 thành phần chuẩn, các yêu cầu chức năng EARS (Nhóm 1 đến 4), Non-functional requirements, BDD Acceptance Criteria và Adversarial Pass để tiến hành Pha 2 Architecture Planning (`PLAN.md`).
- **Evidence:** 
  - Khung kiến trúc và CONTEXT.md đã được Human duyệt `APPROVED` ngày 2026-11-07.
  - Phân tích mã nguồn `CreateUserCommandHandler.cs`, `OffboardDepartmentAdminCommandHandler.cs`, `Tenant.cs`, `User.cs`.
  - Toàn bộ 22 yêu cầu EARS và 6 kịch bản BDD khớp 100% với yêu cầu nghiệp vụ của người dùng và mô hình tương đồng với assign-vacant-department-lead.
- **Risks and assumptions:** 
  - Đảm bảo giao diện phía SystemAdmin (`TenantDetailsModal.tsx`) có modal xác nhận rõ ràng 2 kịch bản để tránh thao tác nhầm lẫn.
- **Alternatives considered:**
  - *Phương án thay thế:* Cho phép chọn một Employee bên dưới thăng chức trực tiếp lên TenantAdmin.
  - *Lý do bác bỏ:* TenantAdmin là chủ sở hữu / đại diện pháp lý của tổ chức khách hàng, thường là nhân sự bên ngoài do SystemAdmin ký hợp đồng quản trị, không phải nhân viên phòng ban nội bộ; nếu cần, SystemAdmin có thể mời chính email của nhân viên đó ở Kịch bản 2.
- **Required human decision:** Human reviewer kiểm tra và phê duyệt SPEC.md để khóa Spec (`APPROVED & LOCKED`), cho phép chuyển tiếp sang Pha 2 (`PLAN.md`).

---

## Human Final Review

- **Status:** APPROVED
- **Decision:** APPROVED & LOCKED — Phê duyệt đặc tả Offboard TenantAdmin với 2 kịch bản, cơ chế Zero File Transfer by Design và các trường lưu vết khuyết Lead trên Tenant. Tách việc bổ nhiệm sau này (khi Tenant đang khuyết Admin) thành feature riêng assign-vacant-tenant-admin theo mô hình chuẩn của dự án.
- **Reviewer:** User (Product Owner / Tech Lead)
- **Reviewed at:** 2026-11-07T15:36:24+07:00
- **Follow-up:** Tiến hành Pha 2 Architecture Planning (PLAN.md)

