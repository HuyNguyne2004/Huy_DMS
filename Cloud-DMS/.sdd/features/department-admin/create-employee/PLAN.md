# PLAN: Create Employee & Personal Folder Auto-Provisioning (Tạo Nhân viên & Cấp Thư mục Cá nhân)

- **Feature Slug:** `create-employee`
- **Module:** `DepartmentAdmin`
- **Spec Version:** `1.2.0`
- **Status:** `APPROVED`
- **Spec Depth Baseline:** `DETAILED`
- **Methodology Profile:**
  - Depth: `DETAILED`
  - Risk Posture: `HIGH` (Bảo mật tài khoản, cấp phát dung lượng, xác thực vai trò, cô lập tổ chức và phòng ban, cấp phát tài nguyên lưu trữ đồng bộ).
  - Review Route: `Architecture & Security Review Mandatory`

---

## 1. Architectural Approach

Áp dụng mô hình **Clean Architecture + CQRS** qua thư viện **MediatR**:
- **Interface Layer (`CleanArchCqrs.API`):** `EmployeesController` (hoặc `DepartmentEmployeesController`) tiếp nhận HTTP `POST /api/department/{departmentId}/employees`, ánh xạ sang `CreateEmployeeCommand`.
- **Application Layer (`CleanArchCqrs.Application`):**
  - `CreateEmployeeCommand`: Record chứa thông tin nhân viên, `DepartmentId`, `Email`, `FirstName`, `LastName`, `PhoneNumber`, `Password` (tùy chọn), và `StorageQuotaBytes`.
  - `CreateEmployeeCommandValidator`: Sử dụng FluentValidation để kiểm tra ràng buộc schema.
  - `CreateEmployeeCommandHandler`: Điều phối transaction nghiệp vụ:
    1. Xác thực tính hợp lệ của Phòng ban (`IsActive`, quyền của người gọi: DepartmentAdmin cùng phòng ban hoặc TenantAdmin cùng tổ chức).
    2. Kiểm tra email chưa tồn tại trong hệ thống.
    3. Kiểm tra trần hạn mức quota của phòng ban.
    4. Khởi tạo thực thể `User`, gán vai trò `Employee`, gán `DepartmentId`.
    5. **Folder Auto-Provisioning (EARS-01A):**
       - Lấy thông tin Tenant và `StorageProvider` gắn với Tenant.
       - Tìm bản ghi `Folder` của phòng ban (`deptFolder`) trong CSDL.
       - Sử dụng `IStorageServiceFactory` lấy instance `IStorageService` của Google Drive.
       - Nếu `deptFolder.CloudFolderId` chưa có (phòng ban cũ): Tự động tạo thư mục phòng ban trên Drive trước (`CreateFolderAsync(department.Name, tenantFolder.CloudFolderId)`).
       - Gọi `IStorageService.CreateFolderAsync(employee.FullName, deptFolder.CloudFolderId)` tạo thư mục cá nhân trên Google Drive.
       - Lưu bản ghi `Folder` cá nhân (`OwnerId = employee.Id`, `DepartmentId = department.Id`, `ParentFolderId = deptFolder.Id`, `CloudFolderId`) vào CSDL.
    6. Khởi tạo `UserStorageQuota` cho nhân viên.
    7. Nếu là thư mời: sinh `EmailVerificationToken` 48 giờ và gửi email qua `IEmailService`.
    8. Ghi `AuditLog` và hoàn tất giao dịch.
- **Domain Layer (`CleanArchCqrs.Domain`):** Thực thể `Folder` (có `OwnerId` và `CloudFolderId`), `User`, `Department`, `UserStorageQuota`.
- **Infrastructure Layer (`CleanArchCqrs.Infrastructure`):**
  - Storage: `GoogleDriveStorageService` thực thi `CreateFolderAsync`.
  - Persistence: EF Core (`IApplicationDbContext`).

---

## 2. REQ-to-Component Mapping

