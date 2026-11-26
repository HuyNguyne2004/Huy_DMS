# PLAN: Create Department Admin (Bổ nhiệm Trưởng phòng Ban)

- **Feature Slug:** `create-department-admin`
- **Module:** `TenantAdmin`
- **Spec Version:** `1.3.0`
- **Status:** `APPROVED`
- **Spec Depth Baseline:** `DETAILED`
- **Methodology Profile:**
  - Depth: `DETAILED`
  - Risk Posture: `HIGH` (Bảo mật tài khoản, quản lý quota tạm thời, phân quyền lãnh đạo phòng ban, cấp phát tài nguyên đa tầng).
  - Review Route: `Architecture & Security Review Mandatory`

---

## 1. Architectural Approach

Áp dụng mô hình **Clean Architecture + CQRS** qua thư viện **MediatR**:
- **Interface Layer (`CleanArchCqrs.API`):** `DepartmentAdminsController` tiếp nhận HTTP Request từ client, trích xuất `tenantId` từ route và ánh xạ payload sang `CreateDepartmentAdminCommand`. Không chứa business logic và không truy cập DB trực tiếp.
- **Application Layer (`CleanArchCqrs.Application`):**
  - `CreateDepartmentAdminCommand`: Immutable record định nghĩa dữ liệu đầu vào, không có trường `Password`.
  - `CreateDepartmentAdminCommandValidator`: Sử dụng FluentValidation để kiểm tra ràng buộc dữ liệu.
  - `CreateDepartmentAdminCommandHandler`: Điều phối toàn bộ logic nghiệp vụ:
    1. Kiểm tra email active / giải phóng email của tài khoản xóa mềm (`IsActive = false`).
    2. Xác thực Tenant/Department và kiểm tra quota khả dụng.
    3. **Folder Auto-Provisioning (EARS-03A):**
       - Nếu `DepartmentId` có giá trị: Tìm `Folder` của phòng ban trong CSDL. Sử dụng `IStorageServiceFactory` lấy `IStorageService` của Provider gán cho Tenant.
       - Gọi `IStorageService.CreateFolderAsync(user.FullName, deptFolder.CloudFolderId)` tạo thư mục cá nhân trên Google Drive.
       - Lưu bản ghi `Folder` cá nhân cho Trưởng phòng (`OwnerId = user.Id`, `DepartmentId = department.Id`, `ParentFolderId = deptFolder.Id`, `CloudFolderId`) vào CSDL.
       - Nếu `DepartmentId = null` (Self-Setup): Việc tạo thư mục phòng ban và thư mục cá nhân sẽ được điều phối tự động trong `SetupDepartmentCommandHandler` khi Trưởng phòng hoàn tất khởi tạo phòng ban.
    4. Khởi tạo User `IsActive = false`, sinh `EmailVerificationToken` 48 giờ, ghi AuditLog, và gửi email qua `IEmailService`.
- **Domain Layer (`CleanArchCqrs.Domain`):** Thực thể `Folder` (bổ sung `OwnerId` và `CloudFolderId`), `User`, `Tenant`, `Department`, `UserStorageQuota`.
- **Infrastructure Layer (`CleanArchCqrs.Infrastructure`):**
  - Storage: `GoogleDriveStorageService` thực thi `CreateFolderAsync`.
  - Persistence: EF Core (`IApplicationDbContext`).

---

## 2. REQ-to-Component Mapping

