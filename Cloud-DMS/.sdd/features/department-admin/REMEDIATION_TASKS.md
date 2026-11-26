# TASKS: Khắc phục Toàn diện An ninh & Tối ưu Hiệu năng CSDL (REMEDIATION_TASKS.md)

- **Feature Slug:** `department-admin`
- **Module:** `Department Management & Employee Administration`
- **Version:** `2.0.0`
- **Plan Reference:** [REMEDIATION_PLAN.md](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.sdd/features/department-admin/REMEDIATION_PLAN.md) (v2.0.0 — `APPROVED`)
- **Review Reference:** [PERFORMANCE_REVIEW.md](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.sdd/features/department-admin/PERFORMANCE_REVIEW.md), [SECURITY_AUDIT.md](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.sdd/features/department-admin/SECURITY_AUDIT.md)
- **Codebase Benchmark:** [GetTrashFilesQuery.cs](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Application/Features/Files/Queries/GetTrashFiles/GetTrashFilesQuery.cs)
- **Status:** `PENDING HUMAN REVIEW`

---

## 1. Phân rã Danh mục Nhiệm vụ (Task Breakdown)

### Giai đoạn 1: Vá các Lỗ hổng An ninh Cấp bách (Security Hotfixes)

#### T101 — Khắc phục Lỗ hổng BOLA / IDOR trên API Nhật ký Hoạt động Phòng ban
- **Intent reference:** `REMEDIATION_PLAN.md` Mục 2 (`SEC-01`), `SECURITY_AUDIT.md` (`A01: BOLA/IDOR`)
- **Input and expected outcome:**
  - *Input:* `DepartmentLogsController` dùng policy `user.read`; `GetAuditLogsQueryHandler` không kiểm tra `callerRole == "Employee"` và không chặn `DepartmentAdmin` truyền `departmentId` khác.
  - *Outcome:* `DepartmentLogsController` đổi sang `[Authorize(Policy = "department.manage")]`; `GetAuditLogsQueryHandler` từ chối `Employee`, cưỡng chế `effectiveDepartmentId = callerDeptId` đối với `DepartmentAdmin`, từ chối request nếu `request.DepartmentId != callerDeptId`.
- **Layer and file boundary:**
  - `Cloud-DMS/src/CleanArchCqrs.API/Controllers/Department/DepartmentLogsController.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Application/Features/SystemAdmin/Queries/GetAuditLogs/GetAuditLogsQuery.cs`
- **Owner and dependencies:** AI Agent / Senior Backend Engineer; `blockedBy`: none
- **Estimated effort:** 30 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet build "Cloud-DMS/src/CleanArchCqrs.API/CleanArchCqrs.API.csproj"
  ```
- **Scope category:** `permission/security`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** Bảo toàn contract API hiện tại; tăng cường chốt chặn RBAC.
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

#### T102 — Bổ sung Quy tắc Kiểm tra Độ phức tạp Mật khẩu khi Tạo Nhân viên
- **Intent reference:** `REMEDIATION_PLAN.md` Mục 2 (`SEC-03`), `SECURITY_AUDIT.md` (`A04: Insecure Design`)
- **Input and expected outcome:**
  - *Input:* `CreateEmployeeCommandValidator.cs` bỏ trống validation cho `Password`, cho phép admin nhập mật khẩu cực yếu như "1", "123".
  - *Outcome:* Khi `request.Password` có giá trị, validator bắt buộc: tối thiểu 8 ký tự, chứa ít nhất 1 chữ hoa, 1 chữ thường, 1 chữ số và 1 ký tự đặc biệt.
- **Layer and file boundary:**
  - `Cloud-DMS/src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/CreateEmployee/CreateEmployeeCommandValidator.cs`
- **Owner and dependencies:** AI Agent / Backend Engineer; `blockedBy`: none
- **Estimated effort:** 20 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet build "Cloud-DMS/src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj"
  ```
- **Scope category:** `validation logic`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** Không đổi request schema; bổ sung guardrails an toàn.
- **High-risk review route:** `N/A`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

