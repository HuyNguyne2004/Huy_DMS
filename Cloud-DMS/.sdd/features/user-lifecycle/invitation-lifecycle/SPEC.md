# SPEC: Unified Invitation Lifecycle (Quản lý Vòng đời Lời mời Toàn diện: Resend & Cancel with Smart Cleanup)

- **Feature Slug:** `invitation-lifecycle`
- **Module:** `UserLifecycle` (tương tác chéo đa phân hệ: `SystemAdmin`, `TenantAdmin`, và `DepartmentAdmin`)
- **Version:** `1.0.0`
- **Status:** `APPROVED & LOCKED`
- **Spec Depth:** `DETAILED`
- **Methodology Profile:**
  - Depth: `DETAILED`
  - Rationale: Tính năng cốt lõi quản lý vòng đời tài khoản và quyền truy cập trong mô hình 100% Invitation-First, Zero Self-Registration. Chịu trách nhiệm kiểm soát bảo mật token 48 giờ, chống tấn công IDOR xuyên Tenant/Department, hoàn trả Quota tự động và làm sạch CSDL (Smart Cleanup).
  - Risk Posture: `MEDIUM` (Cần bảo đảm ranh giới thẩm quyền phân cấp chặt chẽ và không phá vỡ tương thích ngược với các endpoint SystemAdmin hiện hành).
  - Review Route: `Architecture & Security Review Mandatory`
  - Decision Owner: Product Owner & Tech Lead (`@architecture-team`)

---

## 1. Context & Business Goal

### 1.1 Bối cảnh (Context)
- Trong hệ thống Cloud-DMS, kiến trúc phân quyền và tài khoản tuân thủ nguyên tắc cốt lõi: **100% Invitation-First, Zero Self-Registration**. Không có bất kỳ người dùng nào được tự ý đăng ký tài khoản tự do. Mọi thành viên bước vào hệ thống đều bắt buộc thông qua thư mời điện tử do Quản trị viên phát hành kèm theo vai trò và phân bổ dung lượng lưu trữ (Quota).
- Hiện tại, vòng đời lời mời đang có 3 cấp người mời (Actors):
  1. `SystemAdmin`: Mời `TenantAdmin` (cho tổ chức mới hoặc tổ chức khuyết Admin - Vacant Tenant).
  2. `TenantAdmin`: Mời `DepartmentAdmin` (Trưởng phòng ban) hoặc nhân sự quản lý cấp tổ chức.
  3. `DepartmentAdmin`: Mời `Employee` (Nhân viên) vào phòng ban làm việc.
- **Vấn đề phát sinh (Gaps):**
  - Chức năng Gửi lại lời mời (`Resend`) và Hủy lời mời (`Cancel`) hiện chỉ mới được cài đặt cục bộ tại `SystemAdmin\Commands` (`ResendVacantTenantAdminInvitation` và `CancelVacantTenantAdminInvitation`).
  - `TenantAdmin` và `DepartmentAdmin` khi gửi nhầm địa chỉ email nhân sự mới hoặc khi thư mời bị quá hạn (48h) hoàn toàn không có công cụ để Hủy bỏ hoặc Gửi lại. Điều này dẫn tới việc CSDL tồn đọng các tài khoản "rác" chưa kích hoạt, đồng thời giam giữ vĩnh viễn hạn mức lưu trữ Quota đã phân bổ tạm cho họ.

### 1.2 Mục tiêu Nghiệp vụ (Business Goals)
1. **Hợp nhất và Chuẩn hóa Vòng đời Lời mời (Unified Invitation Lifecycle):**
   - Xây dựng một phân hệ nghiệp vụ thống nhất phục vụ toàn bộ các thao tác: **Gửi lại (Resend)**, **Hủy bỏ (Cancel)**, và **Truy vấn danh sách lời mời đang chờ (Get Pending Invitations)**.
2. **Cơ chế Dọn dẹp Thông minh (Smart Cleanup):**
   - Khi hủy lời mời gửi nhầm cho người ngoài (chưa từng đăng nhập, chưa xác nhận email), hệ thống tự động xóa cứng (`Hard Delete`) toàn bộ User, Role, StorageQuota để giữ CSDL sạch 100% và hoàn trả hạn mức lưu trữ khả dụng cho tổ chức/phòng ban (*Zero Quota Leakage*).
   - Khi hủy lời mời đối với cựu nhân sự cũ: Chỉ gỡ liên kết tổ chức/phòng ban và vô hiệu hóa tài khoản, bảo toàn lịch sử danh tính (*Account Identity Preservation*).
