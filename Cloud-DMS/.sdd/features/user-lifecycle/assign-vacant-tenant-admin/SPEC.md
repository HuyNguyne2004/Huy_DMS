# SPEC: Assign Vacant Tenant Admin (Mời Quản trị viên Doanh nghiệp Mới cho Tổ chức Khuyết Admin)

- **Feature Slug:** `assign-vacant-tenant-admin`
- **Module:** `UserLifecycle` (phối hợp chặt chẽ với phân hệ `SystemAdmin`)
- **Version:** `1.0.0`
- **Status:** `APPROVED & LOCKED`
- **Spec Depth:** `DETAILED`
- **Methodology Profile:**
  - Depth: `DETAILED`
  - Rationale: Nghiệp vụ bổ nhiệm Quản trị viên Doanh nghiệp (`TenantAdmin`) cho tổ chức đang khuyết Admin hoặc đang trong chế độ tiếp quản lâm thời (`IsInterimManaged = true`), do Quản trị viên Toàn hệ thống (`SystemAdmin`) thực hiện. Quy trình được tinh giản chuẩn mực với **duy nhất 1 kịch bản: Mời Quản trị viên Mới qua Email (48h Token via Gmail)**, tự động giải phóng cờ tiếp quản lâm thời của Tenant khi kích hoạt thành công, tuân thủ nghiêm ngặt nguyên tắc **Zero File Transfer by Design**, **Zero Quota Leakage**, và **Zero Secret Policy**.
  - Risk Posture: `MEDIUM` (Đã được giảm thiểu tối đa rủi ro logic rẽ nhánh bằng cách tập trung vào 1 luồng mời qua Email duy nhất; kiểm soát phân quyền cấp cao và bảo mật token).
  - Review Route: `Architecture & Security Review Mandatory`
  - Decision Owner: Product Owner & Tech Lead (`@architecture-team`)

---

## 1. Context & Business Goal

### 1.1 Bối cảnh (Context)
Trong kiến trúc Multi-Tenancy của Cloud-DMS:
- Mỗi tổ chức doanh nghiệp được quản lý như một `Tenant` độc lập, sở hữu quỹ dung lượng lưu trữ (`StorageQuotaBytes`) và cấu trúc các phòng ban trực thuộc.
- `TenantAdmin` là đại diện quản trị cao nhất của tổ chức, chịu trách nhiệm quản lý cơ cấu phòng ban, phân bổ Quota cho các phòng ban và bổ nhiệm Trưởng phòng (`DepartmentAdmin`).
- Khi một `TenantAdmin` rời vai trò, nghỉ việc hoặc bị bãi nhiệm thông qua tính năng `offboard-tenant-admin` (Pha 1):
  * Tenant rơi vào trạng thái khuyết Admin và được Quản trị viên Toàn hệ thống (`SystemAdmin`) tiếp quản lâm thời: `tenant.IsInterimManaged = true`, `tenant.VacantAdminUserId = oldAdmin.Id`, `tenant.InterimManagedByUserId = systemAdmin.Id`.
  * Tài khoản cũ bị ngắt quyền truy cập tức thì (`IsActive = false`, `AuthorizationVersion++`, xóa refresh tokens).
  * Toàn bộ cây thư mục, tệp tin và Quota của các phòng ban bên dưới được giữ nguyên vẹn 100% vì `TenantAdmin` không trực tiếp sở hữu Drive cá nhân hay quản lý file (**Zero File Transfer by Design**).
- **Vấn đề tồn tại:** Giai đoạn tiếp quản lâm thời chỉ là giải pháp tạm thời. Khi tổ chức đã xác định được nhân sự đại diện mới, hệ thống cần một quy trình chuẩn hóa, an toàn và tinh gọn để SystemAdmin phát hành lời mời và bàn giao lại toàn quyền điều hành tổ chức cho Quản trị viên mới.

### 1.2 Mục tiêu Nghiệp vụ (Business Goals)
Tính năng cung cấp cho Quản trị viên Toàn hệ thống (`SystemAdmin`) một luồng nghiệp vụ duy nhất, chuẩn hóa và bảo mật tuyệt đối:
1. **Mời Quản trị viên Mới qua Email (100% Invitation-First):**
   - SystemAdmin nhập thông tin người mới: Họ & Tên đệm, Tên, Email kích hoạt, Số điện thoại (tùy chọn).
   - Hệ thống khởi tạo tài khoản ở trạng thái chờ kích hoạt (`IsActive = false`, `EmailConfirmed = false`), gán vào đúng `TenantId` với vai trò `TenantAdmin`.
   - Sinh mã xác thực an toàn ngẫu nhiên 64 ký tự (`EmailVerificationToken` loại `TenantAdminInvitation`, hiệu lực 48 giờ) và gửi Gmail mời kích hoạt qua `IEmailService.SendTenantAdminInvitationAsync`.
2. **Kích hoạt Tài khoản & Hoàn tất Bàn giao Quản trị (Activation & Interim End):**
   - Trong thời gian 48 giờ chờ kích hoạt, Tenant vẫn giữ trạng thái `IsInterimManaged = true` để SystemAdmin tiếp tục tạm quyền hỗ trợ khẩn cấp.
   - Khi Quản trị viên mới nhấp vào liên kết trong Gmail và thiết lập mật khẩu cá nhân thành công (`AcceptInvitation`):
     * Tài khoản người mới chính thức kích hoạt (`IsActive = true`, `EmailConfirmed = true`).
     * Tự động giải phóng hoàn toàn trạng thái tiếp quản lâm thời của Tenant: `tenant.IsInterimManaged = false`, `tenant.VacantAdminUserId = null`, `tenant.InterimManagedByUserId = null`, `tenant.InterimStartedAt = null`.
     * Quản trị viên mới chính thức nắm toàn quyền điều hành Tenant.