| Requirement | Component | Layer | File Path | Trách nhiệm |
| :--- | :--- | :--- | :--- | :--- |
| **EARS-01** | `CreateDepartmentAdminCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/CreateDepartmentAdmin/CreateDepartmentAdminCommandHandler.cs` | Khởi tạo User với `IsActive = false`, sinh mật khẩu ngẫu nhiên tạm thời (GUID băm BCrypt), gán role `DepartmentAdmin`, tạo `UserStorageQuota`, sinh `EmailVerificationToken` 48 giờ, gửi email mời qua `IEmailService`, ghi `AuditLog`. |
| **EARS-01A** | `CreateDepartmentAdminCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/CreateDepartmentAdmin/CreateDepartmentAdminCommandHandler.cs` | Kiểm tra tài khoản cũ có `IsActive = false`, đổi tên email cũ sang `{email}__deleted_{timestamp}` để giải phóng Unique Index, cho phép tạo mới tài khoản với email gốc mà không báo lỗi. |
| **EARS-02** | `CreateDepartmentAdminCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/CreateDepartmentAdmin/CreateDepartmentAdminCommandHandler.cs` | Liên kết Trưởng phòng với phòng ban chỉ định nếu `DepartmentId` có giá trị hợp lệ. |
| **EARS-03** | `CreateDepartmentAdminCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/CreateDepartmentAdmin/CreateDepartmentAdminCommandHandler.cs` | Hỗ trợ mô hình Self-Setup khi `DepartmentId = null`, cấp trước quota vào `UserStorageQuota` lấy từ dung lượng khả dụng của Tenant. |
| **EARS-03A** | `CreateDepartmentAdminCommandHandler`, `Folder`, `GoogleDriveStorageService` | Application & Domain & Infra | `CreateDepartmentAdminCommandHandler.cs`, `Folder.cs`, `GoogleDriveStorageService.cs` | Tự động tạo thư mục cá nhân cho Trưởng phòng trong CSDL và trên Google Drive nằm trong thư mục của phòng ban (`parentFolderId = deptFolder.CloudFolderId`). |
| **EARS-04** | `CreateDepartmentAdminCommand`, `DepartmentAdminsController`, `CreateDepartmentAdminCommandValidator` | Application & Interface | `CreateDepartmentAdminCommand.cs`, `DepartmentAdminsController.cs`, `CreateDepartmentAdminCommandValidator.cs` | Bãi bỏ hoàn toàn trường `Password` trong Command, Request DTO và Validator; bắt buộc trải qua luồng xác thực email. |
| **EARS-05** | `CreateDepartmentAdminCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/CreateDepartmentAdmin/CreateDepartmentAdminCommandHandler.cs` | Từ chối tạo tài khoản nếu email đã tồn tại và đang ở trạng thái hoạt động (`IsActive = true`). |
| **EARS-06..10** | `CreateDepartmentAdminCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/CreateDepartmentAdmin/CreateDepartmentAdminCommandHandler.cs` | Kiểm tra tính hợp lệ của Tenant, Department, kiểm tra phòng ban chưa có Trưởng phòng (1:1), kiểm tra trần Quota của Department và Tenant. |

---

## 3. Data Flow

```text
TenantAdmin (Client)
  │
  ▼ [POST /api/tenant/{id}/department-admins] (Payload không có Password)
DepartmentAdminsController
  │
  ▼ Send(CreateDepartmentAdminCommand)
MediatR Pipeline ──► ValidationBehavior (CreateDepartmentAdminCommandValidator)
  │
  ▼
CreateDepartmentAdminCommandHandler
  ├─► Check Email (Active vs Soft-deleted) ──► Đổi tên email cũ nếu IsActive = false
  ├─► Validate Tenant & Department
  ├─► Check Quota Limits & Existing DeptAdmin (1:1)
  ├─► [FOLDER PROVISIONING]:
  │     └── Nếu DepartmentId hợp lệ:
  │           ├── Tìm folder phòng ban (deptFolder)
  │           ├── Gọi IStorageService.CreateFolderAsync(user.FullName, deptFolder.CloudFolderId)
  │           └── Lưu Folder cá nhân Trưởng phòng vào CSDL (OwnerId = user.Id, CloudFolderId)
  ├─► Generate Temp Random Password & Hash (BCrypt)
  ├─► Create User (IsActive = false, EmailConfirmed = false)
  ├─► Add Role (DepartmentAdmin) & UserStorageQuota
  ├─► Generate EmailVerificationToken (48h)
  ├─► SaveChangesAsync (DB Transaction)
  ├─► Send Email Invitation via IEmailService (Catch SMTP exceptions)
  │
  ▼
Result<UserDto> (Status: 200 OK)
```

---

## 4. State-Change Classification

- **Persistence Mutation:**
  - Cập nhật trường `Email` của bản ghi `User` cũ (nếu tài khoản cũ bị xóa mềm) sang `{email}__deleted_{timestamp}`.
  - Thêm mới 1 bản ghi `User` (`IsActive = false`).
  - Thêm mới 1 bản ghi `UserRole` (gán quyền DepartmentAdmin).
  - Thêm mới 1 bản ghi `UserStorageQuota` (lưu hạn mức ban đầu).
  - Thêm mới 1 bản ghi `Folder` cá nhân (nếu đã có phòng ban).
  - Thêm mới 1 bản ghi `EmailVerificationToken` (token kích hoạt 48h).
  - Thêm mới 1 bản ghi `AuditLog` (hành động mời Trưởng phòng).