3. **Phân quyền Đa tầng & Bảo vệ Ranh giới (Scope Guard & IDOR Defense):**
   - Bảo đảm tuyệt đối người gọi chỉ có thể tác động lên các lời mời nằm trong phạm vi quyền hạn và ranh giới quản lý của mình (`TenantId`, `DepartmentId`, cấp bậc Role).
4. **Tương thích ngược 100% (Backward Compatibility):**
   - Duy trì ổn định các API endpoint cũ của SystemAdmin để không làm gián đoạn ứng dụng Frontend hiện tại.

---

## 2. Actors & Authorization Matrix

| Actor | Vai trò | Cơ chế Xác thực Danh tính & Ranh giới Thẩm quyền | Hành động Được phép |
| :--- | :--- | :--- | :--- |
| **Originator (Chính chủ Người gửi)** | Người phát hành lời mời ban đầu | **Xác thực trực tiếp (`caller.UserId == targetUser.CreatedByUserId`):** Áp dụng cho mọi cấp (SystemAdmin, TenantAdmin, DepartmentAdmin). Bất kỳ ai phát hành lời mời đều có quyền tối cao quản lý lời mời do chính mình tạo ra. | - Resend lời mời do chính mình gửi.<br/>- Cancel lời mời do chính mình gửi. |
| **SystemAdmin** | Quản trị viên Toàn hệ thống | **Toàn hệ thống (Cross-Tenant):** Có quyền Override ở cấp cao nhất trên mọi Tenant, mọi Department, mọi vai trò (kể cả không phải người gửi ban đầu). | - Resend / Cancel mọi lời mời trong toàn hệ thống.<br/>- Xem danh sách lời mời toàn hệ thống.<br/>- Quản lý lời mời Vacant Tenant Admin. |
| **TenantAdmin** | Quản trị viên Doanh nghiệp | **Nội bộ Tenant (`target.TenantId == caller.TenantId`):** Quản lý lời mời do chính mình gửi (`CreatedByUserId == caller.UserId`), hoặc các lời mời do Trưởng phòng ban bên dưới gửi trong cùng Tenant (`target.Role != 'TenantAdmin'/'SystemAdmin'`). Tuyệt đối cấm thao tác xuyên Tenant. | - Resend / Cancel lời mời trong Tenant của mình.<br/>- Override hủy lời mời của Trưởng phòng cấp dưới khi cần thiết.<br/>- Xem danh sách lời mời đang chờ của Tenant. |
| **DepartmentAdmin** | Trưởng phòng ban | **Nội bộ Phòng ban (`target.TenantId == caller.TenantId` VÀ `target.DepartmentId == caller.DepartmentId`):** Quản lý lời mời do chính mình gửi (`CreatedByUserId == caller.UserId`), hoặc lời mời nhân viên trong phòng ban do Trưởng phòng tiền nhiệm để lại. Chỉ tác động lên vai trò `Employee`. | - Resend / Cancel lời mời nhân viên trong phòng ban của mình.<br/>- Xem danh sách lời mời đang chờ của phòng ban. |
| **Anonymous / Employee** | Người dùng thường hoặc nặc danh | Không có thẩm quyền. | **Bị từ chối `401 Unauthorized` hoặc `403 Forbidden`**. |

---

## 3. Functional Requirements (EARS)

### Nhóm 1: Kiểm tra Thẩm quyền & Ranh giới Phạm vi (Scope Guard & IDOR Defense)