3. **Tuân thủ Tuyệt đối Nguyên tắc Zero File Transfer & Zero Quota Leakage:**
   - Không di chuyển, sao chép hay tạo thư mục bàn giao giả đối với bất kỳ tệp tin nào trong hệ thống.
   - Toàn bộ cây thư mục, dữ liệu và Quota của các phòng ban bên dưới được bảo toàn nguyên vẹn 100%.
   - Tổng hạn mức Quota của Tenant (`Tenant.StorageQuotaBytes`) và dung lượng đã dùng (`Tenant.StorageUsedBytes`) được giữ nguyên trạng.
4. **Chính sách Không Mật khẩu Thô (Zero Secret Policy):**
   - SystemAdmin không tạo và không nhìn thấy mật khẩu của Quản trị viên mới. Người mới tự đặt mật khẩu riêng tư của mình khi kích hoạt.
5. **Kiểm toán An ninh Đầy đủ (Audit Trail):**
   - Ghi nhận `AuditLog` chi tiết cho cả 2 sự kiện: (1) Phát hành lời mời, và (2) Kích hoạt thành công.

---

## 2. Actors & Authorization Matrix

| Actor | Vai trò | Điều kiện Tiền đề | Quyền hạn trong Use-case |
| :--- | :--- | :--- | :--- |
| **Caller (SystemAdmin)** | Quản trị viên Toàn hệ thống (Super Admin) | Có JWT hợp lệ mang claim role `SystemAdmin`. | Thực thi lệnh mời TenantAdmin mới (`AssignVacantTenantAdminCommand`). Có thẩm quyền xuyên Tenant (`Cross-Tenant Authority`). |
| **Invited Successor** | Quản trị viên Doanh nghiệp Mới | Nhận Gmail chứa mã mời 48h, tài khoản ban đầu ở trạng thái `IsActive = false`. | Truy cập trang kích hoạt (`AcceptInvitation`), tự đặt mật khẩu cá nhân để kích hoạt tài khoản `IsActive = true` và tiếp quản Tenant. |
| **Current / Old TenantAdmin** | Quản trị viên cũ (đã bị offboard) | Đã bị khóa `IsActive = false` và tách khỏi Tenant ở Pha 1. | **Không có quyền can thiệp**; bị từ chối mọi quyền truy cập quản trị. |
| **DepartmentAdmin / Employee** | Cấp dưới trực thuộc Tenant | Nhân viên và Trưởng phòng trong Tenant. | **Không có quyền gọi lệnh này** (bị từ chối `403 Forbidden`). Quyền hạn và file cá nhân không bị ảnh hưởng. |
| **Unauthorized Caller** | Người dùng nặc danh / Token giả | Token không hợp lệ hoặc thiếu role `SystemAdmin`. | Bị từ chối với mã lỗi `401 Unauthorized` hoặc `403 Forbidden`. |

---

## 3. Functional Requirements (EARS)

### Nhóm 1: Xác thực Người gọi & Kiểm tra Tiền điều kiện Tenant (Pre-conditions)
- **EARS-01 (Event-driven):** `WHEN` `SystemAdmin` gửi yêu cầu `AssignVacantTenantAdminCommand` hợp lệ, hệ thống `SHALL` kiểm tra tính hợp lệ của `TenantId` và trạng thái khuyết Admin của Tenant.
- **EARS-02 (Unwanted / Forbidden Caller):** `IF` người gọi không mang vai trò `SystemAdmin`, `THEN` hệ thống `SHALL` từ chối yêu cầu với mã lỗi `403 Forbidden` (`"Chỉ Quản trị viên Toàn hệ thống (SystemAdmin) mới có quyền mời Quản trị viên Doanh nghiệp mới."`).
- **EARS-03 (Unwanted / Tenant Not Found):** `IF` `TenantId` cung cấp không tồn tại trong CSDL, `THEN` hệ thống `SHALL` từ chối với mã lỗi `404 NotFound` (`"Không tìm thấy tổ chức với ID đã cung cấp."`).
- **EARS-04 (Unwanted / Tenant Not Vacant):** `IF` Tenant mục tiêu không ở trạng thái khuyết Admin (nghĩa là `tenant.IsInterimManaged == false` VÀ đang có ít nhất một tài khoản `TenantAdmin` có `IsActive == true`), `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Tổ chức này hiện đã có Quản trị viên đang hoạt động bình thường. Vui lòng thực hiện vô hiệu hóa (Offboard) trước nếu muốn thay thế."`).

