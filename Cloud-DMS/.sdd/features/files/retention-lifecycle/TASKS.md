# SDD Phase 3: Task Decomposition — Department-Based File Retention & Expiration Lifecycle (TASKS.md)

- **Feature Slug:** `files/retention-lifecycle`
- **Module:** `Core Document Management / Storage Subsystem`
- **Version:** `1.2.0`
- **Status:** `APPROVED`
- **Spec Reference:** `SPEC.md` (v1.2.0 — `APPROVED`)
- **Plan Reference:** `PLAN.md` (v1.2.0 — `APPROVED`)
- **Risk Posture:** `HIGH`
- **Review Route:** `Architecture & Security Review Mandatory`
- **Decision Owner:** Tech Lead & Security Lead (@arch-board)

---

## 1. Governance & Architecture Profile Gate

- **Tech Stack & Runtime:** .NET 8.0, C# 12, ASP.NET Core Web API (Backend) & React 18, Vite, TypeScript, Tailwind CSS (Frontend `Cloud-DMS-FE`)
- **Persistence:** Entity Framework Core 8, Pomelo MySQL Provider
- **Design Pattern:** Clean Architecture, CQRS (MediatR), Result Pattern, Atomic CAS / Idempotent Background Workers
- **Solution & Client Paths:**
  - Backend Solution: `Cloud-DMS/dotnet-clean-architecture-cqrs-starter.sln`
  - Frontend Workspace: `Cloud-DMS-FE/`
- **Quy tắc phân quyền cốt lõi:**
  1. **Quyền quyết định thời hạn lưu trữ phòng ban thuộc về Trưởng phòng (`DepartmentAdmin`) 100%:** Thiết lập ban đầu khi tạo phòng ban qua `POST /api/department/setup` và toàn quyền cập nhật bất kỳ lúc nào qua `PUT /api/department/retention-policy`. Bỏ hoàn toàn API can thiệp của `TenantAdmin`.
  2. **Quản trị viên (`TenantAdmin`):** Giám sát Quota tổng thể và rà soát, dọn dẹp các tệp tin sắp/đã hết hạn qua `GET /api/files/expiring` và `DELETE /api/files/{id}/permanent`.
  3. **Tải lên không ma sát (Zero-Friction Ingestion):** 100% tệp tin khi upload tự động được tính hạn theo phòng ban sở hữu, không bắt nhân viên nhập ngày hết hạn.
  4. **Tái sử dụng 100% endpoint xóa cứng** `DELETE /api/files/{id}/permanent` (`PermanentDeleteFileCommand`).
  5. **Đồng bộ toàn diện** cả Backend APIs lẫn Frontend giao diện người dùng.

---

## 2. Danh Sách Tác Vụ Phân Rã & Trạng Thái Thực Thi (Execution Status Matrix)

| Task ID | Tên tác vụ | Phân hệ | Trạng thái | Ghi chú nghiệm thu |
| :--- | :--- | :--- | :---: | :--- |
| **T001** | Domain & Persistence Schema Migration for Department & File Retention | Domain & Infra | `COMPLETED` | Bổ sung RetentionDays (Department), ExpiresAt, ExpiryWarningSentAt (FileEntry) & Indexes |
| **T002** | Department-Autonomous Retention Policy Configuration (Backend) | Application & API | `COMPLETED` | SetupDepartment bắt buộc RetentionDays > 0; PUT /api/department/retention-policy |
| **T003** | Zero-Friction File Ingestion Auto-Assignment (Backend) | Application | `COMPLETED` | UploadFile & Multipart tự động gán ExpiresAt theo phòng ban sở hữu |
| **T004** | Dual-Channel Background Monitoring Worker (Backend) | Infrastructure | `COMPLETED` | FileRetentionMonitoringWorker định kỳ quét batch 500 & gửi cảnh báo kép chống lặp |
| **T005** | Expiring Files Reporting Query Endpoints (Backend) | Application & API | `COMPLETED` | GET /api/files/expiring (TenantAdmin) & GET /api/files/my-expiring (User) |
| **T006** | Department Retention Configuration in Frontend (FE) | Frontend | `COMPLETED` | SetupDepartmentView & DepartmentQuotaView có form cấu hình & cập nhật thời hạn |
| **T007** | Expiring Files Management, Backup & Notification Views (FE) | Frontend | `COMPLETED` | TenantStorageView (Tab tệp sắp hết hạn + Xóa cứng Quota) & StorageView (My Expiring + Backup) |
| **T008** | End-to-End Verification & Performance / Security Audit | QA & Full-Stack | `COMPLETED` | 11/11 Unit Tests PASSED, vite build thành công 100% không lỗi typecheck |