- **EARS-01 (Ubiquitous):** Hệ thống `SHALL` áp dụng cơ chế xác thực JWT và kiểm tra ranh giới thẩm quyền (Scope Guard) kết hợp đối chiếu người tạo (`targetUser.CreatedByUserId`) cho mọi yêu cầu thao tác trên Lời mời (`ResendInvitationCommand`, `CancelInvitationCommand`, `GetPendingInvitationsQuery`).
- **EARS-02 (Unwanted / Anonymous Caller):** `IF` người gọi chưa xác thực hoặc token JWT không hợp lệ, `THEN` hệ thống `SHALL` từ chối yêu cầu với mã lỗi `401 Unauthorized`.
- **EARS-03 (Unwanted / Forbidden Role):** `IF` người gọi mang vai trò không phải `SystemAdmin`, `TenantAdmin`, hoặc `DepartmentAdmin`, `THEN` hệ thống `SHALL` từ chối với mã lỗi `403 Forbidden` (`"Bạn không có quyền quản lý lời mời trong hệ thống."`).
- **EARS-04 (Unwanted / TenantAdmin Cross-Tenant IDOR):** `IF` người gọi là `TenantAdmin` nhưng tài khoản mục tiêu (`TargetUserId`) có `TenantId != caller.TenantId` hoặc mục tiêu mang vai trò `SystemAdmin` / `TenantAdmin`, `THEN` hệ thống `SHALL` từ chối với mã lỗi `403 Forbidden` (`"Bạn chỉ có quyền quản lý lời mời trong nội bộ tổ chức của mình."`).
- **EARS-05 (Unwanted / DepartmentAdmin Cross-Department IDOR):** `IF` người gọi là `DepartmentAdmin` nhưng tài khoản mục tiêu có `TenantId != caller.TenantId` hoặc `DepartmentId != caller.DepartmentId` hoặc mục tiêu không mang vai trò `Employee`, `THEN` hệ thống `SHALL` từ chối với mã lỗi `403 Forbidden` (`"Bạn chỉ có quyền quản lý lời mời nhân viên trong phòng ban của mình."`).
- **EARS-06 (Unwanted / Target User Not Found):** `IF` không tìm thấy người dùng với `TargetUserId` cung cấp trong CSDL, `THEN` hệ thống `SHALL` từ chối với mã lỗi `404 NotFound` (`"Không tìm thấy thông tin tài khoản được mời."`).

---

### Nhóm 2: Gửi lại Lời mời (Resend Invitation)

- **EARS-07A (Event-driven / Originator Authority for Resend):** `WHEN` người gọi có `caller.UserId == targetUser.CreatedByUserId` gửi `ResendInvitationCommand` hợp lệ, hệ thống `SHALL` công nhận quyền gửi lại của chính chủ người phát hành lời mời.
- **EARS-07B (Event-driven / Hierarchical Scope for Resend):** `WHEN` người gọi là `SystemAdmin`, hoặc là `TenantAdmin` cùng `TenantId`, hoặc là `DepartmentAdmin` cùng `TenantId` và `DepartmentId` gửi `ResendInvitationCommand`, hệ thống `SHALL` cho phép quyền gửi lại lời mời theo phân cấp quản trị doanh nghiệp (kể cả khi người mời ban đầu vắng mặt).
- **EARS-07C (Unwanted / Unauthorized Resend):** `IF` người gọi không phải chính chủ người tạo (`caller.UserId != targetUser.CreatedByUserId`) VÀ không thỏa mãn thẩm quyền phân cấp theo EARS-07B, `THEN` hệ thống `SHALL` từ chối với mã lỗi `403 Forbidden` (`"Bạn không có quyền gửi lại lời mời này."`).
- **EARS-08 (Unwanted / Target User Already Active):** `IF` người dùng mục tiêu đã kích hoạt tài khoản (`user.EmailConfirmed == true` VÀ `user.IsActive == true`), `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Tài khoản này đã được kích hoạt thành công, không thể gửi lại lời mời."`).
- **EARS-09 (Unwanted / Resend Rate Limit Exceeded):** `IF` khoảng thời gian kể từ lần phát hành/gửi lại lời mời gần nhất của tài khoản mục tiêu chưa đủ 120 giây (2 phút), `THEN` hệ thống `SHALL` từ chối với mã lỗi `429 TooManyRequests` (`"Vui lòng đợi ít nhất 2 phút trước khi gửi lại lời mời cho email này."`).
- **EARS-10 (Event-driven / Token Refresh & Expiry Extension):** `WHEN` yêu cầu gửi lại hợp lệ, hệ thống `SHALL`:
  1. Đánh dấu vô hiệu hóa/thu hồi toàn bộ token kích hoạt cũ của người dùng này qua `IInvitationIssuer`;
  2. Tạo mã token bảo mật mới có thời hạn hiệu lực chính xác 48 giờ (`ExpiresAt = DateTime.UtcNow.AddHours(48)`);
  3. Cập nhật thời điểm gửi lời mời gần nhất (`LastInvitationSentAt = DateTime.UtcNow`).
- **EARS-11 (Event-driven / Dispatch Email via Gmail):** `WHEN` việc cấp mới token thành công trong CSDL, hệ thống `SHALL` gọi dịch vụ email bất đồng bộ `IEmailService` để gửi thư mời kích hoạt mới tới email người nhận kèm theo đường dẫn kích hoạt an toàn.
- **EARS-12 (Event-driven / Audit Log on Resend):** `WHEN` gửi lại lời mời thành công, hệ thống `SHALL` ghi bản ghi `AuditLog` loại `RESEND_INVITATION` lưu vết: `TenantId`, `DepartmentId`, `CallerUserId`, `TargetUserId`, `TargetEmail`, và `Timestamp`.