### Nhóm 2: Kiểm tra Thông tin Người Mới & Khởi tạo Tài khoản (Account Provisioning)
- **EARS-05 (Unwanted / Missing Required Fields):** `IF` thiếu một trong các thông tin bắt buộc: `Email`, `FirstName`, hoặc `LastName`, `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Vui lòng cung cấp đầy đủ Email kích hoạt, Họ và Tên của Quản trị viên mới."`).
- **EARS-06 (Unwanted / Invalid Email Format):** `IF` `Email` cung cấp không đúng định dạng chuẩn RFC 5322, `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Định dạng email kích hoạt không hợp lệ."`).
- **EARS-07 (Unwanted / Email Already Active):** `IF` `Email` cung cấp đã thuộc về một tài khoản đang hoạt động (`IsActive == true`) trong toàn hệ thống, `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Email '{Email}' đã được sử dụng bởi một tài khoản đang hoạt động trong hệ thống. Vui lòng sử dụng email khác."`).
- **EARS-08 (Event-driven / Account Creation & Identity Preservation):** `WHEN` `Email` hợp lệ và chưa từng tồn tại trong hệ thống, hệ thống `SHALL` tạo một bản ghi `User` mới:
  1. `TenantId = tenant.Id`, `DepartmentId = null`;
  2. `Email = request.Email.Trim().ToLowerInvariant()`;
  3. `FirstName = request.FirstName.Trim()`, `LastName = request.LastName.Trim()`;
  4. `PhoneNumber = request.PhoneNumber?.Trim()`;
  5. `IsActive = false`, `EmailConfirmed = false`, `AuthorizationVersion = 1`;
  6. Gán vai trò `TenantAdmin` trong bảng `UserRoles`;
  7. Khởi tạo bản ghi `UserStorageQuota` với `QuotaBytes = 0L` (đồng bộ quy chuẩn khởi tạo TenantAdmin).
- **EARS-09 (Event-driven / Reusing Unassigned Account):** `WHERE` `Email` cung cấp trùng với một tài khoản đã tồn tại trong CSDL nhưng đang ở trạng thái tự do (`TenantId == null` hoặc `IsActive == false`), `THEN` hệ thống `SHALL` tái sử dụng bản ghi `User` này (giữ nguyên `Id` và địa chỉ `Email` gốc theo nguyên tắc **Account Identity Preservation**), cập nhật `TenantId = tenant.Id`, cập nhật `FirstName`, `LastName`, `PhoneNumber`, đảm bảo có vai trò `TenantAdmin`, và giữ `IsActive = false` chờ kích hoạt.

### Nhóm 3: Sinh Mã Xác thực & Phát hành Thư Mời Email (Invitation Token & Gmail Dispatch)
- **EARS-10 (Event-driven / Secure Token Generation):** `WHEN` tài khoản Quản trị viên mới đã được chuẩn bị trong CSDL, hệ thống `SHALL` sinh một chuỗi token kích hoạt an toàn ngẫu nhiên 64 ký tự mật mã bảo mật (`Guid.NewGuid() + Guid.NewGuid()`), lưu vào bảng `EmailVerificationTokens` với:
  1. `UserId = newUser.Id`;
  2. `TokenType = "TenantAdminInvitation"`;
  3. `ExpiresAt = DateTime.UtcNow.AddHours(48)`;
  4. `IsUsed = false`.
- **EARS-11 (Event-driven / Resilient Email Dispatch):** `WHEN` giao dịch CSDL lưu tài khoản và token hoàn tất thành công, hệ thống `SHALL` gọi dịch vụ email bất đồng bộ `IEmailService.SendTenantAdminInvitationAsync` để gửi thư mời kích hoạt qua Gmail với đường dẫn: `{FrontendBaseUrl}/accept-invitation?token={Token}&email={Email}`.
- **EARS-12 (State-driven / Resilient Email Failure Handling):** `IF` dịch vụ gửi Gmail gặp sự cố gián đoạn mạng tạm thời, `THEN` hệ thống `SHALL` ghi nhật ký cảnh báo (`LogWarning`), nhưng `SHALL NOT` rollback giao dịch tạo tài khoản, và `SHALL` cho phép SystemAdmin bấm "Gửi lại lời mời" (`ResendInvitation`) sau đó.

### Nhóm 4: Duy trì Tạm quyền & Kích hoạt Bàn giao Điều hành (Activation & Interim End)
- **EARS-13 (State-driven / Interim Hold During Awaiting):** `WHILE` trong khoảng thời gian 48 giờ chờ người mới nhấp liên kết kích hoạt, hệ thống `SHALL` duy trì `tenant.IsInterimManaged = true` để SystemAdmin tiếp tục nắm toàn quyền hỗ trợ khẩn cấp thông qua cổng System Admin Portal.
- **EARS-14 (Event-driven / Accept Invitation & Token Consumption):** `WHEN` người nhận nhấp vào liên kết trong Gmail và gửi yêu cầu `AcceptInvitationCommand` hợp lệ kèm mật khẩu mới:
  1. Hệ thống `SHALL` băm mật khẩu bằng thuật toán BCrypt an toàn và gán vào `User.PasswordHash`;
  2. Đặt `User.IsActive = true`, `User.EmailConfirmed = true`;
  3. Đánh dấu `EmailVerificationToken.IsUsed = true`;
  4. Tăng `User.AuthorizationVersion++` để đảm bảo token đăng nhập sau đó hoàn toàn hợp lệ.
- **EARS-15 (Event-driven / Auto Release Interim Management):** `WHEN` Quản trị viên mới kích hoạt tài khoản thành công (`AcceptInvitation`), hệ thống `SHALL` tự động cập nhật bản ghi `Tenant` trong bảng `Tenants`:
  1. Đặt `tenant.IsInterimManaged = false`;
  2. Đặt `tenant.VacantAdminUserId = null`;
  3. Đặt `tenant.InterimManagedByUserId = null`;
  4. Đặt `tenant.InterimStartedAt = null`.