- **External Side Effect:**
  - Gọi Google Drive API tạo thư mục con cá nhân cho Trưởng phòng trong thư mục phòng ban.
  - Gửi email SMTP chứa liên kết kích hoạt tài khoản.
- **Fault-Tolerance:** Nếu Google Drive gặp lỗi mạng, log cảnh báo và vẫn commit giao dịch CSDL với `CloudFolderId = null`.

---

## 5. Consistency Map

| Requirement | Plan Component | File Path | Verification Command | Post-code Review Trigger |
| :--- | :--- | :--- | :--- | :--- |
| `EARS-03A` | Folder Provisioning Logic | `CreateDepartmentAdminCommandHandler.cs` | `dotnet test` hoặc gọi API bổ nhiệm Trưởng phòng | Thư mục cá nhân của Trưởng phòng xuất hiện trong thư mục phòng ban trên Google Drive |
| `EARS-04` | Command DTO & Request DTO | `CreateDepartmentAdminCommand.cs`, `DepartmentAdminsController.cs` | `dotnet build src/CleanArchCqrs.Application` | Review API Contract |
| `EARS-01`, `EARS-01A`, `EARS-05` | Command Handler Logic | `CreateDepartmentAdminCommandHandler.cs` | `dotnet build src/CleanArchCqrs.Application` | Security & Data Integrity Review |

---

## 6. Risks & Mitigations

### Risk 1: Phòng ban chưa có thư mục gốc trên Google Drive
- **Mô tả:** Nếu phòng ban được tạo trước khi hệ thống có tính năng đồng bộ Drive, `deptFolder.CloudFolderId` có thể bị rỗng.
- **Mitigation:** Trước khi tạo folder cá nhân cho Trưởng phòng, kiểm tra nếu `deptFolder.CloudFolderId` rỗng thì gọi `CreateFolderAsync(department.Name, tenantFolder.CloudFolderId)` để bù thư mục phòng ban trước.

### Risk 2: Sự cố dịch vụ Email SMTP làm gián đoạn việc bổ nhiệm
- **Mô tả:** Nếu server SMTP gặp sự cố ngoại tuyến hoặc sai cấu hình, việc ném ngoại lệ có thể làm rollback giao dịch tạo Trưởng phòng.
- **Mitigation:** Bọc lệnh gọi `_emailService.SendDepartmentAdminInvitationAsync` trong khối `try/catch`. Ghi log cảnh báo nhưng không để ngoại lệ lan ra ngoài.

### Risk 3: Trường hợp Self-Setup (`DepartmentId = null`)
- **Mô tả:** Lúc bổ nhiệm Trưởng phòng chưa có phòng ban nên chưa thể tạo folder dưới phòng ban.
- **Mitigation:** Điều phối tạo folder cá nhân tự động trong pha `SetupDepartmentCommandHandler` khi Trưởng phòng tạo phòng ban sau khi kích hoạt.

---

## 7. Questions for Human Reviewer

### Q1: Tự động bù Thư mục Google Drive cho các phòng ban cũ
- **Điều chưa rõ:** Một số phòng ban cũ trong CSDL chưa có `CloudFolderId`.
- **Assumption:** Handler sẽ tự động phát hiện và gọi Google Drive bù thư mục cha cho phòng ban trước khi tạo thư mục con của Trưởng phòng.
- **Câu hỏi cụ thể:** Bạn có đồng ý với cơ chế tự động bù thư mục cha nếu thiếu này không? (Khuyến nghị: Có).

---

## 8. AI Recommendation và Human Final Review

### AI Recommendation
- **Status:** `PENDING HUMAN REVIEW`
- **Đề xuất:** Phê duyệt bản kế hoạch kiến trúc PLAN.md v1.3.0 cho feature `create-department-admin` (bổ sung EARS-03A tự động cấp phát thư mục cá nhân cho Trưởng phòng trên CSDL và Google Drive).

### Human Final Review
- **Status:** `APPROVED`
- **Reviewer:** Authorized Human Reviewer
- **Decision:** APPROVED — Duyệt kế hoạch v1.3.0 tự động cấp phát thư mục cho Trưởng phòng trên CSDL và Google Drive cùng cơ chế tự bù thư mục phòng ban cha nếu chưa có.
- **Reviewed At:** 2026-10-21T22:28:57+07:00
- **Notes / Adjustments:** Phê duyệt chuyển sang Pha 3 Task Decomposition.