---

### Nhóm 3: Hủy Lời mời & Dọn dẹp Thông minh (Cancel Invitation with Smart Cleanup)

- **EARS-13A (Event-driven / Originator Authority for Cancel):** `WHEN` người gọi có `caller.UserId == targetUser.CreatedByUserId` gửi `CancelInvitationCommand` hợp lệ với `TargetUserId`, hệ thống `SHALL` công nhận thẩm quyền hủy lời mời của chính chủ người phát hành ban đầu.
- **EARS-13B (Event-driven / DepartmentAdmin Scope for Cancel):** `WHEN` người gọi là `DepartmentAdmin` có `caller.TenantId == targetUser.TenantId` VÀ `caller.DepartmentId == targetUser.DepartmentId` VÀ `targetUser` có vai trò `Employee`, hệ thống `SHALL` công nhận thẩm quyền hủy lời mời của Trưởng phòng ban (đảm bảo Trưởng phòng mới có thể dọn dẹp các lời mời do Trưởng phòng tiền nhiệm để lại).
- **EARS-13C (Event-driven / TenantAdmin Scope for Cancel):** `WHEN` người gọi là `TenantAdmin` có `caller.TenantId == targetUser.TenantId` VÀ `targetUser` không mang vai trò `SystemAdmin`/`TenantAdmin` khác, hệ thống `SHALL` cho phép quyền hủy mọi lời mời cấp dưới trong Tenant của mình.
- **EARS-13D (Event-driven / SystemAdmin Override for Cancel):** `WHEN` người gọi là `SystemAdmin`, hệ thống `SHALL` cho phép quyền tối cao hủy mọi lời mời trong toàn hệ thống.
- **EARS-13E (Unwanted / Unauthorized Cancel):** `IF` người gọi không phải chính chủ người tạo (`caller.UserId != targetUser.CreatedByUserId`) VÀ không thỏa mãn bất kỳ điều kiện thẩm quyền kế thừa nào (EARS-13B, EARS-13C, EARS-13D), `THEN` hệ thống `SHALL` từ chối với mã lỗi `403 Forbidden` (`"Bạn không có quyền hủy lời mời này do không phải người tạo hoặc không có thẩm quyền quản lý đối tượng này."`).
- **EARS-14 (Unwanted / Target User Already Active):** `IF` người dùng mục tiêu đã kích hoạt tài khoản (`user.EmailConfirmed == true` VÀ `user.IsActive == true`), `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Tài khoản đã kích hoạt, không thể hủy lời mời. Vui lòng sử dụng quy trình thôi việc/vô hiệu hóa nhân sự (Offboard)."`).
- **EARS-15 (Event-driven / Token Revocation):** `WHEN` hủy lời mời hợp lệ, hệ thống `SHALL` lập tức thu hồi và đánh dấu vô hiệu hóa toàn bộ token kích hoạt chưa sử dụng của tài khoản này qua `IInvitationIssuer`.
- **EARS-16 (Event-driven / Smart Cleanup for New External Invitee):** `WHEN` tài khoản mục tiêu là người ngoài hoặc gửi nhầm (`user.LastLoginAt == null` VÀ `user.EmailConfirmed == false`), hệ thống `SHALL` thực hiện xóa sạch dữ liệu (Hard-Delete Cleanse):
  1. Xóa các bản ghi gán quyền trong `UserRoles`;
  2. Xóa các bản ghi hạn mức trong `UserStorageQuotas` (giải phóng dung lượng Quota);
  3. Xóa vĩnh viễn bản ghi `User` khỏi bảng `Users`.
- **EARS-17 (Event-driven / Smart Cleanup for Former Employee):** `WHEN` tài khoản mục tiêu đã từng có lịch sử đăng nhập trước đó (`user.LastLoginAt != null`), hệ thống `SHALL` bảo toàn danh tính người dùng:
  1. Gỡ liên kết tổ chức và phòng ban: đặt `user.TenantId = null`, `user.DepartmentId = null`;
  2. Đặt `user.IsActive = false`;
  3. Thu hồi phần hạn mức Quota chưa sử dụng để hoàn trả vào quỹ Quota chung.
- **EARS-18 (Event-driven / Audit Log on Cancel):** `WHEN` hủy lời mời thành công, hệ thống `SHALL` ghi bản ghi `AuditLog` loại `CANCEL_INVITATION` ghi rõ chi tiết: người thực hiện, email mục tiêu, và phương thức dọn dẹp đã áp dụng (`HARD_DELETE` hay `UNLINK_ACCOUNT`).

---