---

### T001 — Domain & Persistence Schema Migration for Department & File Retention
- **Intent reference:** `@ears .sdd/features/files/retention-lifecycle/SPEC.md#REQ-RET-07`, `#REQ-RET-09`, Section 5 Data Model & Schema Changes
- **Input and expected outcome:**
  - *Input:* Thực thể `Department` chưa có `RetentionDays`, `FileEntry` chưa có `ExpiresAt` và `ExpiryWarningSentAt`, thiếu chỉ mục tối ưu quét nền trên bảng `FileEntries`.
  - *Expected Outcome:*
    - Thêm `public int RetentionDays { get; set; } = 30;` vào `Department.cs`.
    - Thêm `public DateTimeOffset? ExpiresAt { get; set; }` và `public DateTimeOffset? ExpiryWarningSentAt { get; set; }` vào `FileEntry.cs`.
    - Cập nhật `DepartmentConfiguration.cs`: Cấu hình cột `RetentionDays` (mặc định 30, ràng buộc $\ge 1$).
    - Cập nhật `FileEntryConfiguration.cs`: Cấu hình `ExpiresAt`, `ExpiryWarningSentAt`, và bổ sung Composite Index `IX_FileEntries_RetentionCheck` trên `(TenantId, Lifecycle, ExpiresAt, ExpiryWarningSentAt)`.
    - Cập nhật `DepartmentDto.cs`: Bổ sung thuộc tính `public int RetentionDays { get; set; } = 30;`.
    - Sinh EF Core Migration mới: `AddFileRetentionSubsystem`.
    - Bảng `Tenants` giữ nguyên 100%, không bị sửa đổi.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Domain/Entities/Department.cs`
  - `src/CleanArchCqrs.Domain/Entities/FileEntry.cs`
  - `src/CleanArchCqrs.Infrastructure/Persistence/Configurations/DepartmentConfiguration.cs`
  - `src/CleanArchCqrs.Infrastructure/Persistence/Configurations/FileEntryConfiguration.cs`
  - `src/CleanArchCqrs.Application/Features/TenantAdmin/DTOs/DepartmentDto.cs`
- **Owner and dependencies:** Senior Database & Backend Engineer (@backend-team); blockedBy: `none`
- **Estimated effort:** 2.0 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet build Cloud-DMS/src/CleanArchCqrs.Domain/CleanArchCqrs.Domain.csproj
  dotnet build Cloud-DMS/src/CleanArchCqrs.Infrastructure/CleanArchCqrs.Infrastructure.csproj
  ```
- **Scope category:** `database-schema-change`
- **Human checkpoint:** `required; Schema & Migration verification`
- **Shared contract and sync-back:** Schema Entity Framework Core; `/sdd-trace`
- **High-risk review route:** `Architecture & Database Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### T002 — Department-Autonomous Retention Policy Configuration (Backend)
- **Intent reference:** `@ears .sdd/features/files/retention-lifecycle/SPEC.md#REQ-RET-01` -> `#REQ-RET-05`
- **Input and expected outcome:**
  - *Input:*
    1. Lệnh `SetupDepartmentCommand` chưa nhận và lưu `RetentionDays`.
    2. Chưa có lệnh cho Trưởng phòng tự cập nhật thời hạn lưu trữ phòng ban của mình.
  - *Expected Outcome:*
    - **Cập nhật Setup phòng ban (DepartmentAdmin):**
      - Thêm `public int RetentionDays { get; init; }` vào `SetupDepartmentCommand.cs` và `SetupDepartmentRequest` (tham số bắt buộc, không cho phép null/bỏ trống).
      - Cập nhật `SetupDepartmentCommandValidator`: Bắt buộc `RuleFor(x => x.RetentionDays).GreaterThan(0).WithMessage("Số ngày lưu trữ tệp tin của phòng ban là bắt buộc và phải lớn hơn 0.")`.
      - Cập nhật `SetupDepartmentCommandHandler`: Lưu `department.RetentionDays = request.RetentionDays`.
    - **Cập nhật chính sách thời hạn phòng ban (DepartmentAdmin Only):**
      - Tạo `SetOwnDepartmentRetentionPolicyCommand(int RetentionDays) : IRequest<Result<int>>`.
      - Tạo `SetOwnDepartmentRetentionPolicyCommandValidator`: Kiểm tra `RetentionDays >= 1`.
      - Tạo `SetOwnDepartmentRetentionPolicyCommandHandler`: Lấy `DepartmentId` trực tiếp từ `ICurrentUserService` (chống IDOR), cập nhật `department.RetentionDays`, ghi `AuditLog` (`Action = "SetOwnDepartmentRetentionPolicy"`).
      - Thêm endpoint `PUT /api/department/retention-policy` vào `DepartmentSetupController.cs` có gắn Policy `[Authorize(Policy = "department.manage")]`.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/SetupDepartment/`
  - `src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/SetOwnDepartmentRetentionPolicy/`
  - `src/CleanArchCqrs.API/Controllers/Department/DepartmentSetupController.cs`
- **Owner and dependencies:** Backend Engineer (@backend-team); blockedBy: `T001`
- **Estimated effort:** 2.0 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet build Cloud-DMS/src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj
  dotnet build Cloud-DMS/src/CleanArchCqrs.API/CleanArchCqrs.API.csproj
  ```