| Requirement | Component | Layer | File Path | Trách nhiệm |
| :--- | :--- | :--- | :--- | :--- |
| **EARS-01** | `CreateEmployeeCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/CreateEmployee/CreateEmployeeCommandHandler.cs` | Tạo thực thể User, gán role Employee, gán DepartmentId, tạo UserStorageQuota, ghi AuditLog. |
| **EARS-01A** | `CreateEmployeeCommandHandler`, `Folder`, `GoogleDriveStorageService` | Application & Domain & Infra | `CreateEmployeeCommandHandler.cs`, `Folder.cs`, `GoogleDriveStorageService.cs` | Tự động tạo thư mục cá nhân cho nhân viên trong CSDL và trên Google Drive nằm trong thư mục của phòng ban (`parentFolderId = deptFolder.CloudFolderId`), lưu lại `CloudFolderId`. |
| **EARS-02** | `CreateEmployeeCommandValidator` | Application | `src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/CreateEmployee/CreateEmployeeCommandValidator.cs` | Xác thực dữ liệu đầu vào bằng FluentValidation (DepartmentId, Email RFC, Họ tên, Quota >= 0). |
| **EARS-03..04** | `CreateEmployeeCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/CreateEmployee/CreateEmployeeCommandHandler.cs` | Xử lý linh hoạt 2 luồng: Email Invitation (mật khẩu trống -> token 48h) hoặc tạo trực tiếp (có truyền mật khẩu). |
| **EARS-05..11** | `CreateEmployeeCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/CreateEmployee/CreateEmployeeCommandHandler.cs` | Kiểm tra phòng ban hợp lệ, kiểm tra quyền cô lập (Trưởng phòng cùng phòng, TenantAdmin cùng tổ chức), kiểm tra trần quota khả dụng của phòng ban. |
| **EARS-12** | `CreateEmployeeCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/CreateEmployee/CreateEmployeeCommandHandler.cs` | Bọc try-catch khi gửi email, không để lỗi SMTP làm rollback giao dịch tạo tài khoản. |

---

## 3. Data Flow

```text
DepartmentAdmin / TenantAdmin (Client)
  │
  ▼ [POST /api/department/{departmentId}/employees]
EmployeesController
  │
  ▼ Send(CreateEmployeeCommand)
MediatR Pipeline ──► ValidationBehavior (CreateEmployeeCommandValidator)
  │
  ▼
CreateEmployeeCommandHandler
  ├── 1. Kiểm tra Quyền & Phòng ban (IsActive, đúng phòng ban quản lý)
  ├── 2. Kiểm tra Email duy nhất & Quota phòng ban khả dụng
  ├── 3. Tạo User entity (IsActive = true/false tùy luồng mật khẩu)
  ├── 4. [FOLDER PROVISIONING]:
  │      ├── Nạp Tenant & StorageProvider của phòng ban
  │      ├── Tìm Folder của phòng ban (deptFolder)
  │      ├── Gọi IStorageService.CreateFolderAsync(employee.FullName, deptFolder.CloudFolderId)
  │      │     └── Google Drive API tạo folder cá nhân -> Trả về employeeCloudFolderId
  │      └── Lưu Folder cá nhân vào CSDL (OwnerId = employee.Id, ParentFolderId = deptFolder.Id, CloudFolderId = employeeCloudFolderId)
  ├── 5. Tạo UserStorageQuota cho nhân viên
  ├── 6. Xử lý Token & Email mời (nếu là Invitation)
  ├── 7. Ghi AuditLog
  └── 8. Commit Database Transaction & trả về Result<UserDto>.Success
```

---

## 4. State-Change Classification

- **Persistence Mutation:**
  - Thêm mới 1 bản ghi `User` (`Role = Employee`).
  - Thêm mới 1 bản ghi `UserRole`.
  - Thêm mới 1 bản ghi `UserStorageQuota`.
  - Thêm mới 1 bản ghi `Folder` cá nhân cho nhân viên (`OwnerId = employee.Id`, `CloudFolderId`).
  - Thêm mới 1 bản ghi `EmailVerificationToken` (nếu không truyền mật khẩu).
  - Thêm mới 1 bản ghi `AuditLog`.