### Nhóm 4: Truy vấn Danh sách Lời mời Đang chờ (Get Pending Invitations)

- **EARS-19 (Event-driven / Scoped Pending List Query):** `WHEN` người gọi gửi yêu cầu `GetPendingInvitationsQuery`, hệ thống `SHALL` trả về danh sách các tài khoản đang ở trạng thái chờ kích hoạt (`!EmailConfirmed || !IsActive`) được lọc nghiêm ngặt theo phạm vi của người gọi:
  1. Nếu người gọi là `SystemAdmin`: Trả về danh sách trên toàn hệ thống (có thể lọc theo `TenantId` nếu truyền vào query param);
  2. Nếu người gọi là `TenantAdmin`: Chỉ trả về danh sách các lời mời thuộc chính `TenantId` của người gọi (loại trừ `SystemAdmin`);
  3. Nếu người gọi là `DepartmentAdmin`: Chỉ trả về danh sách các lời mời thuộc chính `TenantId` VÀ `DepartmentId` của người gọi.
- **EARS-20 (Ubiquitous / Expiration Status Computation):** Đối với mỗi bản ghi lời mời trả về, hệ thống `SHALL` tính toán và đính kèm trạng thái hiệu lực:
  * `IsExpired = (DateTime.UtcNow > TokenExpiresAt)`;
  * `RemainingTime = TokenExpiresAt - DateTime.UtcNow` (nếu chưa hết hạn).
- **EARS-21 (State-driven / Search and Pagination):** `WHILE` truy vấn danh sách lời mời, hệ thống `SHALL` hỗ trợ phân trang chuẩn (`PageNumber`, `PageSize`) và tìm kiếm theo từ khóa (`SearchTerm`) khớp với Email hoặc Họ tên.

---

### Nhóm 5: Tương thích Ngược Endpoints Hiện hành (Backward Compatibility Facade)

- **EARS-22 (Ubiquitous):** Hệ thống `SHALL` duy trì hoạt động không đổi của 2 endpoint hiện hành tại `TenantsController`:
  * `POST /api/admin/tenants/{tenantId}/resend-admin-invitation`
  * `POST /api/admin/tenants/{tenantId}/cancel-admin-invitation`
- **EARS-23 (Event-driven):** `WHEN` endpoint cũ của TenantAdmin khuyết được gọi, hệ thống `SHALL` tìm bản ghi `TenantAdmin` pending tương ứng của Tenant đó và thực thi logic `Resend` / `Cancel` với cơ chế Smart Cleanup đồng nhất.

---

## 4. Non-Functional Requirements (NFR)

- **NFR-SEC-01 (Bảo mật Token Kích hoạt):** Token mời kích hoạt phải là chuỗi an toàn mã hóa ngẫu nhiên tối thiểu 64 ký tự, có thời hạn hiệu lực chính xác 48 giờ. Mọi token cũ bắt buộc phải bị vô hiệu hóa khi có lệnh Resend hoặc Cancel.
- **NFR-SEC-02 (Chính sách Zero Secret):** Tuyệt đối không xuất hiện mật khẩu người dùng trong toàn bộ quy trình lời mời. Người được mời tự thiết lập mật khẩu khi truy cập liên kết kích hoạt.
- **NFR-PERF-01 (Thời gian Phản hồi):** Thời gian phản hồi của lệnh `ResendInvitationCommand` và `CancelInvitationCommand` phải $\le 500\text{ms}$ (thao tác gửi email qua Gmail được thực thi dạng Fire-and-Forget hoặc Background Task độc lập sau khi commit CSDL).
- **NFR-RATE-01 (Chống Spam Email):** Áp dụng Rate Limit tối thiểu 120 giây giữa các lần gọi Resend cho cùng một tài khoản để bảo vệ danh tiếng Mail Server (SPF/DKIM/DMARC) và ngăn ngừa hành vi lạm dụng.
- **NFR-DATA-01 (Bảo toàn Hạn mức Quota):** Tuyệt đối không xảy ra rò rỉ dung lượng Quota (*Zero Quota Leakage*). Khi hủy lời mời, 100% dung lượng đã phân bổ tạm cho tài khoản chưa kích hoạt phải được thu hồi trọn vẹn về cho phòng ban/tổ chức.

---

## 5. Data Model & Contract Specifications

### 5.1 Commands & DTOs

#### Command: ResendInvitationCommand
```csharp
namespace CleanArchCqrs.Application.Features.Invitations.Commands.ResendInvitation;

public sealed record ResendInvitationCommand(
    Guid TargetUserId
) : IRequest<Result<ResendInvitationResultDto>>;

public sealed record ResendInvitationResultDto(
    Guid TargetUserId,
    string Email,
    DateTime NewExpiresAt,
    string Message
);
```