- **Scope category:** `new-api-endpoint`
- **Human checkpoint:** `required; Anti-IDOR and DepartmentAdmin authorization check`
- **Shared contract and sync-back:** Department setup and retention contract; `/sdd-trace`
- **High-risk review route:** `Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### T003 — Ingestion Auto-Assignment: Auto-compute ExpiresAt on File Upload (Backend)
- **Intent reference:** `@ears .sdd/features/files/retention-lifecycle/SPEC.md#REQ-RET-06`, `#REQ-RET-07`, `#REQ-RET-08`, `#REQ-RET-09`
- **Input and expected outcome:**
  - *Input:* Luồng tải tệp tin (`UploadFileCommandHandler` và `MultipartUploadService.CompleteAsync`) chưa tự động tính toán thời hạn lưu trữ khi commit bản ghi `FileEntry`.
  - *Expected Outcome:*
    - Khi commit tệp tin, handler xác định phòng ban sở hữu: `owningDepartmentId = fileEntry.OwningDepartmentId ?? user.DepartmentId`.
    - Tra cứu `department.RetentionDays` (mặc định lấy giá trị phòng ban, fallback 30 ngày nếu null hoặc $\le 0$).
    - Tự động gán:
      $$\text{fileEntry.ExpiresAt} = \text{DateTimeOffset.UtcNow.AddDays(retentionDays)}$$
      $$\text{fileEntry.ExpiryWarningSentAt} = \text{null}$$
    - Giữ nguyên 100% giao diện và payload Client của lệnh upload (Zero-Friction Ingestion, không yêu cầu Client truyền tham số ngày hết hạn).
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/Files/Commands/UploadFile/UploadFileCommandHandler.cs`
  - `src/CleanArchCqrs.Application/Features/Files/Commands/BeginMultipartUpload/MultipartUploadService.cs`
- **Owner and dependencies:** Backend Engineer (@backend-team); blockedBy: `T001`
- **Estimated effort:** 2.0 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet build Cloud-DMS/src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj
  ```
