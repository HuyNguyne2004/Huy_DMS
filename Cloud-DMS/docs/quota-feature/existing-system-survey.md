# Khảo sát hệ thống Cloud Document hiện có (quota feature)

Phạm vi: code thực tế tại `src/CleanArchCqrs.*` trên branch `feature/request-storage-quota`.
Lưu ý: `ARCHITECTURE.md` gốc không chứa tên `CloudDms` (đã kiểm tra: 0 kết quả). File này mô tả kiến trúc
chung 4 tầng (API / Application / Domain / Infrastructure) và khớp với code `CleanArchCqrs`. Brief cho rằng nó mô tả
nhánh khác là **không đúng với file hiện tại**. Mọi mục dưới đây đã được kiểm bằng Grep/Read trên code.

Nhãn: **[Đã kiểm chứng]** = đã đọc code và xác nhận; **[Cần xác nhận]** = suy luận hoặc chưa đọc hết.

## 1. Entity liên quan account và phân cấp (`src/CleanArchCqrs.Domain/Entities/`)

| Entity (file) | Trường liên quan [Đã kiểm chứng] |
|---|---|
| `User.cs` | `TenantId` (Guid?), `DepartmentId` (Guid?), `Email`, `IsActive`, `EmailConfirmed`, `ProvisioningState`, `AuthorizationVersion`, `UserRoles`, `Department`, `Tenant`. **Không có** `CreatedByUserId`, `ParentId`, `Role`, `Level` (sẽ thêm ở T-04). |
| `Tenant.cs` | `Code`, `StorageQuotaBytes` (mặc định 10 GB), `StorageUsedBytes`, `IsActive`, `StorageProviderId`, `Departments`, `Users`. |
| `Department.cs` | `TenantId`, `Code`, `IsActive`, `QuotaBytes`, `UsedBytes` (có check không âm), alias `StorageQuotaBytes` / `StorageUsedBytes`, `Users`, `UserStorageQuotas`. |
| `Role.cs` | `TenantId` (Guid?), `Name` (chuỗi), `Description`, `UserRoles`, `RolePermissions`. |
| `UserRole.cs` | `UserId`, `RoleId` (liên kết nhiều-nhiều User–Role). |
| `UserStorageQuota.cs` | `UserId`, `DepartmentId` (Guid?), `QuotaBytes`, `UsedBytes` (có check không âm), `User`, `Department`. |
| `QuotaReservation.cs` | **Đã có sẵn** entity này: `IdempotencyKey`, `UserId`, `DepartmentId`, `TenantId`, `SizeBytes`, `StorageKey`, `State` (`QuotaReservationState`). Xem mục 4. |
| `StorageProvider.cs` | `StagingUsedBytes` và các trường provider. |

Cấu hình EF: `src/CleanArchCqrs.Infrastructure/Persistence/Configurations/UserStorageQuotaConfiguration.cs` có check
constraint `QuotaBytes >= 0`, `UsedBytes >= 0`, `UsedBytes <= QuotaBytes`, và quan hệ `User`/`Department` dùng `Restrict`.

Vai trò (seed trong `src/CleanArchCqrs.Infrastructure/Persistence/DbInitializer.cs`) [Đã kiểm chứng]:
`SystemAdmin`, `TenantAdmin`, `DepartmentAdmin`, `Manager`, `Employee`.
Brief ghi 4 vai trò; code có **5**, thêm `Manager`. Cần quyết định `Manager` có nằm trong 4 cấp của plan hay không.

Vai trò được kiểm tra bằng chuỗi (string) trong handler, ví dụ `_currentUserService.Role == "SystemAdmin"`,
`callerRole == "TenantAdmin"`, `r.Name == "DepartmentAdmin"` [Đã kiểm chứng].

## 2. Luồng tạo account cấp dưới hiện có