#### T103 — Nâng cấp Thuật toán Sinh Mã Kích hoạt Nhân viên sang CSPRNG 256-bit
- **Intent reference:** `REMEDIATION_PLAN.md` Mục 2 (`SEC-02`), Q1 Decision: Phương án A (CSPRNG 256-bit an toàn mật mã)
- **Input and expected outcome:**
  - *Input:* `CreateEmployeeCommandHandler` dùng `Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N")` (PRNG không an toàn mật mã).
  - *Outcome:* Thay thế bằng `Convert.ToHexString(RandomNumberGenerator.GetBytes(32))` (CSPRNG chuẩn .NET 8 với 256-bit entropy).
- **Layer and file boundary:**
  - `Cloud-DMS/src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/CreateEmployee/CreateEmployeeCommandHandler.cs`
- **Owner and dependencies:** AI Agent / Backend Engineer; `blockedBy`: none
- **Estimated effort:** 20 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet build "Cloud-DMS/src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj"
  ```
- **Scope category:** `crypto logic`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** Tương thích 100% với `ValidateInvitationQuery` và `AcceptInvitationCommand`.
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### Giai đoạn 2: Cấu trúc CSDL & EF Core Indexing (Schema & Migration)

#### T104 — Bổ sung DepartmentId vào AuditLog và Cấu hình Index cho CSDL
- **Intent reference:** `REMEDIATION_PLAN.md` Mục 4 (`PERF-02`, `PERF-03`), Q2 Decision: Phê duyệt Migration
- **Input and expected outcome:**
  - *Input:* `AuditLog.cs` thiếu `DepartmentId`; `UserStorageQuotaConfiguration.cs` thiếu Index đơn trên `DepartmentId`.
  - *Outcome:*
    - `AuditLog.cs` bổ sung `public Guid? DepartmentId { get; set; }` và `Department? Department`.
    - `AuditLogConfiguration.cs` cấu hình Index `IX_AuditLogs_TenantId_DepartmentId_CreatedAt`.
    - `UserStorageQuotaConfiguration.cs` bổ sung Index `IX_UserStorageQuotas_DepartmentId`.
- **Layer and file boundary:**
  - `Cloud-DMS/src/CleanArchCqrs.Domain/Entities/AuditLog.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/Persistence/Configurations/AuditLogConfiguration.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/Persistence/Configurations/UserStorageQuotaConfiguration.cs`
- **Owner and dependencies:** AI Agent / Senior Database Engineer; `blockedBy`: none
- **Estimated effort:** 35 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet build "Cloud-DMS/src/CleanArchCqrs.Infrastructure/CleanArchCqrs.Infrastructure.csproj"
  ```
- **Scope category:** `persistence schema mutation`
- **Human checkpoint:** `Architecture Review`
- **Shared contract and sync-back:** Cập nhật Entity Framework Model Snapshot.
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

#### T105 — Tạo EF Core Migration và Script SQL Backfill Dữ liệu Cũ
- **Intent reference:** `REMEDIATION_PLAN.md` Mục 4.2, 4.3 (`PERF-02`, `PERF-03`)
- **Input and expected outcome:**
  - *Input:* Model CSDL đã có cấu hình mới nhưng chưa có migration file và dữ liệu cũ `UserStorageQuotas.DepartmentId` đang bị `NULL`.
  - *Outcome:* Tạo migration `AddDepartmentAuditAndQuotaOptimization`; chuẩn bị migration script update `DepartmentId` từ `Users.DepartmentId` cho các bản ghi cũ.
- **Layer and file boundary:**
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/Migrations/`
- **Owner and dependencies:** AI Agent / Database Engineer; `blockedBy`: `T104`
- **Estimated effort:** 30 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet ef migrations list --project "Cloud-DMS/src/CleanArchCqrs.Infrastructure" --startup-project "Cloud-DMS/src/CleanArchCqrs.API"
  ```
- **Scope category:** `persistence schema mutation`
- **Human checkpoint:** `Architecture Review`
- **Shared contract and sync-back:** Migration đồng bộ CSDL MySQL.
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### Giai đoạn 3: Tối ưu Concurrency, Hiệu năng & Chuẩn hóa theo GetTrashFilesQuery.cs