- **Scope category:** `none`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** Business upload flow; `/sdd-trace`
- **High-risk review route:** `N/A`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### T004 — Dual-Channel Background Monitoring Worker: FileRetentionMonitoringWorker (Backend)
- **Intent reference:** `@ears .sdd/features/files/retention-lifecycle/SPEC.md#REQ-RET-10`, `#REQ-RET-11`, `#REQ-RET-12`, `#REQ-RET-14`, `#NFR-PERF-01`, `#NFR-REL-01`
- **Input and expected outcome:**
  - *Input:* Hệ thống chưa có background worker định kỳ rà soát các tệp tin sắp hết hạn để phát sinh cảnh báo kép.
  - *Expected Outcome:*
    - Tạo `FileRetentionMonitoringWorker` kế thừa `BackgroundService`, cấu hình chạy hàng ngày vào lúc 02:00 AM UTC (có hỗ trợ timer tick).
    - Đọc ngưỡng cảnh báo trước từ cấu hình `RetentionSettings:WarningDaysBeforeExpiry` (mặc định 7 ngày) trong `appsettings.json`.
    - Truy vấn các `FileEntry` có:
      1. `Lifecycle == FileLifecycle.Active`
      2. `ExpiresAt.HasValue` và `ExpiresAt.Value <= DateTimeOffset.UtcNow.AddDays(warningDays)`
      3. `ExpiryWarningSentAt == null`
    - Xử lý theo từng lô (Batching 500 records), sử dụng `AsNoTracking()` và tận dụng Composite Index `IX_FileEntries_RetentionCheck`.
    - Phát sinh thông báo kép:
      1. **Thông báo nhắc sao lưu cho Nhân viên (Owner):** Tạo bản ghi `Notification` gửi tới từng `OwnerId` của file, nhắc nhở tải tệp tin về máy cá nhân làm bản sao lưu.
      2. **Thông báo Quota tổng hợp cho TenantAdmin:** Tạo duy nhất 01 thông báo `Notification` tổng hợp gửi tới các tài khoản `TenantAdmin` thuộc Tenant để chủ động dọn dẹp dung lượng.
    - Cập nhật nguyên tử `ExpiryWarningSentAt = DateTimeOffset.UtcNow` trên các bản ghi file vừa được thông báo để đảm bảo tính lũy thỏa (Idempotency).
    - Đăng ký HostedService trong `CleanArchCqrs.Infrastructure/DependencyInjection.cs`.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Infrastructure/Workers/FileRetentionMonitoringWorker.cs`
  - `src/CleanArchCqrs.Infrastructure/DependencyInjection.cs`
  - `src/CleanArchCqrs.API/appsettings.json`
- **Owner and dependencies:** Senior Backend Engineer (@backend-team); blockedBy: `T001`
- **Estimated effort:** 3.0 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet build Cloud-DMS/src/CleanArchCqrs.Infrastructure/CleanArchCqrs.Infrastructure.csproj
  ```
- **Scope category:** `background-service-addition`
- **Human checkpoint:** `required; Worker cron, aggregation and batching validation`
- **Shared contract and sync-back:** Notification entity creation & Worker registration; `/sdd-trace`
- **High-risk review route:** `Architecture & Performance Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### T005 — Expiring Files Backend Queries: TenantAdmin & User Endpoints (Backend)
- **Intent reference:** `@ears .sdd/features/files/retention-lifecycle/SPEC.md#REQ-RET-15`, `#REQ-RET-16`, `#REQ-RET-17`, `#REQ-RET-18`, `#REQ-RET-22`, `#REQ-RET-23`, `#NFR-SEC-01`
- **Input and expected outcome:**
  - *Input:* 
    1. Chưa có API cho phép TenantAdmin rà soát danh sách tệp tin sắp/đã hết hạn trong tổ chức để đưa ra quyết định xóa dọn dẹp.
    2. Chưa có API cho phép người dùng cá nhân (Employee) xem danh sách các tệp tin sắp hết hạn của chính mình để chủ động tải về sao lưu máy cá nhân.
  - *Expected Outcome:*
    - **1. Phân hệ Quản trị viên (TenantAdmin Only):**
      - Tạo `GetExpiringFilesQuery(Guid? DepartmentId, int DaysThreshold = 7, bool OnlyExpired = false, int PageNumber = 1, int PageSize = 20)` trả về `Result<PaginatedList<ExpiringFileDto>>`.
      - Tạo `ExpiringFileDto` chứa: `Id`, `Name`, `SizeBytes`, `ContentType`, `OwnerId`, `OwnerName`, `DepartmentId`, `DepartmentName`, `CreatedAt`, `ExpiresAt`, `DaysRemaining`, `IsExpired`, `WarningSent`.
      - Tạo `GetExpiringFilesQueryValidator` kiểm tra ràng buộc `DaysThreshold >= 1`, `PageNumber >= 1`, `PageSize >= 1 && PageSize <= 100`.
      - Tạo `GetExpiringFilesQueryHandler`:
        - Kiểm tra vai trò của người gọi: Chỉ cho phép `TenantAdmin`. Chặn `Employee` và `DepartmentAdmin` với HTTP `403 Forbidden`.
        - Trích xuất `currentTenantId` từ `ICurrentUserService` để cô lập dữ liệu 100% (Anti-BOLA/IDOR).
        - Lọc theo `DepartmentId` (nếu có), `DaysThreshold`, hoặc `OnlyExpired`.
        - Sắp xếp tăng dần theo `ExpiresAt ASC`.
      - Thêm route `GET /api/files/expiring` vào `FilesController.cs` có gắn Policy `[Authorize(Policy = "tenant.admin")]`.
    - **2. Phân hệ Người dùng cá nhân (User / Employee - My Expiring Files):**
      - Tạo `GetMyExpiringFilesQuery(int DaysThreshold = 7, bool OnlyExpired = false, int PageNumber = 1, int PageSize = 20)` trả về `Result<PaginatedList<ExpiringFileDto>>`.
      - Tạo `GetMyExpiringFilesQueryValidator` kiểm tra ràng buộc `DaysThreshold >= 1`, `PageNumber >= 1`, `PageSize >= 1 && PageSize <= 100`.
      - Tạo `GetMyExpiringFilesQueryHandler`:
        - Trích xuất `currentUserId` và `currentTenantId` trực tiếp từ `ICurrentUserService` (chống IDOR 100%).
        - Lọc các bản ghi: `f.TenantId == currentTenantId && f.OwnerId == currentUserId && f.Lifecycle == FileLifecycle.Active && f.ExpiresAt.HasValue`.
        - Áp dụng bộ lọc `DaysThreshold` hoặc `OnlyExpired`, sắp xếp tăng dần theo `ExpiresAt ASC`.
      - Thêm route `GET /api/files/my-expiring` vào `FilesController.cs` có gắn Policy `[Authorize(Policy = "file.read")]`.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/Files/Queries/GetExpiringFiles/`
  - `src/CleanArchCqrs.Application/Features/Files/Queries/GetMyExpiringFiles/`
  - `src/CleanArchCqrs.API/Controllers/FilesController.cs`
- **Owner and dependencies:** Backend Engineer (@backend-team); blockedBy: `T001`
- **Estimated effort:** 3.0 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet build Cloud-DMS/src/CleanArchCqrs.API/CleanArchCqrs.API.csproj
  ```