#### Command: CancelInvitationCommand
```csharp
namespace CleanArchCqrs.Application.Features.Invitations.Commands.CancelInvitation;

public sealed record CancelInvitationCommand(
    Guid TargetUserId
) : IRequest<Result<CancelInvitationResultDto>>;

public sealed record CancelInvitationResultDto(
    Guid TargetUserId,
    string Email,
    string CleanupAction, // "HARD_DELETED" hoặc "UNLINKED_FORMER_EMPLOYEE"
    string Message
);
```

#### Query: GetPendingInvitationsQuery
```csharp
namespace CleanArchCqrs.Application.Features.Invitations.Queries.GetPendingInvitations;

public sealed record GetPendingInvitationsQuery(
    Guid? TenantId = null,
    Guid? DepartmentId = null,
    string? SearchTerm = null,
    int PageNumber = 1,
    int PageSize = 20
) : IRequest<Result<PaginatedList<PendingInvitationDto>>>;

public sealed record PendingInvitationDto(
    Guid UserId,
    string FullName,
    string Email,
    string RoleName,
    Guid? TenantId,
    string? TenantName,
    Guid? DepartmentId,
    string? DepartmentName,
    long QuotaBytes,
    DateTime CreatedAt,
    DateTime? LastInvitationSentAt,
    DateTime TokenExpiresAt,
    bool IsExpired
);
```

### 5.2 API Endpoints Matrix

| HTTP Method | Route | Authorization | Caller Allowed | Mô tả |
| :--- | :--- | :--- | :--- | :--- |
| `POST` | `/api/invitations/{userId}/resend` | Bearer JWT | SystemAdmin, TenantAdmin, DepartmentAdmin | Gửi lại email lời mời kích hoạt (gia hạn 48h) |
| `POST` | `/api/invitations/{userId}/cancel` | Bearer JWT | SystemAdmin, TenantAdmin, DepartmentAdmin | Hủy lời mời đang chờ kèm Smart Cleanup |
| `GET` | `/api/invitations/pending` | Bearer JWT | SystemAdmin, TenantAdmin, DepartmentAdmin | Lấy danh sách lời mời đang chờ theo phạm vi quyền |
| `POST` | `/api/admin/tenants/{tenantId}/resend-admin-invitation` | Bearer JWT | SystemAdmin | Endpoint tương thích ngược cho Vacant Tenant Admin |
| `POST` | `/api/admin/tenants/{tenantId}/cancel-admin-invitation` | Bearer JWT | SystemAdmin | Endpoint tương thích ngược cho Vacant Tenant Admin |

---

## 6. Error Handling & Contracts

| HTTP Status | Error Code | Điều kiện Gặp lỗi | Thông điệp Trả về |
| :--- | :--- | :--- | :--- |
| `401 Unauthorized` | `AUTH_UNAUTHORIZED` | Người gọi thiếu JWT hoặc token hết hạn. | "Yêu cầu xác thực tài khoản hợp lệ." |
| `403 Forbidden` | `SCOPE_VIOLATION` | Người gọi vượt quyền hoặc thao tác sang Tenant/Department khác. | "Bạn không có quyền quản lý lời mời này do vi phạm ranh giới tổ chức/phòng ban." |
| `404 NotFound` | `INVITATION_NOT_FOUND` | Không tìm thấy `TargetUserId` tương ứng trong CSDL. | "Không tìm thấy thông tin tài khoản được mời." |
| `400 BadRequest` | `ACCOUNT_ALREADY_ACTIVE` | Tài khoản mục tiêu đã kích hoạt thành công (`IsActive == true`). | "Tài khoản này đã được kích hoạt, không thể thực hiện thao tác trên lời mời." |
| `429 TooManyRequests` | `RESEND_RATE_LIMITED` | Gửi lại lời mời liên tiếp trong vòng dưới 120 giây. | "Vui lòng đợi ít nhất 2 phút trước khi gửi lại lời mời cho email này." |
| `500 InternalServerError`| `SERVER_ERROR` | Lỗi ngoại lệ hệ thống hoặc kết nối cơ sở dữ liệu. | "Đã xảy ra lỗi trong quá trình xử lý lời mời. Vui lòng thử lại sau." |

---

## 7. Acceptance Criteria (DoD)

