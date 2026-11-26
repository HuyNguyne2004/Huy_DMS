# PLAN: Create User & Tenant Auto-Provisioning (Tạo Người dùng & Khởi tạo Tổ chức)

- **Feature Slug:** `create-user`
- **Module:** `SystemAdmin`
- **Spec Version:** `1.2.0`
- **Status:** `APPROVED`
- **Spec Depth Baseline:** `DETAILED`
- **Methodology Profile:**
  - Depth: `DETAILED`
  - Risk Posture: `HIGH` (Bảo mật tài khoản, cấp phát tài nguyên đa tổ chức, đồng bộ Cloud Storage Provider).
  - Review Route: `Architecture & Security Review Mandatory`

---

## 1. Architectural Approach

Áp dụng mô hình **Clean Architecture + CQRS** qua thư viện **MediatR**:
- **Interface Layer (`CleanArchCqrs.API`):** `UsersController` (hoặc `AdminUsersController`) tiếp nhận HTTP `POST /api/admin/users`, trích xuất payload và chuyển tiếp tới `CreateUserCommand`.
- **Application Layer (`CleanArchCqrs.Application`):**
  - `CreateUserCommand`: DTO chứa thông tin người dùng, Tenant (tùy chọn), StorageProviderId và hạn mức ban đầu.
  - `CreateUserCommandValidator`: Xác thực tính hợp lệ của email, họ tên, password (hoặc invitation), và hạn mức quota.
  - `CreateUserCommandHandler`: Điều phối transaction nghiệp vụ:
    1. Kiểm tra / giải phóng email xóa mềm (`IsActive = false`).
    2. Khởi tạo `Tenant` mới (nếu có yêu cầu) kèm mã `TenantCode` duy nhất.
    3. Gán `StorageProvider` và kiểm tra dung lượng khả dụng trên Cloud.
    4. **Tenant Folder Auto-Provisioning (EARS-03A):**
       - Sử dụng `IStorageServiceFactory` lấy instance `IStorageService` của Provider được chọn.
       - Gọi `IStorageService.CreateFolderAsync(tenant.Name, provider.RootFolderId)` tạo thư mục Tenant trên Google Drive và lưu bản ghi `Folder` gốc (`ParentFolderId = null`, `OwnerId = null`, `DepartmentId = null`, `CloudFolderId`) vào CSDL.
       - Lưu ý: `TenantAdmin` chỉ quản lý quota và thành viên trong tổ chức, không thao tác lưu trữ tệp cá nhân nên **không** sinh thư mục cá nhân cho TenantAdmin.
    5. Khởi tạo thực thể `User`, gán vai trò `TenantAdmin`, khởi tạo `UserStorageQuota`, sinh token mời và gửi email.
- **Domain Layer (`CleanArchCqrs.Domain`):**
  - Mở rộng thực thể `Folder`: Thêm `OwnerId` (Guid?) và `CloudFolderId` (string?).
- **Infrastructure Layer (`CleanArchCqrs.Infrastructure`):**
  - EF Core Persistence: Cấu hình `FolderConfiguration`, tạo migration `AddOwnerAndCloudFolderIdToFolders`.
  - Storage Adapter: `GoogleDriveStorageService` thực thi `CreateFolderAsync`.
  - Bảo mật: Băm mật khẩu qua `IPasswordHasher` (BCrypt).

---

## 2. REQ-to-Component Mapping

| Requirement | Component | Layer | File Path | Trách nhiệm |
| :--- | :--- | :--- | :--- | :--- |
| **EARS-01** | `CreateUserCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/CreateUser/CreateUserCommandHandler.cs` | Tạo bản ghi User, băm mật khẩu BCrypt, gán vai trò RoleIds, trả về UserDto. |
| **EARS-01A** | `CreateUserCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/CreateUser/CreateUserCommandHandler.cs` | Kiểm tra tài khoản cũ xóa mềm (`IsActive = false`), đổi tên email cũ sang `{email}__deleted_{timestamp}` để giải phóng Unique Index, cho phép tạo lại tài khoản. |
| **EARS-02** | `CreateUserCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/CreateUser/CreateUserCommandHandler.cs` | Khởi tạo thực thể Tenant mới, tự động sinh TenantCode duy nhất không trùng lặp. |
| **EARS-03** | `CreateUserCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/CreateUser/CreateUserCommandHandler.cs` | Xác thực StorageProvider tồn tại, kiểm tra trần dung lượng khả dụng của Provider và gán quota cho Tenant. |
| **EARS-03A** | `CreateUserCommandHandler`, `GoogleDriveStorageService`, `Folder` | Application & Infra & Domain | `CreateUserCommandHandler.cs`, `GoogleDriveStorageService.cs`, `Folder.cs` | Tự động tạo thư mục gốc cho Tenant trên Google Drive dưới RootFolderId và ghi bản ghi `Folder` gốc (`ParentFolderId = null`, `OwnerId = null`, `DepartmentId = null`, `CloudFolderId`) vào CSDL. |
| **EARS-04..06** | `CreateUserCommandHandler`, `CreateUserCommandValidator` | Application | `CreateUserCommandHandler.cs`, `CreateUserCommandValidator.cs` | Chặn trùng email đang active, báo lỗi Provider không tồn tại, báo lỗi yêu cầu vượt quá dung lượng khả dụng của Cloud. |

---

## 3. Data Flow