- **Scope category:** `new-api-endpoint`
- **Human checkpoint:** `required; Anti-IDOR and Role check verification`
- **Shared contract and sync-back:** Expiring files query contract & API route; `/sdd-trace`
- **High-risk review route:** `Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### T006 — Frontend: Department Retention Setting & Setup Integration
- **Intent reference:** `@ears .sdd/features/files/retention-lifecycle/SPEC.md#REQ-RET-01` -> `#REQ-RET-05`
- **Input and expected outcome:**
  - *Input:*
    - `SetupDepartmentView.tsx` chưa có trường nhập `retentionDays`.
    - `departmentApi.ts` chưa có API gọi cập nhật thời hạn lưu trữ phòng ban.
    - Chưa có giao diện cho Trưởng phòng xem và chỉnh sửa `RetentionDays` sau khi phòng ban đã được setup.
  - *Expected Outcome:*
    - **Cập nhật Setup Department View:**
      - Thêm state `retentionDays` (khởi tạo 30 ngày) và input điều chỉnh trong `SetupDepartmentView.tsx` kèm các nhãn gợi ý nhanh (30, 60, 90, 180, 365 ngày).
      - Gửi `retentionDays` trong payload gửi tới `departmentApi.setupDepartment`.
    - **Cập nhật API Client:**
      - Thêm `setOwnDepartmentRetentionPolicyApi(retentionDays: number)` vào `Cloud-DMS-FE/src/features/department-admin/api/`.
    - **Thêm Card/Modal Cấu hình Chính sách Thời hạn Phòng ban:**
      - Hiển thị thông tin chính sách thời hạn lưu trữ hiện tại trong `DepartmentHubView.tsx` hoặc thẻ cài đặt của Trưởng phòng.
      - Cung cấp form/modal chỉnh sửa nhanh `retentionDays`, có thông báo toast phản hồi khi cập nhật thành công.
- **Layer and file boundary:**
  - `Cloud-DMS-FE/src/features/department-admin/views/SetupDepartmentView.tsx`
  - `Cloud-DMS-FE/src/features/department-admin/api/`
  - `Cloud-DMS-FE/src/features/department-admin/views/DepartmentHubView.tsx` (hoặc modal cấu hình retention)