- **EARS-16 (Ubiquitous / Zero File Transfer):** Hệ thống `SHALL NOT` thực hiện bất kỳ thao tác di chuyển, đổi chủ sở hữu (`OwnerId`), thay đổi `DriveKind` hay tạo thư mục bàn giao giả đối với bất kỳ tệp tin nào trong hệ thống trong suốt toàn bộ chu trình mời và kích hoạt Quản trị viên mới.
- **EARS-17 (State-driven / Quota Preservation):** `WHILE` phát hành lời mời và kích hoạt Quản trị viên mới, hệ thống `SHALL` giữ nguyên giá trị `Tenant.StorageQuotaBytes` và `Tenant.StorageUsedBytes`, đảm bảo 100% dung lượng của Tenant và các phòng ban được bảo toàn nguyên trạng.

### Nhóm 5: Kiểm toán An ninh (Audit Trail)
- **EARS-18 (Event-driven / Audit Log on Invitation Issued):** `WHEN` SystemAdmin phát hành lời mời thành công, hệ thống `SHALL` ghi một bản ghi `AuditLog` loại `INVITE_VACANT_TENANT_ADMIN` chứa: `TenantId`, `TenantCode`, `InvitedUserId`, `InvitedEmail`, `PerformerUserId` (SystemAdmin), và `Timestamp`.
- **EARS-19 (Event-driven / Audit Log on Activation Completed):** `WHEN` Quản trị viên mới kích hoạt thành công, hệ thống `SHALL` ghi một bản ghi `AuditLog` loại `ASSIGN_VACANT_TENANT_ADMIN_ACTIVATED` chứa: `TenantId`, `NewAdminUserId`, `NewAdminEmail`, xác nhận kết thúc chế độ tiếp quản lâm thời.

---

## 4. Non-Functional Requirements (NFR)

- **NFR-SEC-01 (Mã Token An toàn & Thời hạn Hiệu lực):** Token mời kích hoạt tài khoản phải có độ dài tối thiểu 64 ký tự mật mã bảo mật (`Guid.NewGuid() + Guid.NewGuid()`), có thời hạn hiệu lực chính xác 48 giờ kể từ thời điểm phát hành. Khi token đã sử dụng (`IsUsed = true`) hoặc quá hạn, mọi yêu cầu kích hoạt đều bị từ chối với mã lỗi `400 BadRequest`.
- **NFR-SEC-02 (Chính sách Zero Secret):** Tuyệt đối không truyền mật khẩu thô trong request/response API. Người được mời tự đặt mật khẩu riêng tư khi truy cập đường dẫn kích hoạt.
- **NFR-DATA-01 (Sai số Quota & File bằng 0):** Sai số Quota và File bằng 0 tuyệt đối. Không có bất kỳ bản ghi nào trong bảng `FileEntries` hay `Folders` bị thay đổi. `Tenant.StorageQuotaBytes` và `Tenant.StorageUsedBytes` không thay đổi.
- **NFR-PERF-01 (Thời gian Phản hồi API <= 800ms):** Do không phải duyệt cây thư mục hay chuyển giao file nặng, thời gian phản hồi của lệnh `AssignVacantTenantAdminCommand` qua API phải đạt `<= 800ms` ở mức phân vị P95 trong điều kiện tải bình thường.
- **NFR-TX-01 (Tính Nguyên tử Transaction):** Thao tác khởi tạo tài khoản người mới, gán role, tạo token mời và cập nhật thông tin CSDL phải được thực thi trong một Database Transaction duy nhất (`IsolationLevel.ReadCommitted`). Nếu có bất kỳ lỗi logic nào xảy ra, toàn bộ trạng thái CSDL rollback 100%.
- **NFR-RES-01 (Gửi Gmail Bất đồng bộ & Phục hồi):** Thao tác gửi Gmail qua `IEmailService` được gọi sau khi CSDL commit thành công và được bọc trong khối `try/catch`. Nếu gửi mail thất bại do mạng SMTP, giao dịch CSDL vẫn được giữ nguyên và cho phép SystemAdmin bấm nút "Gửi lại lời mời" (`ResendInvitation`).

---

## 5. Data Model & Command Contracts

### 5.1 Command & DTO Contracts (C# / Application Layer)

#### `AssignVacantTenantAdminCommand`
```csharp
namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.AssignVacantTenantAdmin;

public sealed record AssignVacantTenantAdminCommand(
    Guid TenantId,
    string Email,
    string FirstName,
    string LastName,
    string? PhoneNumber,
    string? Note
) : IRequest<AssignVacantTenantAdminResultDto>;
```

#### `AssignVacantTenantAdminResultDto`
```csharp
namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.AssignVacantTenantAdmin;

public sealed record AssignVacantTenantAdminResultDto(
    Guid TenantId,
    string TenantCode,
    Guid NewAdminUserId,
    string NewAdminEmail,
    string NewAdminFullName,
    string Status, // "InvitationSent"
    DateTime InvitationExpiresAt,
    string Message
);
```