#### T106 — Tối ưu AllocateUserStorageQuotaCommandHandler (Loại bỏ Deadlock, Dùng Index)
- **Intent reference:** `REMEDIATION_PLAN.md` Mục 3.1 (`PERF-01`, `PERF-02`), `PERFORMANCE_REVIEW.md` (`CRIT-02`, `CRIT-03`)
- **Input and expected outcome:**
  - *Input:* Handler dùng `IsolationLevel.Serializable` gây Next-Key Lock deadlock; bỏ quên gán `DepartmentId`; query tính tổng quota phải JOIN Users.
  - *Outcome:*
    - Hạ mức cô lập xuống `IsolationLevel.ReadCommitted`.
    - Gán bắt buộc `DepartmentId = department.Id` khi khởi tạo `UserStorageQuota`.
    - Sửa câu tính tổng thành `_context.UserStorageQuotas.Where(q => q.DepartmentId == department.Id ...).SumAsync(...)` (Index lookup).
    - Thêm `deadline.CancelAfter(TimeSpan.FromSeconds(10))` và `.AsNoTracking()` cho tiền kiểm tra.
- **Layer and file boundary:**
  - `Cloud-DMS/src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/AllocateUserStorageQuota/AllocateUserStorageQuotaCommandHandler.cs`
- **Owner and dependencies:** AI Agent / Backend Engineer; `blockedBy`: `T104`
- **Estimated effort:** 40 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet build "Cloud-DMS/src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj"
  ```
- **Scope category:** `business mutation`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** Giữ nguyên DTO contract; cải thiện throughput 10x và triệt tiêu deadlock.
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

#### T107 — Tối ưu CreateEmployeeCommandHandler (Bọc Transaction, Xóa Double Fetch)
- **Intent reference:** `REMEDIATION_PLAN.md` Mục 3.2 (`SEC-04`, `PERF-02`, `PERF-04`), `PERFORMANCE_REVIEW.md` (`WARN-01`)
- **Input and expected outcome:**
  - *Input:* Kiểm tra Quota và tạo User nằm ngoài Transaction; bỏ quên gán `DepartmentId`; query thứ 7 lặp lại sau SaveChanges để tạo DTO.
  - *Outcome:*
    - Bọc kiểm tra Quota và tạo User trong Transaction `ReadCommitted`.
    - Gán bắt buộc `DepartmentId = department.Id` cho `UserStorageQuota`.
    - Xóa bỏ hoàn toàn câu query thứ 7 (dòng 201-207), khởi tạo `UserDto` trực tiếp từ bộ nhớ RAM.
    - Thêm `deadline.CancelAfter(TimeSpan.FromSeconds(10))` và `.AsNoTracking()`.
- **Layer and file boundary:**
  - `Cloud-DMS/src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/CreateEmployee/CreateEmployeeCommandHandler.cs`
- **Owner and dependencies:** AI Agent / Backend Engineer; `blockedBy`: `T103`, `T104`
- **Estimated effort:** 35 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet build "Cloud-DMS/src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj"
  ```
- **Scope category:** `business mutation`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** Giảm 1 network roundtrip, bảo vệ ngân sách phòng ban trước race condition.
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