- [ ] **AC-01 (Scope & Originator Enforcement):** Xác thực 100% quyền chính chủ người tạo (`targetUser.CreatedByUserId == caller.UserId`) hoặc thẩm quyền cấp quản lý kế nhiệm (`SystemAdmin` toàn quyền, `TenantAdmin` trong Tenant, `DepartmentAdmin` trong Department). Chặn IDOR 100%: TenantAdmin A không thể hủy/gửi lại lời mời của Tenant B; DepartmentAdmin không thể hủy/gửi lại lời mời ngoài phòng ban của mình. Người không có thẩm quyền bị trả về `403 Forbidden`.
- [ ] **AC-02 (Resend Flow):** Bấm "Gửi lại" vô hiệu hóa token cũ, sinh token mới 48h, cập nhật `LastInvitationSentAt` và gửi email kích hoạt qua Gmail thành công.
- [ ] **AC-03 (Resend Rate Limit):** Thử bấm "Gửi lại" lần thứ hai trong vòng 2 phút phải nhận lỗi `429 TooManyRequests`.
- [ ] **AC-04 (Smart Cleanup - Người ngoài):** Hủy lời mời gửi cho email mới chưa từng đăng nhập $\rightarrow$ Bản ghi `User`, `UserRoles`, `UserStorageQuotas` bị xóa sạch khỏi CSDL; Quota khả dụng của phòng ban/tổ chức được hoàn trả đủ.
- [ ] **AC-05 (Smart Cleanup - Cựu nhân sự):** Hủy lời mời gửi cho cựu nhân sự cũ $\rightarrow$ Bản ghi `User` vẫn còn với `TenantId = null`, `DepartmentId = null`, `IsActive = false`.
- [ ] **AC-06 (Pending List Query):** Gọi `GET /api/invitations/pending` trả về đúng các bản ghi pending thuộc quyền của caller; hiển thị chính xác cờ `IsExpired`.
- [ ] **AC-07 (Audit Logging):** Mọi hành động Resend và Cancel đều sinh bản ghi `AuditLog` với đầy đủ thông tin caller và target.
- [ ] **AC-08 (Backward Compatibility):** Các API cũ `/api/admin/tenants/{tenantId}/resend-admin-invitation` và `/cancel-admin-invitation` vẫn hoạt động bình thường trên màn hình Quản lý Tenant của SystemAdmin.

---

## 8. Out of Scope

- Không can thiệp vào quy trình kích hoạt mật khẩu phía người dùng (`AcceptInvitation`).
- Không hỗ trợ thu hồi lời mời đối với tài khoản đã được kích hoạt thành công (khi đó phải dùng quy trình Offboarding).
- Không mở tính năng đăng ký tài khoản tự do (Self-Registration).
- Không can thiệp vào các tệp tin trong hệ thống (Zero File Transfer).

---

## 9. Adversarial Quality Pass

### 9.1 Pre-mortem (Giả định sự cố)
- **Kịch bản 1: Kẻ xấu lợi dụng Resend để Spam Mail Server:**
  * *Hậu quả:* IP gửi mail bị Gmail đưa vào danh sách đen (Blacklist).
  * *Biện pháp phòng ngừa:* Bắt buộc áp dụng `NFR-RATE-01` (chặn 120s giữa 2 lần resend cho cùng 1 user) và Scope Guard kiểm tra quyền trước khi phát token.
- **Kịch bản 2: TenantAdmin sửa `TargetUserId` trên payload để xóa nhầm tài khoản của Tenant khác (IDOR):**
  * *Hậu quả:* Vi phạm nghiêm trọng ranh giới phân vùng Multi-Tenant.
  * *Biện pháp phòng ngừa:* Bắt buộc so sánh `targetUser.TenantId == caller.TenantId` tại Handler trước khi thực thi bất kỳ truy vấn xóa nào.

### 9.2 Domain Walkthrough
- Đã thẩm định luồng bình thường (Happy Path) và luồng lỗi (Error Path) cho cả 3 tác nhân.
- Cơ chế Smart Cleanup giải quyết triệt để vấn đề rác dữ liệu mà không làm mất lịch sử của cựu nhân sự.

---

## 10. Feature Lock

- **Locked scope:** Toàn bộ đặc tả nghiệp vụ, ranh giới phân quyền Scope Guard, cú pháp EARS, cơ chế Smart Cleanup và API contracts thuộc tính năng `invitation-lifecycle` v1.0.0.
- **Deferred work:** Chưa triển khai tính năng tự động gửi email nhắc nhở trước khi token hết hạn (Reminder Email Batch Job); chưa triển khai giao diện quản lý lời mời hàng loạt (Bulk Invitation Actions).
- **Change path:** `/sdd-update --feature=invitation-lifecycle --artifact=spec --bump=<patch|minor|major> --reason="..."`
- **Lock boundary:** Chỉ áp dụng khóa phân hệ quản lý vòng đời lời mời, không ảnh hưởng đến các tính năng khác trong dự án.