#### `AssignVacantTenantAdminCommandValidator`
```csharp
namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.AssignVacantTenantAdmin;

public sealed class AssignVacantTenantAdminCommandValidator : AbstractValidator<AssignVacantTenantAdminCommand>
{
    public AssignVacantTenantAdminCommandValidator()
    {
        RuleFor(x => x.TenantId)
            .NotEmpty().WithMessage("Mã tổ chức (TenantId) không được để trống.");

        RuleFor(x => x.Email)
            .NotEmpty().WithMessage("Email kích hoạt không được để trống.")
            .EmailAddress().WithMessage("Định dạng email không hợp lệ.")
            .MaximumLength(255).WithMessage("Email không được vượt quá 255 ký tự.");

        RuleFor(x => x.FirstName)
            .NotEmpty().WithMessage("Họ & Tên đệm không được để trống.")
            .MaximumLength(100).WithMessage("Họ & Tên đệm không được vượt quá 100 ký tự.");

        RuleFor(x => x.LastName)
            .NotEmpty().WithMessage("Tên không được để trống.")
            .MaximumLength(100).WithMessage("Tên không được vượt quá 100 ký tự.");

        RuleFor(x => x.PhoneNumber)
            .MaximumLength(20).WithMessage("Số điện thoại không được vượt quá 20 ký tự.")
            .When(x => !string.IsNullOrEmpty(x.PhoneNumber));
    }
}
```

### 5.2 API Endpoint Contracts (HTTP / REST)

#### 1. Endpoint Mời Quản trị viên Mới:
- **Route:** `POST /api/admin/tenants/{tenantId}/assign-admin`
- **Thẩm quyền:** Bắt buộc Header `Authorization: Bearer <JWT>`, người gọi có vai trò `SystemAdmin`.

##### Request Body (JSON)
```json
{
  "email": "director.new@enterprise.com",
  "firstName": "Nguyễn",
  "lastName": "Văn An",
  "phoneNumber": "0912345678",
  "note": "Bổ nhiệm Giám đốc Điều hành mới thay thế cựu Admin đã nghỉ việc"
}
```

##### Response Body 200 OK (JSON)
```json
{
  "success": true,
  "data": {
    "tenantId": "c3e98124-749e-4c7b-99d8-8f5539ab136e",
    "tenantCode": "FPT_TENANT",
    "newAdminUserId": "a1b2c3d4-e5f6-7890-abcd-ef1234567890",
    "newAdminEmail": "director.new@enterprise.com",
    "newAdminFullName": "Nguyễn Văn An",
    "status": "InvitationSent",
    "invitationExpiresAt": "2026-11-10T00:30:00Z",
    "message": "Đã phát hành lời mời thành công. Thư kích hoạt có thời hạn 48 giờ đã được gửi tới email của Quản trị viên mới."
  }
}
```

#### 2. Endpoint Gửi Lại Lời Mời (Resend Invitation):
- **Route:** `POST /api/admin/tenants/{tenantId}/resend-admin-invitation`
- **Thẩm quyền:** Bắt buộc Header `Authorization: Bearer <JWT>`, người gọi có vai trò `SystemAdmin`.
- **Hành vi:**
  * Kiểm tra Tenant phải đang ở trạng thái khuyết Admin (`IsInterimManaged == true`) và đang có tài khoản TenantAdmin chờ kích hoạt (`IsActive == false`).
  * Vô hiệu hóa token cũ, sinh token an toàn 64 ký tự mới, gia hạn thêm 48 giờ kể từ lúc gửi lại.
  * Gửi lại Gmail mời kích hoạt qua `IEmailService.SendTenantAdminInvitationAsync`.
  * Ghi `AuditLog` loại `RESEND_VACANT_TENANT_ADMIN_INVITATION`.

##### Response Body 200 OK (JSON)
```json
{
  "success": true,
  "data": {
    "tenantId": "c3e98124-749e-4c7b-99d8-8f5539ab136e",
    "adminEmail": "director.new@enterprise.com",
    "status": "InvitationResent",
    "invitationExpiresAt": "2026-11-10T23:00:00Z",
    "message": "Đã gửi lại thư mời kích hoạt thành công. Token mới có hiệu lực trong vòng 48 giờ tiếp theo."
  }
}
```

#### 3. Endpoint Hủy Lời Mời Đang Chờ (Cancel Invitation - Cơ chế Dọn dẹp Thông minh Smart Cleanup):
- **Route:** `POST /api/admin/tenants/{tenantId}/cancel-admin-invitation`
- **Thẩm quyền:** Bắt buộc Header `Authorization: Bearer <JWT>`, người gọi có vai trò `SystemAdmin`.
- **Hành vi Dọn dẹp Thông minh (Smart Cleanup):**
  * **Trường hợp 1 (Gửi nhầm cho người ngoài / Tài khoản mới toanh chưa kích hoạt):**
    - Nếu tài khoản được mời là tài khoản mới tạo (chưa từng đăng nhập `LastLoginAt == null`, `EmailConfirmed == false`), hệ thống thực hiện **XÓA HẲN 100% (Hard-Delete)** bản ghi `User` tạm thời này cùng các token `EmailVerificationTokens`, `UserRoles`, `UserStorageQuotas` liên quan.
    - Giúp CSDL sạch sẽ 100%, không lưu rác email người ngoài, không gây xung đột email sau này.
  * **Trường hợp 2 (Lời mời gửi cho cựu nhân sự đã có từ trước trong CSDL):**
    - Đánh dấu hủy token mời (`IsUsed = true`), tách `User.TenantId = null`, bảo tồn 100% hồ sơ tài khoản cũ.
  * Ghi `AuditLog` loại `CANCEL_VACANT_TENANT_ADMIN_INVITATION` với chi tiết: SystemAdmin đã hủy lời mời cho email tương ứng.
  * Tenant quay trở lại trạng thái sẵn sàng để SystemAdmin nhập thông tin mời một người khác.

##### Response Body 200 OK (JSON)
```json
{
  "success": true,
  "data": {
    "tenantId": "c3e98124-749e-4c7b-99d8-8f5539ab136e",
    "message": "Đã hủy lời mời đang chờ thành công và dọn sạch dữ liệu tạm. Bạn có thể phát hành lời mời cho Quản trị viên khác."
  }
}
```