#### T108 — Tối ưu GetAuditLogsQuery (Loại bỏ N+1 Subquery Scan, Escape LIKE Wildcard)
- **Intent reference:** `REMEDIATION_PLAN.md` Mục 3.3 (`PERF-03`, `PERF-06`), chuẩn [GetTrashFilesQuery.cs: L55-56](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Application/Features/Files/Queries/GetTrashFiles/GetTrashFilesQuery.cs#L55-L56)
- **Input and expected outcome:**
  - *Input:* Lọc AuditLog phòng ban chứa mệnh đề `OR` với 2 câu `EXISTS` subquery; tìm kiếm chuỗi không escape `%`, `_`, `\`; thiếu timeout.
  - *Outcome:*
    - Khi lọc phòng ban, dùng trực tiếp `a.DepartmentId == deptId` (nhảy thẳng vào Index B-Tree).
    - Khi tìm kiếm, escape ký tự wildcard: `pattern = "%" + searchTerm.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%"` và dùng `EF.Functions.Like(..., pattern, "\\")`.
    - Thêm `deadline.CancelAfter(TimeSpan.FromSeconds(10))` và chặn integer overflow `(long)(PageNumber - 1) * PageSize`.
- **Layer and file boundary:**
  - `Cloud-DMS/src/CleanArchCqrs.Application/Features/SystemAdmin/Queries/GetAuditLogs/GetAuditLogsQuery.cs`
- **Owner and dependencies:** AI Agent / Backend Engineer; `blockedBy`: `T101`, `T104`
- **Estimated effort:** 45 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet build "Cloud-DMS/src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj"
  ```
- **Scope category:** `read query optimization`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** Giữ nguyên `AuditLogDto` contract; biến Full Table Scan thành O(log N) Index Scan.
- **High-risk review route:** `N/A`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

#### T109 — Tối ưu Read Queries Phòng ban (Gộp Query LINQ Join, Direct Projection, AsNoTracking)
- **Intent reference:** `REMEDIATION_PLAN.md` Mục 2.1 (`PERF-05`, `PERF-08`), chuẩn [GetTrashFilesQuery.cs](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Application/Features/Files/Queries/GetTrashFiles/GetTrashFilesQuery.cs)
- **Input and expected outcome:**
  - *Input:*
    - `GetDepartmentSetupInfoQueryHandler` chạy 2 query riêng biệt (`Users` và `Departments`) kèm Includes thừa.
    - `GetDepartmentUsersStorageQuotaQueryHandler` chạy 4 query tuần tự (`Departments`, `Users`, `UserStorageQuotas`, `FileEntries`) không có `.AsNoTracking()`.
    - `SetupDepartmentCommandHandler` nạp full entity kèm Includes.
  - *Outcome:*
    - `GetDepartmentSetupInfoQueryHandler`: Dùng 1 câu Direct Projection duy nhất chiếu thẳng DTO.
    - `GetDepartmentUsersStorageQuotaQueryHandler`: Gộp `Users` và `UserStorageQuotas` bằng LINQ Left Join, bổ sung `.AsNoTracking()` cho toàn bộ queries.
    - `SetupDepartmentCommandHandler`: Gán `auditLog.DepartmentId = department.Id`.
    - Bổ sung `deadline (10s)` cho toàn bộ các handler trên.
- **Layer and file boundary:**
  - `Cloud-DMS/src/CleanArchCqrs.Application/Features/DepartmentAdmin/Queries/GetDepartmentSetupInfo/GetDepartmentSetupInfoQueryHandler.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Application/Features/DepartmentAdmin/Queries/GetDepartmentUsersStorageQuota/GetDepartmentUsersStorageQuotaQueryHandler.cs`
  - `Cloud-DMS/src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/SetupDepartment/SetupDepartmentCommandHandler.cs`
- **Owner and dependencies:** AI Agent / Backend Engineer; `blockedBy`: `T104`
- **Estimated effort:** 45 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet build "Cloud-DMS/src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj"
  ```
- **Scope category:** `read query optimization`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** Giảm 50% số roundtrips DB; tiết kiệm RAM ChangeTracker.
- **High-risk review route:** `N/A`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### Giai đoạn 4: Kiểm tra & Nghiệm thu Toàn diện (Validation Gate)

#### T110 — Kiểm tra Biên dịch Giải pháp và Rà soát Chuẩn Git Governance
- **Intent reference:** `REMEDIATION_PLAN.md` Mục 6, Governance Constitution
- **Input and expected outcome:**
  - *Input:* Toàn bộ các thay đổi từ T101 đến T109 đã được áp dụng vào codebase.
  - *Outcome:* `dotnet build Cloud-DMS/Cloud-DMS.sln` đạt `0 Error, 0 Warning`; `/git-validate` trả về trạng thái `READY` không còn vi phạm policy.
- **Layer and file boundary:**
  - Toàn bộ solution `Cloud-DMS`
- **Owner and dependencies:** AI Agent / QA Lead; `blockedBy`: `T101`, `T102`, `T103`, `T104`, `T105`, `T106`, `T107`, `T108`, `T109`
- **Estimated effort:** 20 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet build "Cloud-DMS/Cloud-DMS.sln"
  ```
- **Scope category:** `none`
- **Human checkpoint:** `Architecture Review`
- **Shared contract and sync-back:** Xác nhận toàn vẹn kiến trúc Clean Architecture.
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

## 2. Bảng Tóm tắt Trạng thái và Lộ trình Thực thi

```
[Giai đoạn 1: Hotfixes An ninh]
  ├── T101: BOLA / IDOR tại DepartmentLogsController & GetAuditLogsQuery (30m)
  ├── T102: Password Complexity tại CreateEmployeeCommandValidator (20m)
  └── T103: CSPRNG 256-bit Token tại CreateEmployeeCommandHandler (20m)
         │
         ▼
[Giai đoạn 2: CSDL Schema & Migration]
  ├── T104: Bổ sung DepartmentId vào AuditLog & Index UserStorageQuotas (35m)
  └── T105: Sinh EF Core Migration & Script Backfill SQL (30m)
         │
         ▼
[Giai đoạn 3: Concurrency & Hiệu năng theo chuẩn GetTrashFilesQuery]
  ├── T106: ReadCommitted Quota + Direct Index Lookup (40m)
  ├── T107: Transaction + Gán DepartmentId + Xóa Double Fetch (35m)
  ├── T108: Sửa N+1 Subquery Scan + Escape Wildcard trong AuditLogs (45m)
  └── T109: LINQ Left Join + Direct Projection + Deadline 10s (45m)
         │
         ▼
[Giai đoạn 4: Nghiệm thu Toàn diện]
  └── T110: Solution Build & Git Validation Gate (20m)
```

---

## 3. DoD (Definition of Done) của Pha Phân rã Tasks

- [x] 100% các lỗ hổng từ [SECURITY_AUDIT.md](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.sdd/features/department-admin/SECURITY_AUDIT.md) và [PERFORMANCE_REVIEW.md](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.sdd/features/department-admin/PERFORMANCE_REVIEW.md) được ánh xạ vào từng Task nguyên tử, độc lập và kiểm định được.
- [x] Mỗi Task có đầy đủ 12 trường dữ liệu bắt buộc theo chuẩn SDD Phase 3 (`Intent`, `Boundary`, `Command`, `Readiness`, ...).
- [x] Sắp xếp thứ tự thực thi nghiêm ngặt (`blockedBy`), không có xung đột boundary.
- [x] Tích hợp đầy đủ 5 tiêu chuẩn kỹ thuật cao cấp từ [GetTrashFilesQuery.cs](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Application/Features/Files/Queries/GetTrashFiles/GetTrashFilesQuery.cs).

---

## 4. AI Recommendation & Human Final Review Gate

### AI Recommendation
- **Status:** `PENDING HUMAN REVIEW`
- **Đề xuất:** Bản phân rã nhiệm vụ [REMEDIATION_TASKS.md](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.sdd/features/department-admin/REMEDIATION_TASKS.md) v2.0.0 gồm 10 Tasks (T101–T110) được xây dựng bám sát 100% [REMEDIATION_PLAN.md](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.sdd/features/department-admin/REMEDIATION_PLAN.md) và [PERFORMANCE_REVIEW.md](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.sdd/features/department-admin/PERFORMANCE_REVIEW.md). Mỗi task đều có phạm vi file (boundary), lệnh kiểm định chính xác (`dotnet build`), phụ thuộc tuần tự (`blockedBy`) và tiêu chuẩn kỹ thuật tiệm cận [GetTrashFilesQuery.cs](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Application/Features/Files/Queries/GetTrashFiles/GetTrashFilesQuery.cs). Kính trình Human Reviewer xem xét và phê duyệt.

### Human Final Review
```text
AI RECOMMENDATION: PENDING HUMAN REVIEW
HUMAN DECISION REQUIRED: Phê duyệt bảng nhiệm vụ chi tiết REMEDIATION_TASKS.md v2.0.0 (10 Tasks: T101–T110) để tiến hành thực thi code.
Reviewer: <Human Reviewer>
Decision: PENDING
Timestamp: <YYYY-MM-DDTHH:mm:ss+07:00>
Notes: <Ý kiến chỉ đạo hoặc xác nhận APPROVED>
```