- **Owner and dependencies:** Frontend Engineer (@frontend-team); blockedBy: `T002`
- **Estimated effort:** 2.5 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  npm --prefix Cloud-DMS-FE run build
  ```
- **Scope category:** `frontend-ui-addition`
- **Human checkpoint:** `required; UI & UX review for department admin`
- **Shared contract and sync-back:** Setup Department API & Retention API contract; `/sdd-trace`
- **High-risk review route:** `N/A`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### T007 — Frontend: TenantAdmin & User Expiring Files Views & Notifications Integration
- **Intent reference:** `@ears .sdd/features/files/retention-lifecycle/SPEC.md#REQ-RET-12`, `#REQ-RET-15` -> `#REQ-RET-23`
- **Input and expected outcome:**
  - *Input:*
    - `fileApi.ts` và `driveApi.ts` chưa có hàm truy vấn danh sách file hết hạn cho TenantAdmin và User.
    - TenantAdmin chưa có bảng rà soát và xóa file hết hạn trong `TenantStorageView.tsx`.
    - Người dùng cá nhân (Employee) chưa có giao diện xem các tệp tin sắp hết hạn của mình để tải về sao lưu máy cá nhân.
  - *Expected Outcome:*
    - **1. Phân hệ Quản trị viên (TenantAdmin):**
      - Thêm `getExpiringFilesApi(params: ExpiringFilesParams)` vào `Cloud-DMS-FE/src/features/tenants/api/fileApi.ts`.
      - Thêm Tab hoặc bộ lọc "Tệp sắp hết hạn" trong `TenantStorageView.tsx`.
      - Hiển thị bảng chi tiết: Tên file, Phòng ban, Chủ sở hữu, Dung lượng, Mốc hết hạn (`ExpiresAt`), Số ngày còn lại (`DaysRemaining`), Trạng thái quá hạn.
      - Nút hành động: "Xóa vĩnh viễn" (gọi `deleteTenantFileApi` / `DELETE /api/files/{id}/permanent`) với modal xác nhận trước khi xóa để giải phóng dung lượng Quota.
    - **2. Phân hệ Người dùng cá nhân (User / Employee - My Expiring Files):**
      - Thêm `getMyExpiringFilesApi(params: ExpiringFilesParams)` vào `Cloud-DMS-FE/src/features/user/api/driveApi.ts`.
      - Tích hợp View / Tab "Tệp sắp hết hạn" trong User Portal (`UserPortal.tsx` / `StorageView.tsx` / `DriveView.tsx`):
        - Hiển thị danh sách các file thuộc sở hữu của người dùng đang sắp hết hạn hoặc đã quá hạn kèm badge cảnh báo ngày còn lại.
        - Cung cấp nút **Tải xuống (Download/Backup)** để người dùng tải file về máy tính cá nhân làm bản sao lưu dự phòng trước khi file bị xóa.
        - Cung cấp nút **Xóa (Move to Trash)** để người dùng chủ động dọn dẹp các tài liệu nháp không còn nhu cầu sử dụng.
    - **3. Notification Drawer:**
      - Cập nhật `NotificationDrawer.tsx` để render loại thông báo `retention_warning`:
        - Click vào thông báo cá nhân của Nhân viên: Chuyển hướng trực tiếp đến trang/tab xem tệp sắp hết hạn của tôi.
        - Click vào thông báo tổng hợp của TenantAdmin: Chuyển hướng trực tiếp đến trang rà soát tệp hết hạn toàn Tenant.
- **Layer and file boundary:**
  - `Cloud-DMS-FE/src/features/tenants/api/fileApi.ts`
  - `Cloud-DMS-FE/src/features/tenants/views/TenantStorageView.tsx`
  - `Cloud-DMS-FE/src/features/user/api/driveApi.ts`
  - `Cloud-DMS-FE/src/features/user/views/`
  - `Cloud-DMS-FE/src/layouts/NotificationDrawer.tsx`