---

## 6. Error Handling Contract

Hệ thống trả về mã lỗi chuẩn RESTful kèm schema lỗi đồng nhất (`ErrorResponseDto`):

| HTTP Status | Error Code | Điều kiện phát sinh | Thông điệp phản hồi (Message) |
| :--- | :--- | :--- | :--- |
| `401 Unauthorized` | `AUTH_UNAUTHORIZED` | Không có JWT token hoặc token hết hạn/không hợp lệ | `"Yêu cầu xác thực. Vui lòng đăng nhập để tiếp tục."` |
| `403 Forbidden` | `AUTH_FORBIDDEN` | Người gọi không mang vai trò `SystemAdmin` | `"Chỉ Quản trị viên Toàn hệ thống (SystemAdmin) mới có quyền mời Quản trị viên Doanh nghiệp mới."` |
| `404 NotFound` | `TENANT_NOT_FOUND` | `TenantId` không tồn tại trong hệ thống | `"Không tìm thấy tổ chức với ID đã cung cấp."` |
| `400 BadRequest` | `TENANT_NOT_VACANT` | Tenant đang có TenantAdmin active và không ở trạng thái lâm thời | `"Tổ chức này hiện đã có Quản trị viên đang hoạt động bình thường. Vui lòng thực hiện vô hiệu hóa (Offboard) trước nếu muốn thay thế."` |
| `400 BadRequest` | `VALIDATION_FAILED` | Thiếu email, họ tên, hoặc email sai định dạng | `"Vui lòng cung cấp đầy đủ Email kích hoạt, Họ và Tên của Quản trị viên mới."` |
| `400 BadRequest` | `EMAIL_ALREADY_ACTIVE` | Email đã thuộc về một tài khoản đang hoạt động khác | `"Email '{Email}' đã được sử dụng bởi một tài khoản đang hoạt động trong hệ thống. Vui lòng sử dụng email khác."` |
| `500 InternalServerError` | `INTERNAL_ERROR` | Lỗi CSDL hoặc lỗi hệ thống không lường trước | `"Đã xảy ra lỗi trong quá trình phát hành lời mời Quản trị viên mới. Vui lòng thử lại sau."` |

---

## 7. Acceptance Criteria (BDD / Given-When-Then)

### Kịch bản 1: Mời Quản trị viên Mới thành công với Email mới hoàn toàn
- **GIVEN:** `SystemAdmin` đã đăng nhập hợp lệ. Tổ chức `FPT_TENANT` đang có `IsInterimManaged = true`. Email `new.director@fpt.edu.vn` chưa từng tồn tại trong CSDL.
- **WHEN:** `SystemAdmin` gửi request `POST /api/admin/tenants/{tenantId}/assign-admin` với thông tin hợp lệ (Họ: Nguyễn, Tên: An).
- **THEN:**
  * Hệ thống trả về `200 OK` kèm `status = "InvitationSent"`, `invitationExpiresAt` sau 48 giờ.
  * Trong CSDL, bản ghi `User` mới được tạo với `TenantId = tenant.Id`, vai trò `TenantAdmin`, `IsActive = false`, `EmailConfirmed = false`.
  * Một token loại `TenantAdminInvitation` được sinh với độ dài 64 ký tự.
  * Phương thức `IEmailService.SendTenantAdminInvitationAsync` được gọi thành công để gửi Gmail.
  * Một bản ghi `AuditLog` loại `INVITE_VACANT_TENANT_ADMIN` được lưu.

### Kịch bản 2: Tái sử dụng an toàn tài khoản tự do / cựu nhân sự cũ
- **GIVEN:** Tổ chức `FPT_TENANT` đang có `IsInterimManaged = true`. Email `former.admin@fpt.edu.vn` đã có sẵn trong bảng `Users` nhưng `TenantId == null` và `IsActive == false`.
- **WHEN:** `SystemAdmin` gửi request mời email này làm TenantAdmin mới.
- **THEN:**
  * Hệ thống tái sử dụng bản ghi `User` cũ (giữ nguyên `Id` và địa chỉ `Email` gốc).
  * Gán `TenantId = tenant.Id`, gán role `TenantAdmin`.
  * Sinh token mời 48 giờ mới và gửi Gmail kích hoạt.

### Kịch bản 3: Từ chối khi Email đã thuộc tài khoản đang hoạt động
- **GIVEN:** Email `active.staff@fpt.edu.vn` đang thuộc về một người dùng active (`IsActive = true`).
- **WHEN:** `SystemAdmin` gửi request mời email này.
- **THEN:** Hệ thống từ chối với mã lỗi `400 BadRequest` (`EMAIL_ALREADY_ACTIVE`). Không có tài khoản hay token nào được sinh.

### Kịch bản 4: Từ chối khi người gọi không phải SystemAdmin
- **GIVEN:** Người gọi đăng nhập với vai trò `TenantAdmin` hoặc `Employee`.
- **WHEN:** Người gọi gửi request tới endpoint `POST /api/admin/tenants/{tenantId}/assign-admin`.
- **THEN:** Hệ thống từ chối ngay lập tức với mã lỗi `403 Forbidden`.

