# TASKS: Create Department Admin (Bổ nhiệm Trưởng phòng Ban)

- **Feature Slug:** `create-department-admin`
- **Module:** `TenantAdmin`
- **Spec Version:** `1.3.0`
- **Plan Reference:** `PLAN.md` (v1.3.0 — `APPROVED`)
- **Status:** `APPROVED`

---

## 1. Task List & Breakdown

### Giai đoạn 1: Đã hoàn thành ở v1.1.0 (Passwordless & Soft-delete Re-creation)

- [x] **T001** — Cập nhật Command DTO và API Controller Request DTO (Loại bỏ trường Password).
- [x] **T002** — Cập nhật Command Validator (Xóa quy tắc kiểm tra mật khẩu).
- [x] **T003** — Cập nhật Handler (Xử lý Re-creation tài khoản xóa mềm & Luồng 100% Email Invitation).
- [x] **T004** — Viết Unit Tests xác thực toàn diện cho CreateDepartmentAdminCommandHandler.
- [x] **T005** — Build & Regression Verification toàn bộ Backend Solution.
- [x] **T006** — Cập nhật Frontend DTO Types (Loại bỏ trường password).
- [x] **T007** — Cập nhật Giao diện Bổ nhiệm Trưởng phòng (Loại bỏ ô nhập Password & Hiển thị thông báo thư mời Email).
- [x] **T008** — Kiểm thử End-to-End & Build Frontend.

---

### Giai đoạn 2: Triển khai v1.3.0 (Cấp phát Thư mục Tự động trên CSDL và Google Drive)

#### T009 [x] — Cập nhật CreateDepartmentAdminCommandHandler (Tự động cấp phát Folder cá nhân cho Trưởng phòng & Tự bù Folder phòng ban)
- **Intent reference:** Intent Packet & `EARS-03A`
- **Input and expected outcome:**
  - *Input:* `CreateDepartmentAdminCommandHandler` hiện chỉ tạo User, Role, Token và Quota, chưa tạo bản ghi Folder cá nhân và chưa gọi Google Drive.
  - *Outcome:*
    1. Inject `IStorageServiceFactory` và `ILogger<CreateDepartmentAdminCommandHandler>`.
    2. Khi `request.DepartmentId` có giá trị:
       - Tìm thư mục gốc của phòng ban (`deptFolder`) trong CSDL.
       - Tải `StorageProvider` liên kết với Tenant (`tenant.StorageProviderId`).
       - **Cơ chế tự bù (Self-healing):** Nếu `deptFolder` chưa có hoặc `deptFolder.CloudFolderId` rỗng, tìm thư mục gốc Tenant (`tenantFolder` với `ParentFolderId = null`), gọi `storageService.CreateFolderAsync(department.Name, tenantFolder.CloudFolderId)` để bù folder phòng ban trên Google Drive và lưu `deptFolder.CloudFolderId`.
       - **Tạo thư mục cá nhân:** Gọi `storageService.CreateFolderAsync(user.FullName, deptFolder.CloudFolderId)` tạo folder cá nhân cho Trưởng phòng nằm trong thư mục phòng ban trên Google Drive.
       - Tạo bản ghi `Folder` cá nhân trong CSDL với `OwnerId = user.Id`, `DepartmentId = department.Id`, `ParentFolderId = deptFolder.Id`, `Name = user.FullName`, `CloudFolderId = adminCloudFolderId`.
       - Bọc trong khối `try/catch` có logging để bảo đảm fault-tolerance không làm hỏng giao dịch tạo người dùng nếu Cloud storage lỗi mạng.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/CreateDepartmentAdmin/CreateDepartmentAdminCommandHandler.cs`
- **Owner and dependencies:** AI Agent / Backend Engineer; `blockedBy`: none
- **Estimated effort:** 45 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet build "src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj"
  ```
- **Scope category:** `business-data mutation & external side effect`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** `no impact`
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

#### T010 [x] — Cập nhật SetupDepartmentCommandHandler (Tự động cấp phát Folder phòng ban trong Folder Tenant & Folder cá nhân cho Trưởng phòng khi Self-Setup)
- **Intent reference:** `EARS-03`, `EARS-03A` & Risk 3 Mitigation
- **Input and expected outcome:**
  - *Input:* `SetupDepartmentCommandHandler.cs` chỉ tạo bản ghi `Folder` trong CSDL với `ParentFolderId = null`, chưa liên kết với Folder của Tenant và chưa gọi Google Drive.
  - *Outcome:*
    1. Inject `IStorageServiceFactory` và `ILogger<SetupDepartmentCommandHandler>`.
    2. Tìm thư mục gốc Tenant (`tenantFolder` với `TenantId = tenantId`, `ParentFolderId = null`).
    3. Tải `StorageProvider` của Tenant (`tenant.StorageProviderId`).
    4. Gọi `storageService.CreateFolderAsync(department.Name, tenantFolder.CloudFolderId)` tạo folder phòng ban nằm bên trong folder của Tenant.
    5. Cập nhật bản ghi `Folder` phòng ban trong CSDL: gán `ParentFolderId = tenantFolder.Id` và `CloudFolderId = deptCloudFolderId`.
    6. Gọi `storageService.CreateFolderAsync(user.FullName, deptCloudFolderId)` tạo folder cá nhân của Trưởng phòng nằm trong folder phòng ban.
    7. Tạo bản ghi `Folder` cá nhân trong CSDL: `OwnerId = user.Id`, `DepartmentId = department.Id`, `ParentFolderId = rootDeptFolder.Id`, `CloudFolderId = adminCloudFolderId`.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/SetupDepartment/SetupDepartmentCommandHandler.cs`
- **Owner and dependencies:** AI Agent / Backend Engineer; `blockedBy`: `T009`
- **Estimated effort:** 45 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet build "src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj"
  ```