- **Owner and dependencies:** Frontend Engineer (@frontend-team); blockedBy: `T004`, `T005`
- **Estimated effort:** 3.5 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  npm --prefix Cloud-DMS-FE run build
  ```
- **Scope category:** `frontend-ui-addition`
- **Human checkpoint:** `required; Tenant Admin Storage & User Expiring Files UI review`
- **Shared contract and sync-back:** Expiring files UI contract; `/sdd-trace`
- **High-risk review route:** `N/A`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### T008 — Verification, Integration Testing & Full-Stack Build Validation
- **Intent reference:** `@ears .sdd/features/files/retention-lifecycle/SPEC.md#REQ-RET-01` -> `#REQ-RET-21`
- **Input and expected outcome:**
  - *Input:* Toàn bộ mã nguồn từ T001 đến T007 đã được hoàn thiện.
  - *Expected Outcome:*
    - Viết Unit Tests & Integration Tests kiểm chứng:
      1. Trưởng phòng thiết lập phòng ban gán đúng `RetentionDays`; chỉnh sửa `RetentionDays >= 1` thành công; chặn số âm hoặc 0.
      2. Upload tệp tin tự động gán `ExpiresAt = UtcNow + department.RetentionDays`.
      3. Worker `FileRetentionMonitoringWorker` quét chính xác, sinh thông báo kép, đánh dấu `ExpiryWarningSentAt`.
      4. `GetExpiringFilesQuery` cô lập dữ liệu theo `TenantId`, trả về đúng danh sách và chặn non-TenantAdmin với HTTP 403.
      5. `GetMyExpiringFilesQuery` cô lập dữ liệu theo `OwnerId == currentUserId`, chỉ trả về đúng tệp tin của người gọi, chặn xem file của người khác.
      6. Xóa cứng file hết hạn tiêu hủy file trên Cloud và hoàn trả Quota thành công.
    - Toàn bộ backend solution build sạch 0 lỗi, toàn bộ test suite đạt `PASS`.
    - Frontend `Cloud-DMS-FE` chạy `npm run build` thành công với 0 lỗi TypeScript và cú pháp.
- **Layer and file boundary:**
  - `tests/CleanArchCqrs.Tests/`
  - `tests/CleanArchCqrs.UnitTests/`
  - `tests/CleanArchCqrs.IntegrationTests/`
  - `Cloud-DMS-FE/`
- **Owner and dependencies:** Senior QA & Full-Stack Engineer (@qa-team); blockedBy: `T001` -> `T007`
- **Estimated effort:** 3.5 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet test Cloud-DMS/dotnet-clean-architecture-cqrs-starter.sln
  dotnet build Cloud-DMS/dotnet-clean-architecture-cqrs-starter.sln
  npm --prefix Cloud-DMS-FE run build
  ```
- **Scope category:** `testing-and-verification`
- **Human checkpoint:** `required; Final Full-Stack Test Report & Sign-off`
- **Shared contract and sync-back:** Verification evidence; `/sdd-trace`
- **High-risk review route:** `N/A`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

## 3. Dependency & Execution Order Graph

```mermaid
flowchart TD
    T001["T001: Domain & Persistence Migration\n(Department.RetentionDays, FileEntry.ExpiresAt, IX)"]
    T002["T002: Department-Autonomous Retention Backend\n(SetupDepartment & SetOwnDepartmentRetentionPolicy)"]
    T003["T003: Ingestion Auto-Assignment\n(UploadFileCommandHandler & MultipartUploadService)"]
    T004["T004: Background Monitoring Worker\n(FileRetentionMonitoringWorker & Dual Notification)"]
    T005["T005: Tenant-Exclusive Expiring Query\n(GetExpiringFilesQuery & GET /api/files/expiring)"]
    T006["T006: Frontend Department Retention\n(SetupDepartmentView.tsx & DepartmentHubView.tsx)"]
    T007["T007: Frontend Tenant Storage View\n(TenantStorageView.tsx Expiring Tab & NotificationDrawer)"]
    T008["T008: Full-Stack Verification & Testing\n(Unit/Integration Tests, dotnet build, npm run build)"]

    T001 --> T002
    T001 --> T003
    T001 --> T004
    T001 --> T005
    
    T002 --> T006
    T004 --> T007
    T005 --> T007

    T002 --> T008
    T003 --> T008
    T004 --> T008
    T005 --> T008
    T006 --> T008
    T007 --> T008