- **External Side Effect:**
  - Gọi Google Drive API tạo thư mục con cá nhân cho nhân viên nằm trong thư mục của phòng ban.
  - Gửi email SMTP chứa liên kết kích hoạt tài khoản (nếu là luồng mời).
- **Fault-Tolerance:** Nếu Google Drive gặp sự cố mạng, log warning và vẫn bảo toàn bản ghi người dùng trong CSDL (`CloudFolderId = null`).

---

## 5. Consistency Map

| Requirement | Plan Component | File Path | Verification Command | Post-code Review Trigger |
| :--- | :--- | :--- | :--- | :--- |
| `EARS-01A` | Folder Provisioning Logic | `CreateEmployeeCommandHandler.cs` | `dotnet test` hoặc gọi API tạo Employee | Thư mục cá nhân của nhân viên xuất hiện trong thư mục phòng ban trên Google Drive |
| `EARS-02` | Command Validator | `CreateEmployeeCommandValidator.cs` | `dotnet build src/CleanArchCqrs.Application` | Kiểm tra Validator rules |
| `EARS-01`, `EARS-05..11` | Command Handler Logic | `CreateEmployeeCommandHandler.cs` | `dotnet build src/CleanArchCqrs.Application` | Kiểm tra Isolation & Quota limits |

---

## 6. Risks & Mitigations

### Risk 1: Trùng tên nhân viên trong cùng một phòng ban
- **Mô tả:** Nếu phòng ban có 2 nhân viên cùng tên "Nguyễn Văn A", việc tạo thư mục trùng tên trên Google Drive có thể gây nhầm lẫn khi người dùng nhìn vào Drive.
- **Mitigation:** Google Drive quản lý theo `folder.Id` nên không lỗi file, nhưng trên CSDL có chỉ mục duy nhất `(TenantId, ParentFolderId, Name)`. Do đó, nếu trùng tên trong cùng phòng ban, hệ thống tự động thêm hậu tố email: `"{user.FullName} ({user.Email})"`.

### Risk 2: Thao tác Google Drive bị treo hoặc quá hạn (Timeout)
- **Mô tả:** Quá trình tạo tài khoản nhân viên bị block quá lâu do chờ phản hồi từ Google API.
- **Mitigation:** Sử dụng `CancellationToken` với timeout hợp lý (5–10s) cho lệnh gọi Cloud Storage; không làm gián đoạn transaction CSDL chính nếu API timeout.

---

## 7. Questions for Human Reviewer

### Q1: Hành vi khi trùng tên nhân viên trong cùng một phòng ban
- **Điều chưa rõ:** Khi 2 nhân viên cùng tên "Nguyễn Văn A" trong cùng 1 phòng ban, chỉ mục Unique Index trên bảng `Folders` sẽ báo lỗi trùng `(TenantId, ParentFolderId, Name)`.
- **Assumption:** Nếu tên folder đã tồn tại trong cùng phòng ban, hệ thống tự động dùng định dạng `"{FullName} ({Email})"` để tránh trùng lặp.
- **Câu hỏi cụ thể:** Bạn có đồng ý với cơ chế tự động phân biệt bằng Email khi trùng tên này không? (Khuyến nghị: Đồng ý).

---

## 8. AI Recommendation và Human Final Review

### AI Recommendation
- **Status:** `PENDING HUMAN REVIEW`
- **Đề xuất:** Phê duyệt bản kế hoạch kiến trúc PLAN.md v1.2.0 cho feature `create-employee` (tích hợp tự động cấp phát thư mục làm việc cá nhân cho nhân viên trên cả CSDL và Google Drive).

### Human Final Review
- **Status:** `APPROVED`
- **Reviewer:** Authorized Human Reviewer
- **Decision:** APPROVED — Duyệt kế hoạch kiến trúc create-employee v1.2.0 để tiến hành phân rã Tasks.
- **Reviewed At:** 2026-10-22T08:22:54+07:00
- **Notes / Adjustments:** Đồng ý phương án tự động cấp phát thư mục cá nhân cho nhân viên, tự bù thư mục phòng ban và xử lý phân biệt Email khi trùng tên.