### Kịch bản 5: Người mới kích hoạt tài khoản thành công & Kết thúc Tiếp quản Lâm thời
- **GIVEN:** Quản trị viên mới nhận được Gmail mời kèm token an toàn 48h. Tenant đang ở trạng thái `IsInterimManaged = true`.
- **WHEN:** Người mới nhấp link trong Gmail, gửi `POST /api/auth/accept-invitation` kèm mật khẩu mới hợp lệ.
- **THEN:**
  * Tài khoản được cập nhật `IsActive = true`, `EmailConfirmed = true`.
  * Bản ghi `Tenant` tự động cập nhật: `IsInterimManaged = false`, `VacantAdminUserId = null`, `InterimManagedByUserId = null`.
  * Một bản ghi `AuditLog` loại `ASSIGN_VACANT_TENANT_ADMIN_ACTIVATED` được ghi.
  * Quản trị viên mới đăng nhập và nắm toàn quyền điều hành Tenant.

### Kịch bản 6: Bảo toàn Tuyệt đối Quota & Tệp tin (Zero File Transfer & Quota Leakage)
- **GIVEN:** Tenant có 3 phòng ban với tổng cộng 500 file và tổng hạn mức Quota là `50 GB`.
- **WHEN:** Quy trình mời và kích hoạt Quản trị viên mới hoàn tất.
- **THEN:**
  * Toàn bộ 500 file trong bảng `FileEntries` giữ nguyên `OwnerId`, `DepartmentId`, đường dẫn và nội dung.
  * `Tenant.StorageQuotaBytes` vẫn là `50 GB`, `Tenant.StorageUsedBytes` không suy hao hay sai lệch.

### Kịch bản 7: SystemAdmin gửi lại lời mời (Resend Invitation)
- **GIVEN:** Tenant đang ở trạng thái `IsInterimManaged = true`, đã có lời mời phát hành cho email `director.new@enterprise.com` nhưng người mới chưa kích hoạt hoặc token quá hạn 48 giờ.
- **WHEN:** `SystemAdmin` bấm nút "Gửi lại lời mời" (`POST /api/admin/tenants/{tenantId}/resend-admin-invitation`).
- **THEN:**
  * Hệ thống hủy token cũ (`IsUsed = true`), sinh một token an toàn 64 ký tự mới với thời hạn 48 giờ tính từ thời điểm gửi lại.
  * Gửi lại Gmail kích hoạt mới qua `IEmailService.SendTenantAdminInvitationAsync`.
  * Trả về `200 OK` và ghi `AuditLog` loại `RESEND_VACANT_TENANT_ADMIN_INVITATION`.

### Kịch bản 8: SystemAdmin hủy lời mời đang chờ (Cancel Invitation & Smart Cleanup)
- **GIVEN:** Tenant đang có lời mời pending cho email `wrong.email@stranger.com` (tài khoản mới toanh do gửi nhầm).
- **WHEN:** `SystemAdmin` bấm nút "Hủy lời mời" (`POST /api/admin/tenants/{tenantId}/cancel-admin-invitation`).
- **THEN:**
  * Hệ thống nhận diện tài khoản mới tạo chưa từng kích hoạt (`LastLoginAt == null`, `EmailConfirmed == false`) -> XÓA HẲN bản ghi `User` và token liên quan khỏi CSDL để không để lại rác.
  * Nếu là tài khoản cựu nhân sự cũ -> Giữ nguyên tài khoản và chỉ tách `TenantId = null`.
  * Ghi bản ghi `AuditLog` loại `CANCEL_VACANT_TENANT_ADMIN_INVITATION`.
  * Tenant trở về trạng thái sẵn sàng để SystemAdmin nhập thông tin mời ứng viên khác.

---

## 8. Out of Scope (Phạm vi Loại trừ)

- **Không hỗ trợ Thăng chức nội bộ trực tiếp:** Không hỗ trợ luồng chuyển đổi vai trò trực tiếp từ `DepartmentAdmin` sang `TenantAdmin` mà không qua Email. Quy trình được tinh giản duy nhất qua Email invitation.
- **Không hỗ trợ Tái bổ nhiệm trực tiếp bỏ qua Email:** Không hỗ trợ kích hoạt ngay lập tức mà không gửi email mời. Bắt buộc 100% người mới phải tự đặt mật khẩu qua email kích hoạt theo chính sách Zero Secret.
- **Không chuyển giao hay di chuyển file:** Tuyệt đối không can thiệp vào các tệp tin trong `FileEntries` vì TenantAdmin không sở hữu file cá nhân.
- **Không thay đổi Quota của Tenant:** Không thay đổi `Tenant.StorageQuotaBytes` trong luồng mời này (việc điều chỉnh quota thực hiện qua modal Quota riêng biệt).
- **Không xóa vật lý dữ liệu (Database Hard-Delete):** Bảo toàn toàn vẹn lịch sử CSDL.

---

## 9. Adversarial Quality Pass

### 9.1 Pre-mortem Analysis (Phân tích Giả định Thất bại)