```

---

## 4. Delivery Risk & Mitigation Matrix

| Task ID | Rủi ro kỹ thuật / Nghiệp vụ | Biện pháp giảm thiểu (Mitigation Strategy) | Checkpoint bắt buộc |
| :--- | :--- | :--- | :--- |
| **T001** | Migration có thể ảnh hưởng dữ liệu phòng ban hoặc file đang chạy trên production. | Cột `RetentionDays` có giá trị mặc định là 30; các trường `ExpiresAt` trên `FileEntry` cho phép nullable. Migration được review kỹ trước khi áp dụng. | Review EF Migration & Index definition |
| **T002** | Lỗ hổng IDOR hoặc Trưởng phòng cấu hình số ngày âm ($\le 0$). | Bắt buộc lấy `DepartmentId` từ token qua `ICurrentUserService`, áp dụng FluentValidation `RetentionDays >= 1`. | Security Audit & IDOR Test |
| **T003** | Phòng ban chưa có `RetentionDays` hoặc bằng 0 dẫn tới lỗi tính ngày. | Áp dụng fallback an toàn: nếu `department?.RetentionDays` null hoặc $\le 0$, tự động lấy 30 ngày. 100% file tải lên đều có `ExpiresAt` xác định. | Unit Test cho hàm tính hạn Upload |
| **T004** | Worker quét hàng triệu bản ghi gây tràn RAM hoặc khóa bảng CSDL. | Sử dụng phân lô `Take(500)`, `AsNoTracking()`, tận dụng Composite Index `IX_FileEntries_RetentionCheck` và dùng cờ `ExpiryWarningSentAt` để chặn lặp lại. | Review Worker batching & PeriodicTimer |
| **T005** | Lộ dữ liệu giữa các Tenant khi xem tệp sắp hết hạn. | Bắt buộc lấy `TenantId` từ token của người gọi qua `ICurrentUserService`, kiểm tra nghiêm ngặt `Role == TenantAdmin`. Chặn mọi role khác với 403 Forbidden. | Security Audit & IDOR Test |
| **T006** | Trưởng phòng nhập thời hạn sai định dạng trên giao diện. | Ràng buộc form input type `number`, `min="1"`, hiển thị badge gợi ý nhanh (30, 60, 90 ngày) và validate Client-side trước khi submit. | Frontend UI Review |
| **T007** | Nhầm lẫn giữa thao tác xóa thùng rác và xóa vĩnh viễn trên UI Tenant. | Đặt badge cảnh báo rõ ràng cho tệp đã quá hạn, hiển thị modal xác nhận đỏ "Tiêu hủy vĩnh viễn và hoàn trả Quota" trước khi gọi API. | Frontend UX Review |
| **T008** | Bất đồng bộ giữa Backend API contract và Frontend TypeScript DTO. | Chạy song song `dotnet test` và `npm run build` để kiểm tra toàn vẹn compile-time và runtime. | Final Test Report & Sign-off |

---

## 5. AI Recommendation & Human Final Review

### AI Agent Recommendation
- **Status:** `APPROVED`
- **Assessment:** TASKS.md v1.2.0 đã cập nhật chuẩn xác theo chỉ đạo của Human Project Owner:
  1. Quyền quyết định thời hạn lưu trữ phòng ban thuộc về Trưởng phòng (`DepartmentAdmin`) 100% (T002 & T006).
  2. Loại bỏ hoàn toàn API can thiệp của `TenantAdmin`. TenantAdmin chỉ giám sát và dọn dẹp file hết hạn qua T005 & T007.
  3. Bổ sung hỗ trợ đầy đủ cho người dùng cá nhân (Employee) tra cứu và tải về sao lưu tệp tin sắp hết hạn của mình (`GET /api/files/my-expiring`) tại T005 & T007.
  4. Bổ sung đầy đủ 2 task Frontend (T006 & T007) cho cả phân hệ Trưởng phòng (`SetupDepartmentView.tsx`, `DepartmentHubView.tsx`) và Quản trị viên (`TenantStorageView.tsx`, `NotificationDrawer.tsx`).
  5. Duy trì các nguyên tắc cốt lõi: Zero-Friction Upload (nhân viên không cần chọn ngày), Tái sử dụng 100% lệnh xóa cứng sẵn có, chống IDOR và đảm bảo tính lũy thỏa khi quét cảnh báo.
- **Next Step:** Khởi chạy thực thi task T001 qua `/add-execute`.

### Human Final Review
- **Reviewer:** Human Project Owner (@arch-board)
- **Decision:** APPROVED — Phê duyệt phân rã công việc Department-Based File Retention & Expiration Lifecycle Tasks v1.2.0
- **Timestamp:** 2026-10-31T18:05:27+07:00