---

## Corrective requirements — INV-RESEND-SYNC-1 (2026-11-21)

This scoped correction is approved by ManhNT in `.sdd/reviews/resend-invitation-version-sync-2026-11-21.md`. The historical review below is preserved and does not itself authorize new work. Endpoint/DTO and unrelated lifecycle contracts are unchanged.

- **REQ-RS-001:** WHEN an authorized resend passes existing active-account/scope/throttle checks, the system SHALL coordinate its account-version change, identity provisioning event, and audit under the existing authorization mutation transaction for the account's tenant scope, or global scope when no tenant exists.
- **REQ-RS-002:** WHEN coordination is absent, fails, rolls back, or returns an operation without executing this request's persistence callback, the handler SHALL NOT send a newly claimed invitation or independently commit the account-version change. Existing security error semantics remain fail-closed.
- **REQ-RS-003:** WHEN coordinated persistence commits, the system SHALL use the existing authorization publication/outbox flow so the DMS user projection can converge to the same version as the provisioned Auth identity. Activation SHALL remain blocked during incomplete publication; no version comparison is relaxed.
- **REQ-RS-004:** WHEN persistence has committed and email delivery subsequently fails, retain the existing committed/audited resend outcome without exposing credentials or invitation tokens in logs. Existing role/IDOR, already-active, 120-second rate-limit and 48-hour lifetime behavior remains unchanged.
- **REQ-RS-005:** WHEN repairing pre-existing drift, use authoritative application publication/recovery services under a separately reviewed operational boundary; preserve account data and invitations and never manually decrement versions or mark activation/readiness complete.

Local acceptance evidence must distinguish coordinated callback tests from actual MySQL/Redis publication and invitee-performed activation. No production completion claim follows from mock/InMemory tests.

## AI Agent Recommendation

- **Status:** PENDING HUMAN REVIEW
- **Scope:** SDD Phase 1 Specification cho Feature `invitation-lifecycle` (`.sdd/features/user-lifecycle/invitation-lifecycle/SPEC.md`).
- **Recommendation:** Phê duyệt tài liệu SPEC.md v1.0.0 với đầy đủ 8 thành phần chuẩn mực SDD, quy chuẩn EARS chặt chẽ, ma trận phân quyền Scope Guard chống IDOR cho 3 cấp vai trò, cơ chế Smart Cleanup toàn diện và duy trì 100% tương thích ngược API; sẵn sàng chuyển tiếp sang Pha 2 (`PLAN.md`).
- **Evidence:**
  - Kế thừa trực tiếp từ `CONTEXT.md` đã được Human Reviewer phê duyệt `APPROVED`.
  - Tuân thủ nghiêm ngặt nguyên tắc 100% Invitation-First của dự án.
  - Cung cấp giải pháp tổng quát thay thế cho việc viết cục bộ tại từng thư mục vai trò.
- **Risks and assumptions:**
  - Rủi ro Rate Limit: Cần lưu trường `LastInvitationSentAt` trên bản ghi User hoặc Token để tính toán thời gian chờ 120s.
  - Rủi ro IDOR: Được triệt tiêu hoàn toàn nhờ Scope Guard tại Application Handler.
- **Alternatives considered:**
  - *Chỉ bổ sung riêng cho DepartmentAdmin và TenantAdmin tại các Controller riêng rẽ:* Bị loại trừ do gây trùng lặp mã nguồn và khó kiểm soát nhất quán cơ chế dọn dẹp CSDL.
- **Required human decision:** Human reviewer xem xét và phê duyệt `SPEC.md` v1.0.0 để khóa đặc tả (Feature Lock) và tiến hành lập kế hoạch kỹ thuật chi tiết (`PLAN.md`).

---

## Human Final Review

- **Status:** APPROVED & LOCKED
- **Decision:** Phê duyệt và Khóa toàn bộ SPEC.md v1.0.0 cho tính năng invitation-lifecycle, thống nhất cơ chế xác thực người tạo (CreatedByUserId), phân quyền phân tầng (Hierarchical Scope Guard), quy trình Resend và Cancel kèm Smart Cleanup.
- **Reviewer:** User (Product Owner / Tech Lead)
- **Reviewed at:** 2026-11-13T02:01:30+07:00
- **Follow-up:** Tiến hành lập kế hoạch kỹ thuật PLAN.md (Pha 2 SDD).