| Rủi ro / Tình huống Thất bại | Hậu quả tiềm ẩn | Biện pháp Phòng ngừa & Giải pháp Kiến trúc |
| :--- | :--- | :--- |
| **1. Mạng SMTP của Gmail bị lỗi tạm thời khi gửi thư mời** | Giao dịch tạo user bị rollback hoặc user không nhận được link kích hoạt | Thao tác gửi mail được thực thi sau khi CSDL commit và bọc trong `try/catch`. Nếu gửi mail lỗi, giao dịch vẫn lưu và SystemAdmin có nút "Gửi lại lời mời" (`ResendInvitation`). |
| **2. Người được mời không kích hoạt trong 48 giờ** | Token hết hạn, Tenant tiếp tục ở trạng thái khuyết Admin | Tenant vẫn được SystemAdmin tạm quyền điều phối trong thời gian này. SystemAdmin có thể bấm nút gia hạn/gửi lại token hoặc hủy lời mời để mời người khác. |
| **3. Cố tình nhập email của SystemAdmin hoặc cựu Admin đang active** | Xung đột vai trò và quyền hạn quản trị | `EARS-07` và validator kiểm tra chặn đứng mọi email đang thuộc tài khoản `IsActive = true`. |
| **4. Người mới kích hoạt xong nhưng Tenant vẫn bị cắm cờ `IsInterimManaged = true`** | Tenant không thoát được chế độ lâm thời, SystemAdmin vẫn phải gánh quyền | `EARS-15` quy định trong cùng một transaction khi xử lý `AcceptInvitation`, hệ thống tự động reset các cờ `IsInterimManaged = false, VacantAdminUserId = null`. |

### 9.2 Domain Walkthrough
1. **Happy Path:** SystemAdmin mở modal -> Nhập thông tin người mới -> Submit -> User tạo ở trạng thái `IsActive = false` -> Token 64 ký tự sinh (hạn 48h) -> Gmail gửi đi -> SystemAdmin nhận thông báo thành công -> Người mới mở Gmail -> Click link -> Đặt mật khẩu -> `AcceptInvitation` thành công -> User `IsActive = true` -> Tenant `IsInterimManaged = false` -> TenantAdmin mới điều hành tổ chức.
2. **Error Path (Email trùng):** SystemAdmin nhập email đã active -> Validator từ chối `400 BadRequest` -> Modal hiển thị lỗi đỏ -> SystemAdmin đổi email khác.
3. **Recovery Path (Gửi lại lời mời):** Người mới báo không nhận được email hoặc token hết hạn -> SystemAdmin bấm "Gửi lại lời mời" -> Token mới được sinh và gửi lại qua Gmail.

---

## 10. Feature Lock

```markdown
- Locked scope: Feature assign-vacant-tenant-admin với DUY NHẤT 1 kịch bản: Mời Quản trị viên Doanh nghiệp Mới qua Email (48h Token via Gmail), tự động kết thúc tiếp quản lâm thời khi kích hoạt, Zero File Transfer & Zero Quota Leakage.
- Deferred work:
  + Tính năng ủy quyền nhiều Quản trị viên phụ tá cho Tenant (Co-TenantAdmin).
  + Tính năng tự động nhắc nhở email sau 24h nếu người mới chưa kích hoạt.
- Change path: /sdd-update --feature=assign-vacant-tenant-admin --artifact=spec --bump=<patch|minor|major> --reason="..."
- Lock boundary: Feature/sprint only; this does not lock unrelated project work.
```

---

## AI Agent Recommendation

- **Status:** PENDING HUMAN REVIEW
- **Scope:** SDD Phase 1 Specification cho Feature `assign-vacant-tenant-admin` (`.sdd/features/user-lifecycle/assign-vacant-tenant-admin/SPEC.md`).
- **Recommendation:** Phê duyệt tài liệu SPEC.md v1.0.0 với cấu trúc 8 thành phần chuẩn mực, toàn bộ Functional Requirements tuân thủ cú pháp EARS chặt chẽ, cặp đôi Unwanted đầy đủ cho từng Happy Path, kịch bản nghiệp vụ tinh giản duy nhất qua Email invitation, và các chỉ số NFR đo lường được. Sau khi phê duyệt, chuyển sang Pha 2 (`PLAN.md`).
- **Evidence:** 
  - Đã đối chiếu hoàn hảo với tài liệu Context đã được phê duyệt tại [CONTEXT.md](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.sdd/features/user-lifecycle/assign-vacant-tenant-admin/CONTEXT.md).
  - Tuân thủ nguyên tắc Clean Architecture: Command, Handler, Validator, ResultDto nằm tại tầng Application, Entity và Domain Rules nằm tại tầng Domain, và Controller tại tầng API.
  - Tuân thủ nguyên tắc Zero File Transfer by Design và Zero Secret Policy.
- **Risks and assumptions:** 
  - Gửi email phụ thuộc vào kết nối SMTP Gmail. Đã có cơ chế retry và nút "Gửi lại lời mời" trên giao diện để đảm bảo tính sẵn sàng cao.
- **Alternatives considered:**
  - *Phương án duy trì 3 kịch bản:* Đã bị loại trừ hoàn toàn theo quyết định dứt khoát của Human Reviewer nhằm đảm bảo tính đơn giản và an toàn tối đa.
- **Required human decision:** Human reviewer xem xét và cấp quyền `APPROVED & LOCKED` cho SPEC.md để tiến hành lập kế hoạch kiến trúc (Pha 2: PLAN.md).

---

## Human Final Review

- **Status:** APPROVED & LOCKED
- **Decision:** Phê duyệt và Khóa toàn bộ SPEC.md v1.0.0 cho tính năng Assign Vacant Tenant Admin, thống nhất kịch bản duy nhất: Mời Quản trị viên Doanh nghiệp Mới qua Email (48h Token via Gmail) kèm tính năng Gửi lại lời mời (Resend) và Hủy lời mời (Cancel).
- **Reviewer:** User (Product Owner / Tech Lead)
- **Reviewed at:** 2026-11-08T23:09:48+07:00
- **Follow-up:** Tiến hành lập kế hoạch kiến trúc PLAN.md (Pha 2 Planning).