| Vai trò tạo | Command / Handler (file) | Việc làm [Đã kiểm chứng] |
|---|---|---|
| SystemAdmin → TenantAdmin | `Features/SystemAdmin/Commands/CreateUser/CreateUserCommandHandler.cs` | Tạo `User`, gán role `TenantAdmin`, tạo `UserStorageQuota` với quota 0 (dòng ~176–185), lưu token mời, gửi `SendTenantAdminInvitationAsync` trong `try/catch` rỗng (dòng ~206). |
| TenantAdmin → DepartmentAdmin | `Features/TenantAdmin/Commands/CreateDepartmentAdmin/CreateDepartmentAdminCommand.cs` + `...CommandHandler.cs` | Kiểm tra email trùng, tenant, phòng ban (tùy chọn). Tính quota khả dụng: nếu có phòng thì theo `department.StorageQuotaBytes`; nếu không có phòng (self-setup) thì theo `tenant.StorageQuotaBytes - (tổng Department.QuotaBytes + quota treo của admin)`. Tạo `User` (IsActive=false), gán `DepartmentAdmin`, tạo `UserStorageQuota` (quota cá nhân ban đầu), `EmailVerificationToken` loại `DepartmentAdminInvitation` (48 giờ), `AuditLog` action `InviteDepartmentAdminWithQuota`, `SaveChangesAsync`, rồi gửi email trong `try/catch` rỗng. |
| DepartmentAdmin → Employee | `Features/DepartmentAdmin/Commands/CreateEmployee/CreateEmployeeCommandHandler.cs` | Kiểm tra quyền theo `callerRole` (TenantAdmin / SystemAdmin), kiểm tra quota phòng còn trống (`department.StorageQuotaBytes - tổng UserStorageQuotas của phòng`), tạo `UserStorageQuota` (dòng ~145), `SaveChangesAsync`, gửi `SendUserActivationEmailAsync` trong `try/catch` rỗng. |
| Kích hoạt tài khoản | `Application/Users/Commands/AcceptInvitation/AcceptInvitationCommand.cs` (handler `AcceptInvitationCommandHandler`, dòng ~40) | Brief ghi đường dẫn `Features/`, nhưng file thực nằm ở `Application/Users/Commands/`. |
| Cấp quota | `Features/TenantAdmin/Commands/AllocateDepartmentStorageQuota/AllocateDepartmentStorageQuotaCommand.cs` (handler cùng file); `Features/DepartmentAdmin/Commands/AllocateUserStorageQuota/AllocateUserStorageQuotaCommandHandler.cs`; `Features/SystemAdmin/Commands/AllocateTenantStorageQuota/AllocateTenantStorageQuotaCommand.cs` | Đã có luồng cấp quota ở ba cấp. |

Controller tương ứng: `src/CleanArchCqrs.API/Controllers/Tenant/DepartmentAdminsController.cs` (`POST`, policy `user.create`),
`src/CleanArchCqrs.API/Controllers/Admin/UsersController.cs`, `src/CleanArchCqrs.API/Controllers/AuthController.cs`,
`src/CleanArchCqrs.API/Controllers/Department/DepartmentEmployeesController.cs` (policy `user.create`).

## 3. Email, scheduler, phân quyền

**Email** [Đã kiểm chứng]
- Interface: `src/CleanArchCqrs.Application/Common/Interfaces/IEmailService.cs` có 3 method:
  `SendTenantAdminInvitationAsync`, `SendDepartmentAdminInvitationAsync`, `SendUserActivationEmailAsync`.
- Implementation: `src/CleanArchCqrs.Infrastructure/Services/EmailService.cs` (dùng `IConfiguration` và `ILogger`).
  Template HTML **nằm inline** trong code (chuỗi `$@"..."`), không có file template riêng.
  Link đi tới `EmailSettings:FrontendBaseUrl` và trang `/accept-invitation?token=...`.
- Gửi qua `SendEmailInternalAsync` bằng `MailKit.Net.Smtp.SmtpClient` và `MimeKit`.
- Chưa có template cho thông báo quota (đã dùng 90%/100% hoặc cấp quota). Đây là phần phải thêm mới.

**Scheduler / background job** [Đã kiểm chứng]
- Không có Quartz, Hangfire, hay thư viện lập lịch bên thứ ba trong code.
- Có các `BackgroundService` đăng ký qua `AddHostedService` trong
  `src/CleanArchCqrs.Infrastructure/DependencyInjection/DependencyInjection.cs`:
  `AuthorizationOutboxWorker`, `DocumentIndexWorker`, `DocumentReconciliationWorker`, `MultipartUploadRecoveryWorker`
  (thư mục `src/CleanArchCqrs.Infrastructure/Workers/`).
- [Cần xác nhận] Một số worker có thể được đăng ký có điều kiện (có khối `if`); chưa đọc kỹ từng điều kiện.

**Phân quyền** [Đã kiểm chứng]
- Có policy-based authorization: `[Authorize(Policy = "...")]` với các policy `user.create`, `user.read`, `user.manage`,
  `storage.manage`, `department.read`, `department.manage`, `file.read`.
- Không có `[Authorize(Roles = ...)]` trong code (đã Grep).
- Provider tùy chỉnh: `src/CleanArchCqrs.API/Authorization/PermissionPolicyProvider.cs`. Với policy không đăng ký sẵn,
  nó cho qua nếu user là `SystemAdmin` (role hoặc claim) hoặc có claim `permission` khớp tên policy.
- Kiểm tra theo phạm vi dữ liệu nằm trong handler / service: `Application/Common/Authorization/AccessPolicyEvaluator.cs`
  (hằng số `SystemAdminRole`, `TenantAdminRole`), `AuthorizationService.cs`, và so sánh chuỗi role trong handler.
- Có `AuthorizationScope`, `AuthorizationOperation`, `IAuthorizationMutationCoordinator` và outbox quyền (`AuthorizationOutboxWorker`).
  Đây là cơ chế đang được dùng để đồng bộ thay đổi quyền.

## 4. Điểm tích hợp (code mới nối vào code cũ)

