# TASKS: Create Employee & Personal Folder Auto-Provisioning (Tạo / Mời Nhân viên Phòng ban)

- **Feature Slug:** `create-employee`
- **Module:** `DepartmentAdmin`
- **Spec Version:** `1.2.0`
- **Plan Reference:** `PLAN.md` (v1.2.0 — `APPROVED`)
- **Status:** `APPROVED`

---

## 1. Task List & Breakdown

### T001 [x] — Cập nhật CreateEmployeeCommandHandler (Cấp phát Thư mục cá nhân Google Drive & CSDL cho Nhân viên)
- **Intent reference:** `SPEC.md` `EARS-01A`, `PLAN.md` Mục 1 & Mục 3
- **Input and expected outcome:**
  - *Input:* `CreateEmployeeCommandHandler` hiện chỉ tạo User, Role, Token, Quota, chưa tạo bản ghi `Folder` cá nhân và chưa gọi Google Drive.
  - *Outcome:*
    1. Inject `IStorageServiceFactory`.
    2. Nạp `tenant` và `StorageProvider` liên kết với Tenant (`department.TenantId`).
    3. Tìm thư mục gốc của phòng ban (`deptFolder` có `DepartmentId == department.Id`).
    4. Tìm thư mục gốc của Tenant (`tenantFolder` có `ParentFolderId == null`).
    5. **Cơ chế tự bù phòng ban (Self-healing):** Nếu `deptFolder` chưa có hoặc `deptFolder.CloudFolderId` rỗng, gọi `storageService.CreateFolderAsync(department.Name, tenantFolder.CloudFolderId)` để bù folder phòng ban trên Google Drive và lưu `deptFolder.CloudFolderId`.
    6. **Xử lý chống trùng tên trong phòng ban (Risk 1):** Kiểm tra xem trong phòng ban đã có folder nào trùng tên `user.FullName` chưa. Nếu có, đặt tên folder là `"{user.FullName} ({user.Email})"`.
    7. **Tạo thư mục cá nhân:** Gọi `storageService.CreateFolderAsync(personalFolderName, deptFolder.CloudFolderId)` tạo folder trên Google Drive.
    8. **Lưu bản ghi `Folder` cá nhân vào CSDL:** `OwnerId = user.Id`, `DepartmentId = department.Id`, `ParentFolderId = deptFolder.Id`, `Name = personalFolderName`, `CloudFolderId = employeeCloudFolderId`.
    9. Bọc trong khối try/catch có logging bảo đảm fault-tolerance không làm rollback transaction khi Cloud Storage lỗi mạng.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/CreateEmployee/CreateEmployeeCommandHandler.cs`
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

### T002 [x] — Viết / Cập nhật Unit Tests xác thực Folder Provisioning cho Employee
- **Intent reference:** `SPEC.md` `EARS-01A`, BDD Scenarios & DoD
- **Input and expected outcome:**
  - *Input:* `DepartmentAdminSecurityTests.cs` chưa kiểm tra việc cấp phát thư mục cá nhân cho Employee qua `IStorageServiceFactory`.
  - *Outcome:*
    1. Bổ sung mock `IStorageServiceFactory`, `IStorageService` vào test suite.
    2. Viết test case: Trưởng phòng tạo nhân viên thành công -> Bản ghi `Folder` cá nhân được tạo trong CSDL với `OwnerId = employee.Id`, `ParentFolderId = deptFolder.Id`, `CloudFolderId` được gán chính xác từ Google Drive.
    3. Viết test case: Chịu lỗi khi Google Drive lỗi mạng -> Vẫn tạo tài khoản nhân viên thành công, `CloudFolderId = null` (Fault-tolerance).
- **Layer and file boundary:**
  - `tests/CleanArchCqrs.Tests/DepartmentAdmin/DepartmentAdminSecurityTests.cs`
- **Owner and dependencies:** AI Agent / QA Engineer; `blockedBy`: `T001`
- **Estimated effort:** 45 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet test "tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj" --filter "FullyQualifiedName~DepartmentAdminSecurityTests"
  ```
- **Scope category:** `none`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** `no impact`
- **High-risk review route:** `N/A`
- **Post-code review:** `N/A`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### T003 [x] — Build & Regression Verification toàn bộ Solution
- **Intent reference:** Definition of Done
- **Input and expected outcome:**
  - *Input:* Toàn bộ code v1.2.0 đã hoàn thành.
  - *Outcome:* Toàn bộ solution build sạch 0 lỗi, 100% unit tests chạy thành công.
- **Layer and file boundary:** Toàn bộ solution `Cloud-DMS`
- **Owner and dependencies:** AI Agent / Tech Lead; `blockedBy`: `T002`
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

### T004 [x] — Đánh giá An toàn Bảo mật & Hiệu năng EF Core
- **Intent reference:** Risk Posture `HIGH` & Methodology Profile
- **Input and expected outcome:**
  - *Input:* Code T001 hoàn tất và tests T002–T003 đã pass.
  - *Outcome:*
    1. Chạy rà soát bảo mật theo `api-security-auditor`: OWASP Top 10 API Security Risks (Multi-tenant/Phòng ban isolation, Zero-secret, Quota enforcement, Fault-tolerance với Third-party Cloud Storage).
    2. Chạy rà soát hiệu năng theo `efcore-performance-reviewer`: Kiểm tra N+1 query, Server-side aggregation `SumAsync`, Atomic Transaction, Index usage trên bảng `Folders` và `UserStorageQuotas`.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/CreateEmployee/CreateEmployeeCommandHandler.cs`
- **Owner and dependencies:** AI Agent / Security & Perf Engineer; `blockedBy`: `T003`
- **Estimated effort:** 30 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  Audit rà soát mã nguồn theo checklist OWASP API Security và EF Core Best Practices.
- **Scope category:** `none`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** `no impact`
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

## 2. Definition of Done (DoD)

- [x] Toàn bộ các task T001–T004 có đầy đủ input, outcome, layer, boundary và verification command.
- [x] Logic cấp phát thư mục cá nhân cho nhân viên (cấp 3) nằm trong thư mục phòng ban (cấp 2) được triển khai đầy đủ trên CSDL và Google Drive.
- [x] Cơ chế tự bù thư mục phòng ban (Self-healing) hoạt động trơn tru nếu phòng ban cũ thiếu folder trên Drive.
- [x] Xử lý chống trùng tên bằng hậu tố Email ngăn ngừa vi phạm Unique Index `(TenantId, ParentFolderId, Name)`.
- [x] Khối try/catch chịu lỗi bảo đảm không làm gián đoạn transaction khi Google Drive gặp sự cố mạng.
- [x] 100% bài kiểm thử Unit tests trong `CleanArchCqrs.Tests` chạy thành công không có hồi quy (78/78 Passed).
- [x] Hoàn tất 2 báo cáo đánh giá Bảo mật và Hiệu năng EF Core.

---

## 3. AI Recommendation và Human Final Review

### AI Recommendation
- **Status:** `PENDING HUMAN REVIEW`
- **Đề xuất:** Đã phân rã chi tiết 4 tasks (T001–T004) cho feature `create-employee` (v1.2.0). Kính đề nghị Human Reviewer phê duyệt bản TASKS.md để tiến hành triển khai mã nguồn.

### Human Final Review
- **Status:** `APPROVED`
- **Reviewer:** Authorized Human Reviewer
- **Decision:** APPROVED — Duyệt toàn bộ 4 tasks T001–T004 cho feature create-employee.
- **Reviewed At:** 2026-10-22T08:27:06+07:00
- **Notes / Adjustments:** Triển khai đảm bảo hiệu năng và bảo mật.