```text
SystemAdmin (Client)
  │
  ▼ [POST /api/admin/users]
UsersController
  │
  ▼ MediatR Send(CreateUserCommand)
CreateUserCommandValidator (FluentValidation)
  │
  ▼
CreateUserCommandHandler
  ├── 1. Kiểm tra Email (Active -> Báo lỗi / Soft-deleted -> Đổi tên giải phóng Unique Index)
  ├── 2. Tạo Tenant entity + sinh mã TenantCode
  ├── 3. Kiểm tra Provider & Quota khả dụng
  ├── 4. [TENANT FOLDER PROVISIONING]:
  │      ├── Gọi IStorageService.CreateFolderAsync(tenant.Name, provider.RootFolderId)
  │      │     └── Google Drive API tạo folder Tenant -> Trả về tenantCloudFolderId
  │      └── Lưu Folder gốc Tenant vào CSDL (ParentFolderId = null, CloudFolderId = tenantCloudFolderId)
  ├── 5. Tạo User entity, gán TenantId & Role TenantAdmin
  ├── 6. Khởi tạo UserStorageQuota (QuotaBytes = 0)
  ├── 7. Sinh EmailVerificationToken và gửi thư mời kích hoạt
  └── 8. Commit Database Transaction & trả về Result<UserDto>.Success
```

---

## 4. State-Change Classification

- **Database Schema Mutation:** Bổ sung cột `OwnerId` (nullable, FK to Users) và `CloudFolderId` (varchar(255), nullable) trong bảng `Folders`.
- **Business Data Mutation:** Tạo đồng thời bản ghi trong `Tenants`, `Users`, `UserRoles`, `UserStorageQuotas`, `EmailVerificationTokens`, và 1 bản ghi trong `Folders` (thư mục gốc Tenant).
- **External Side-Effect:** Gọi Google Drive API tạo 1 thư mục vật lý `[TenantName]` dưới `provider.RootFolderId`.
- **Checkpoint Requirement:** Thao tác tạo folder Google Drive cần cơ chế chịu lỗi (fault-tolerant): nếu mạng chập chờn, log warning và vẫn bảo toàn bản ghi CSDL, không rollback giao dịch người dùng.

---

## 5. Consistency Map

| Requirement | Plan Component | Task Kỳ Vọng | Lệnh Xác Thực | Bằng Chứng / Test |
| :--- | :--- | :--- | :--- | :--- |
| **Schema Update** | `Folder.cs`, `FolderConfiguration.cs` | Bổ sung `OwnerId`, `CloudFolderId` và tạo EF Core Migration | `dotnet ef migrations add AddOwnerAndCloudFolderIdToFolders`<br>`dotnet ef database update` | Bảng `Folders` có 2 cột mới trong CSDL MySQL |
| **EARS-03A** | `CreateUserCommandHandler.cs` | Tạo thư mục Tenant trên Google Drive & CSDL | `dotnet test` hoặc gọi API tạo Tenant | Thư mục Tenant xuất hiện trong `CloudDMS_Root` trên Drive và có bản ghi tương ứng trong CSDL |

---

## 6. Dependencies, Risks & Mitigations

### Rủi ro 1: Google Drive API Rate Limit hoặc Timeout
- **Mô tả:** Khi SystemAdmin tạo Tenant, lệnh gọi Google Drive API có thể bị chậm trễ hoặc timeout.
- **Giảm thiểu:** Bọc khối gọi Google Drive API bằng try-catch với CancellationToken. Nếu lỗi mạng, ghi nhận `CloudFolderId = null`, log warning kiểm toán và cho phép job đồng bộ nền (hoặc lần upload đầu tiên) tự động bù folder.

### Rủi ro 2: Trùng tên thư mục trên Google Drive
- **Mô tả:** Tên người dùng hoặc tên Tenant có thể trùng với một folder đã tồn tại trước đó.
- **Giảm thiểu:** Google Drive quản lý tài nguyên bằng `folder.Id` duy nhất nên không gây xung đột vật lý. Trên CSDL, chỉ mục duy nhất `(TenantId, ParentFolderId, Name)` đảm bảo tính toàn vẹn trong cùng một cấp.

### Rủi ro 3: Bất đồng bộ giữa Database Transaction và Cloud API
- **Mô tả:** Tạo folder trên Google Drive thành công nhưng CSDL bị lỗi rollback, dẫn đến "folder rác" trên Drive.
- **Giảm thiểu:** Đặt thao tác gọi Cloud API ngay trước lệnh `SaveChangesAsync` cuối cùng; ghi log `CloudFolderId` rõ ràng để dễ dàng thu hồi nếu cần.

---

## 7. Questions for Human Reviewer

- **Trạng thái:** Không còn câu hỏi mở. Quyết định nghiệp vụ đã được Human Reviewer xác nhận: `TenantAdmin` chỉ đóng vai trò quản trị tổ chức, không thao tác trực tiếp với tệp tin nên chỉ cần tự động tạo Thư mục gốc cho Tenant trên Google Drive & CSDL; không tạo thư mục cá nhân cho TenantAdmin.

---

## 8. AI Recommendation và Human Final Review

### AI Recommendation
- **Status:** `APPROVED`
- **Đề xuất:** Phê duyệt bản kế hoạch kỹ thuật PLAN.md cho feature `create-user` (tự động tạo thư mục gốc Tenant trên CSDL và Google Drive theo EARS-03A).

### Human Final Review
- **Status:** `APPROVED`
- **Reviewer:** Authorized Human Reviewer
- **Decision:** APPROVED — Duyệt kế hoạch kỹ thuật, chỉ tạo thư mục gốc Tenant trên Google Drive và CSDL; không tạo thư mục cá nhân cho TenantAdmin.
- **Reviewed At:** 2026-10-21T20:10:00+07:00
- **Notes / Adjustments:** Phê duyệt toàn bộ kế hoạch để chuyển sang lập Tasks.