1. **`CreateDepartmentAdminCommandHandler`** (Bước 4 và 8): đây là nơi cấp quota ban đầu cho DepartmentAdmin
   (theo T-10). Quota treo đang lưu trong `UserStorageQuota` với `DepartmentId = null` (ví dụ ở chế độ self-setup).
   Yêu cầu quota mới nên thay thế hoặc bổ sung bước này, không tạo một luồng song song.
2. **`CreateUserCommandHandler`** (SystemAdmin → TenantAdmin): đang tạo `UserStorageQuota` với 0. Điểm này cần xác định
   có phải nơi áp dụng quota cho TenantAdmin hay không.
3. **`CreateEmployeeCommandHandler`**: đã kiểm tra quota còn trống của phòng trước khi cấp. Đây là điểm cần nối
   với luồng request/approval nếu quota vượt ngưỡng.
4. **`AcceptInvitationCommandHandler`**: lúc kích hoạt tài khoản, cần đảm bảo quota đã được gán (không bị mất).
5. **`EmailService` / `IEmailService`**: thêm method và template cho thông báo quota (request, approve, cảnh báo 90%/100%).
6. **`DependencyInjection.cs`**: nếu cần job định kỳ (ví dụ đối soát dung lượng), thêm `BackgroundService` tại đây.
   Không cần thư viện scheduler mới cho phần này.
7. **`PermissionPolicyProvider` và policy `user.create` / `storage.manage`**: quyền duyệt request quota nên dùng policy có sẵn
   hoặc thêm policy mới theo cùng mẫu.
8. **Thực thi quota khi upload**: `Features/Files/Commands/UploadFile/UploadFileCommandHandler.cs` và
   `UploadQuota.cs`, `Features/Files/Commands/BeginMultipartUpload/MultipartUploadService.cs` và
   `Infrastructure/Persistence/MySqlQuotaReleaseWriter.cs` (`IQuotaReleaseWriter`) có tham chiếu tới `UserStorageQuotas`
   (đã xác nhận bằng Grep, chưa đọc logic chi tiết) [Cần xác nhận].

## 5. Điểm trùng lặp (plan mới định làm nhưng đã có sẵn)

| Phần plan định làm | Đã có sẵn | Ghi chú |
|---|---|---|
| Trường quota và đã dùng cho tenant / phòng / user | `Tenant.StorageQuotaBytes/StorageUsedBytes`, `Department.QuotaBytes/UsedBytes`, `UserStorageQuota.QuotaBytes/UsedBytes` | Không thêm field trùng. |
| Liên kết User–Role | `UserRole` và `Role` | Không thêm bảng account/role mới cho việc này. |
| Đối tượng giữ chỗ quota (reservation) | `QuotaReservation` (`IdempotencyKey`, `SizeBytes`, `State`, `StorageKey`) và `QuotaReservationState` | **Trùng ý tưởng.** Nên tái sử dụng hoặc chứng minh vì sao cần khác, trước khi thêm entity mới. |
| Dung lượng toàn provider | `GetProviderQuotaAsync` ở `GoogleDriveStorageService` và `OneDriveStorageService`; `StorageProvider.StagingUsedBytes` | Đã có số liệu ở mức provider. |
| Ghi log thay đổi | `AuditLog` (có `Action`, `Details`, `TenantId`) | Dùng cho audit luồng quota. |
| Gửi email mời | `IEmailService` + `EmailService` | Chỉ cần thêm template mới. |
| Worker nền | `BackgroundService` đã có | Không cần Quartz/Hangfire. |
| Kiểm tra quyền theo role | Policy + `AccessPolicyEvaluator` + so sánh chuỗi | Không cần hệ thống policy mới. |

## 6. Mâu thuẫn và điểm cần xác nhận

- **`ARCHITECTURE.md` gốc**: brief nói mô tả `CloudDms.*`, nhưng file không có tên đó (0 kết quả). Nội dung khớp với `CleanArchCqrs`.
- **Số vai trò**: brief ghi 4 (`SystemAdmin`, `TenantAdmin`, `DepartmentAdmin`, `Employee`); code seed 5, có thêm `Manager`.
- **Thư mục build**: `src/*/csproj` khai báo `net8.0`, nhưng có thư mục `obj/Debug/net10.0` trong repo cục bộ.
  Đây có thể là artifact cũ. Không ảnh hưởng khảo sát nhưng nên kiểm tra khi build.
- **Đường dẫn `AcceptInvitation`**: nằm ở `Application/Users/`, không ở `Application/Features/`.
- **Email lỗi bị nuốt**: cả ba luồng tạo account đều bắt `catch` rỗng. Quota request nên có cơ chế thông báo khác nếu gửi mail lỗi.
- **Chưa đọc hết**: `UploadFileCommandHandler`, `MySqlQuotaReleaseWriter`, `AuthorizationService` và điều kiện đăng ký worker chỉ đọc một phần. Các mục này đánh dấu [Cần xác nhận].