- **Scope category:** `business-data mutation & external side effect`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** `no impact`
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

#### T011 [x] — Viết/Cập nhật Unit Tests xác thực Folder Provisioning cho DepartmentAdmin
- **Intent reference:** `SPEC.md` EARS-03A & DoD
- **Input and expected outcome:**
  - *Input:* `CreateDepartmentAdminCommandHandlerTests.cs` chưa kiểm tra lời gọi `IStorageServiceFactory` và tạo bản ghi Folder cá nhân.
  - *Outcome:* Bổ sung mock `IStorageServiceFactory` và `IStorageService` vào test suite:
    1. Kiểm định khi bổ nhiệm Trưởng phòng vào phòng ban có sẵn, `Folder` cá nhân được tạo với `OwnerId = user.Id`, `DepartmentId = department.Id`, `CloudFolderId` được gán chính xác.
    2. Kiểm định khi Google Drive gặp ngoại lệ, handler vẫn tạo tài khoản thành công và gán `CloudFolderId = null` (Fault-tolerance).
- **Layer and file boundary:**
  - `tests/CleanArchCqrs.Tests/TenantAdmin/CreateDepartmentAdminCommandHandlerTests.cs`
- **Owner and dependencies:** AI Agent / QA Engineer; `blockedBy`: `T009`, `T010`
- **Estimated effort:** 45 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet test "tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj" --filter "FullyQualifiedName~CreateDepartmentAdmin"
  ```
- **Scope category:** `none`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** `no impact`
- **High-risk review route:** `N/A`
- **Post-code review:** `N/A`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

#### T012 [x] — Build & Regression Verification toàn bộ Solution
- **Intent reference:** Definition of Done
- **Input and expected outcome:**
  - *Input:* Toàn bộ code v1.3.0 đã hoàn thành.
  - *Outcome:* Build toàn bộ solution sạch sẽ 0 lỗi, toàn bộ test suite chạy thành công (`PASSED`).
- **Layer and file boundary:** Toàn bộ solution `Cloud-DMS`
- **Owner and dependencies:** AI Agent / Tech Lead; `blockedBy`: `T011`
- **Estimated effort:** 15 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet test "tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj"
  ```
- **Scope category:** `none`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** `/sdd-trace` và `/sdd-sync`
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

## 2. DoD (Definition of Done)

- [x] Giai đoạn 1 (T001–T008) đã hoàn thành và kiểm định ở v1.1.0.
- [x] Mọi task v1.3.0 (T009–T012) đều có ranh giới file, layer, owner và exact verification command.
- [x] Cơ chế tự động bù thư mục phòng ban cha trên Google Drive và CSDL được triển khai đầy đủ.
- [x] Cơ chế cây thư mục 3 cấp `Tenant -> Department -> User` được bảo đảm trên cả CSDL và Cloud Storage.
- [x] Fault-tolerance được bảo vệ qua try/catch không làm rollback transaction khi Cloud storage gặp lỗi.
- [x] Toàn bộ bài test trong `CleanArchCqrs.Tests` vượt qua 100% (74/74 Passed).

---

## 3. AI Recommendation và Human Final Review

### AI Recommendation
- **Status:** `PENDING HUMAN REVIEW`
- **Đề xuất:** Toàn bộ 4 tasks v1.3.0 (T009–T012) đã hoàn thành và kiểm định thành công 100% (74/74 Unit tests Passed). Kính đề nghị Human Reviewer xác nhận đóng task.

### Human Final Review
- **Status:** `APPROVED`
- **Reviewer:** Authorized Human Reviewer
- **Decision:** APPROVED — Duyệt 4 tasks T009–T012 triển khai tự động cấp phát thư mục cho Trưởng phòng trên CSDL và Google Drive.
- **Reviewed At:** 2026-10-21T22:28:57+07:00
- **Notes / Adjustments:** Hoàn tất toàn diện 12/12 tasks của feature create-department-admin.

---

## 4. Execution Record & Verification Summary (v1.3.0)

| Task | Boundary | Status | Verification Command | Result |
| :--- | :--- | :--- | :--- | :--- |
| **T009** | `CreateDepartmentAdminCommandHandler.cs` | `COMPLETED` | `dotnet build src/CleanArchCqrs.Application` | `0 Warning, 0 Error` |
| **T010** | `SetupDepartmentCommandHandler.cs` | `COMPLETED` | `dotnet build src/CleanArchCqrs.Application` | `0 Warning, 0 Error` |
| **T011** | `CreateDepartmentAdminCommandHandlerTests.cs` | `COMPLETED` | `dotnet test --filter "FullyQualifiedName~CreateDepartmentAdmin"` | `Passed 9/9 (100%)` |
| **T012** | Solution Regression & Security Verification | `COMPLETED` | `dotnet test tests/CleanArchCqrs.Tests` | `Passed 74/74 (100%)` |

