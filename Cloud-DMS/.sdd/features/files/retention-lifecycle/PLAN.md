# SDD Phase 2: Architecture Planning — Department-Based File Retention & Expiration Lifecycle (PLAN.md)

- **Feature Slug:** `files/retention-lifecycle`
- **Module:** `Core Document Management / Storage Subsystem`
- **Version:** `1.2.0`
- **Status:** `APPROVED`
- **Spec Reference:** `SPEC.md` (v1.2.0 — `APPROVED`)
- **Spec Depth Baseline:** `DETAILED`
- **Risk Posture:** `HIGH`
- **Review Route:** `Architecture & Security Review Mandatory`
- **Decision Owner:** Tech Lead & Security Lead (@arch-board)

---

## 1. Architecture Profile Reference & Bindings

- **Runtime & Framework:** .NET 8.0, C# 12, ASP.NET Core Web API
- **Persistence:** Entity Framework Core 8.0, Pomelo MySQL Provider
- **Design Pattern:** Clean Architecture, CQRS (MediatR), Result Pattern, Atomic Batch Update, Background Worker
- **Frontend Workspace:** React 18, TypeScript, Vite, Tailwind CSS (`Cloud-DMS-FE/`)
- **Solution & Assemblies:**
  - `Cloud-DMS/dotnet-clean-architecture-cqrs-starter.sln`
  - `src/CleanArchCqrs.Domain/` (Enterprise Entities & Value Objects)
  - `src/CleanArchCqrs.Application/` (CQRS Handlers, Behaviors, DTOs, FluentValidation)
  - `src/CleanArchCqrs.Infrastructure/` (EF Core Migrations, DB Configurations, Background Workers)
  - `src/CleanArchCqrs.API/` (Controllers, Route Policies, Filters)
  - `Cloud-DMS-FE/src/` (Department Admin Views, Tenant Storage Views, Notification Drawer)
- **Gate Status:** `PASSED` (Tất cả binding về HTTP, Persistence, Validation, Test harness đã được xác thực trong Architecture Profile).

---

## 2. Architectural Approach

Kế hoạch kiến trúc được xây dựng bám sát chỉ đạo của Human Project Owner theo nguyên tắc **KISS (Keep It Simple, Stupid)**, **DRY (Don't Repeat Yourself)** và **Clean Architecture**:

1. **Department-Autonomous Retention Policy (Quyền tự quyết thuộc về Trưởng phòng 100%):**
   - **Trưởng phòng (`DepartmentAdmin`):**
     - Bắt buộc thiết lập số ngày lưu trữ (`RetentionDays >= 1`, mặc định 30 ngày) ngay khi tự khởi tạo phòng ban (`POST /api/department/setup`).
     - Toàn quyền xem và điều chỉnh `RetentionDays` của chính phòng ban mình bất kỳ lúc nào qua lệnh `PUT /api/department/retention-policy` (`SetOwnDepartmentRetentionPolicyCommand`).
   - **Quản trị viên tổ chức (`TenantAdmin`):**
     - Giám sát hạn mức Quota tổng thể và rà soát các tệp tin sắp/đã hết hạn trong tổ chức để dọn dẹp dung lượng.
     - **Hoàn toàn không can thiệp hoặc ghi đè thời hạn lưu trữ của các phòng ban** (tôn trọng quyền tự quyết nghiệp vụ của Trưởng phòng).
2. **Department-Driven Retention Ingestion (Zero-Friction Upload):**
   - Giữ nguyên 100% giao diện và payload Client của lệnh Upload (`UploadFileCommand` và `BeginMultipartUploadCommand`). Nhân viên không cần và không được chọn ngày hết hạn thủ công.
   - Tại tầng Application, Handler tra cứu phòng ban sở hữu của tệp tin (`owningDepartmentId = fileEntry.OwningDepartmentId ?? user.DepartmentId`) và tự động gán:
     $$\text{fileEntry.ExpiresAt} = \text{DateTimeOffset.UtcNow.AddDays(department?.RetentionDays > 0 ? department.RetentionDays : 30)}$$
     $$\text{fileEntry.ExpiryWarningSentAt} = \text{null}$$
   - Đảm bảo 100% tệp tin trên hệ thống đều có mốc hết hạn xác định.
3. **Dual-Channel Background Notification (Worker Pattern):**
   - Bổ sung `FileRetentionMonitoringWorker` (kế thừa `BackgroundService`) chạy định kỳ lúc 02:00 AM UTC hàng ngày.
   - Ngưỡng cảnh báo trước (mặc định 7 ngày) được cấu hình tập trung trong `appsettings.json` (`RetentionSettings:WarningDaysBeforeExpiry = 7`), **giữ nguyên 100% bảng `Tenants` không thêm cột**.
   - Phân chia 2 luồng thông báo độc lập:
     - **Nhân viên (Owner):** Nhận thông báo cá nhân nhắc nhở tải tệp tin về máy tính cá nhân để sao lưu (Download/Backup).
     - **TenantAdmin:** Nhận duy nhất 01 thông báo Quota tổng hợp (Notification Aggregation) để chủ động rà soát dọn dẹp.
4. **Tenant-Exclusive Expiring Dashboard & Tái Sử Dụng Xóa Cứng (`PermanentDelete`):**
   - **Xem danh sách:** Cung cấp Query `GetExpiringFilesQuery` (`GET /api/files/expiring`) dành riêng cho `TenantAdmin` (chặn `Employee`, `DepartmentAdmin` với HTTP `403 Forbidden`).
   - **Xóa tệp tin hết hạn:** **Tái sử dụng 100% endpoint xóa cứng có sẵn** trong hệ thống:
     $$\text{DELETE } /api/files/\{id\}/permanent \longrightarrow \text{PermanentDeleteFileCommand}$$
     File hết hạn lập tức chuyển sang `FileLifecycle.Purging`, được tiêu hủy vật lý trên Cloud Storage và **hoàn trả Quota ngay lập tức** qua `UploadQuota.ReleaseAsync`.
5. **User My-Expiring Dashboard & Backup Access (Quyền xem tệp sắp hết hạn cá nhân):**
   - Cung cấp Query `GetMyExpiringFilesQuery` (`GET /api/files/my-expiring`) cho phép mọi người dùng cá nhân (Employee) tra cứu các file sắp hết hạn của chính mình (`OwnerId == currentUserId`), chủ động tải file dự phòng về máy tính cá nhân hoặc chuyển vào thùng rác.
6. **Đồng Bộ Giao Diện Người Dùng (Full-Stack Frontend Integration):**
   - Giao diện Trưởng phòng: Nhập `retentionDays` trong [SetupDepartmentView.tsx](file:///d:/Ky%209/DoAn_2/Cloud-DMS-FE/src/features/department-admin/views/SetupDepartmentView.tsx) và thẻ cài đặt phòng ban tại `DepartmentHubView.tsx`.
   - Giao diện Quản trị viên: Tab tệp sắp hết hạn trong [TenantStorageView.tsx](file:///d:/Ky%209/DoAn_2/Cloud-DMS-FE/src/features/tenants/views/TenantStorageView.tsx) có phân trang, bộ lọc và nút Xóa vĩnh viễn.
   - Giao diện Người dùng cá nhân: Tab "Tệp sắp hết hạn" trong User Portal ([StorageView.tsx](file:///d:/Ky%209/DoAn_2/Cloud-DMS-FE/src/features/user/views/StorageView.tsx) / `DriveView.tsx`) kèm nút Tải về sao lưu (Download backup) và nút Xóa vào Thùng rác.
   - Giao diện Thông báo: [NotificationDrawer.tsx](file:///d:/Ky%209/DoAn_2/Cloud-DMS-FE/src/layouts/NotificationDrawer.tsx) hiển thị thông báo nhắc tải backup và dọn Quota.

---

## 3. REQ-to-Component Mapping & Layering

### 3.1 Ma trận Requirement sang Component

| Requirement Code | Nội dung yêu cầu | Layer kiến trúc | Component / File phụ trách | State-Change Category | Checkpoint |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **REQ-RET-01 -> 05** | Trưởng phòng tự cấu hình `RetentionDays` phòng ban | Application / Interface | `SetOwnDepartmentRetentionPolicyCommand.cs`<br/>`DepartmentSetupController.cs` | `persistence schema/business-data mutation` | Review IDOR & Policy |
| **REQ-RET-06 -> 09** | Tự động gán `ExpiresAt` khi upload file | Application | `UploadFileCommandHandler.cs`<br/>`MultipartUploadService.cs` | `persistence schema/business-data mutation` | Test auto-assignment |
| **REQ-RET-10 -> 14** | Worker quét nền phát sinh thông báo kép | Infrastructure / Domain | `FileRetentionMonitoringWorker.cs`<br/>`DependencyInjection.cs` | `background-service-addition` | Review batch & cron |
| **REQ-RET-15 -> 18** | TenantAdmin truy vấn danh sách file hết hạn | Application / API | `GetExpiringFilesQueryHandler.cs`<br/>`FilesController.cs` | `none (read-only query)` | Review Multi-Tenant isolation |
| **REQ-RET-22, 23** | Người dùng cá nhân xem tệp sắp hết hạn của mình | Application / API | `GetMyExpiringFilesQueryHandler.cs`<br/>`FilesController.cs` | `none (read-only query)` | Review OwnerId isolation |
| **REQ-RET-19 -> 21** | Xóa cứng tệp tin hết hạn & hoàn Quota | Application / Infra | `PermanentDeleteFileCommandHandler.cs` *(Đã có)* | `external/irreversible side effect` | Tái sử dụng 100% |

### 3.2 Chi tiết Component theo Layer Clean Architecture

```mermaid
graph TD
    subgraph Interface_Layer [Interface Layer - API Controllers]
        C_DEPT["DepartmentSetupController\n(POST /api/department/setup\nPUT /api/department/retention-policy)"]
        C_FILES["FilesController\n(GET /api/files/expiring)"]
        C_DEL["FilesController\n(DELETE /api/files/{id}/permanent - TÁI SỬ DỤNG)"]
    end

    subgraph Application_Layer [Application Layer - CQRS Commands & Queries]
        CMD_SETUP[SetupDepartmentCommandHandler]
        CMD_OWN_RET[SetOwnDepartmentRetentionPolicyCommandHandler]
        CMD_UPLOAD[UploadFileCommandHandler / MultipartUploadService]
        Q_EXPIRING[GetExpiringFilesQueryHandler]
        CMD_PERM_DEL[PermanentDeleteFileCommandHandler - ĐÃ CÓ SẴN]
        VAL[FluentValidation Pipeline]
    end

    subgraph Domain_Layer [Domain Layer - Entities]
        E_DEPT[Department Entity: RetentionDays]
        E_FILE[FileEntry Entity: ExpiresAt, ExpiryWarningSentAt]
        E_NOTIF[Notification Entity]
    end

    subgraph Infrastructure_Layer [Infrastructure Layer]
        W1[FileRetentionMonitoringWorker - Cron 02:00 AM UTC]
        DB[IApplicationDbContext - EF Core / MySQL]
        QOTA[UploadQuota - ReleaseAsync Hoàn Quota]
        STORAGE[IStorageService - Delete Cloud File]
    end

    subgraph Frontend_Layer [Cloud-DMS-FE - Presentation]
        FE_SETUP[SetupDepartmentView.tsx]
        FE_DEPT_MANAGE[DepartmentHubView / Retention Policy Card]
        FE_EXPIRING[TenantStorageView.tsx - Expiring Files Tab]
        FE_NOTIF[NotificationDrawer.tsx]
    end

    FE_SETUP -->|POST /api/department/setup| C_DEPT
    FE_DEPT_MANAGE -->|PUT /api/department/retention-policy| C_DEPT
    FE_EXPIRING -->|GET /api/files/expiring| C_FILES
    FE_EXPIRING -->|DELETE /api/files/{id}/permanent| C_DEL

    C_DEPT --> CMD_SETUP & CMD_OWN_RET
    C_FILES --> Q_EXPIRING
    C_DEL --> CMD_PERM_DEL

    CMD_SETUP & CMD_OWN_RET --> VAL --> DB
    CMD_UPLOAD & Q_EXPIRING --> VAL --> DB
    CMD_PERM_DEL --> DB & QOTA & STORAGE
    
    W1 -->|Daily Scan Batch 500| DB
    W1 -->|Insert Notifications| DB
```

---

## 4. Data Flow Chi Tiết

```mermaid
sequenceDiagram
    autonumber
    actor Lead as Trưởng phòng (DepartmentAdmin)
    actor User as Nhân viên (Employee)
    actor TA as Quản trị viên (TenantAdmin)
    participant SetupCtrl as DepartmentSetupController
    participant FilesCtrl as FilesController
    participant H_Upload as UploadFileCommandHandler
    participant W as FileRetentionMonitoringWorker
    participant DB as MySQL Database (EF Core)
    participant Cloud as Cloud Storage

    Note over Lead,DB: 1. TRƯỞNG PHÒNG THIẾT LẬP & ĐIỀU CHỈNH CHÍNH SÁCH LƯU TRỮ (100% QUYỀN)
    Lead->>SetupCtrl: POST /api/department/setup (kèm RetentionDays = 60)
    SetupCtrl->>DB: Khởi tạo Department (RetentionDays = 60)
    SetupCtrl-->>Lead: 200 OK (Phòng ban hoàn tất khởi tạo)

    opt Trưởng phòng cập nhật bất kỳ lúc nào
        Lead->>SetupCtrl: PUT /api/department/retention-policy (RetentionDays = 45)
        SetupCtrl->>DB: Cập nhật Department.RetentionDays = 45 & AuditLog
        SetupCtrl-->>Lead: 200 OK
    end

    Note over User,H_Upload: 2. TẢI TỆP TIN - TỰ ĐỘNG GÁN HẠN THEO PHÒNG BAN
    User->>FilesCtrl: POST /api/files/upload (Form upload bình thường)
    FilesCtrl->>H_Upload: UploadFileCommand
    H_Upload->>DB: Lấy department.RetentionDays (45 ngày)
    H_Upload->>H_Upload: Tính ExpiresAt = UtcNow + 45 ngày
    H_Upload->>DB: Lưu FileEntry (ExpiresAt, ExpiryWarningSentAt = null)
    H_Upload-->>User: 200 OK

    Note over W,DB: 3. QUÉT NỀN ĐỊNH KỲ & CẢNH BÁO KÉP (02:00 AM UTC)
    loop Quét định kỳ hàng ngày lúc 02:00 AM UTC
        W->>DB: Quét file sắp hết hạn (<= 7 ngày & ExpiryWarningSentAt == null)
        W->>DB: Bắn Notification nhắc sao lưu cho User (Owner)
        W->>DB: Bắn Notification tổng hợp Quota cho TenantAdmin
        W->>DB: Cập nhật ExpiryWarningSentAt = UtcNow
    end

    Note over TA,Cloud: 4. TENANTADMIN RÀ SOÁT & DỌN DẸP QUOTA
    TA->>FilesCtrl: GET /api/files/expiring?daysThreshold=7
    FilesCtrl->>DB: Query danh sách file sắp hết hạn theo TenantId
    DB-->>TA: Danh sách ExpiringFileDto
    TA->>FilesCtrl: DELETE /api/files/{id}/permanent (Xóa cứng)
    FilesCtrl->>Cloud: Tiêu hủy file vật lý
    FilesCtrl->>DB: Hoàn trả dung lượng Quota ngay lập tức
    FilesCtrl-->>TA: 200 OK (Quota đã được giải phóng)
```

---

## 5. State-Change Classification & Shared-Contract Impact

### 5.1 Phân loại Thay đổi Trạng thái (State-Change Classification)

| Thành phần / Luồng | Danh mục thay đổi (Category) | Rủi ro | Checkpoint bắt buộc |
| :--- | :--- | :--- | :--- |
| **Migration CSDL** | `persistence schema change` | Cột mới trên `Departments` và `FileEntries` | Review EF Core Migration script |
| **Setup & Update Retention** | `business-data mutation` | Trưởng phòng nhập sai số ngày hoặc IDOR | Validation `RetentionDays >= 1` & Token DepartmentId |
| **Commit Upload File** | `business-data mutation` | Gán sai mốc `ExpiresAt` | Unit test tính ngày upload |
| **Worker Quét Cảnh Báo** | `background-service-addition` | Tràn RAM hoặc lặp thông báo | PeriodicTimer, Batch 500, cờ `ExpiryWarningSentAt` |
| **Xóa Vĩnh Viễn File** | `external/irreversible side effect` | Mất dữ liệu không thể hoàn tác | Tái sử dụng 100% lệnh `PermanentDeleteFileCommand` |

### 5.2 Tác động Hợp đồng Dùng chung (Shared-Contract Impact)

- **`DepartmentDto`:** Bổ sung trường `public int RetentionDays { get; set; } = 30;` (Tương thích ngược 100%, không phá vỡ Client hiện tại).
- **`SetupDepartmentCommand`:** Bổ sung trường `public int RetentionDays { get; init; }` (Bắt buộc nhập $> 0$ khi Trưởng phòng thiết lập phòng ban).
- **Bảng `Tenants`:** Giữ nguyên 100%, không phát sinh bất kỳ thay đổi schema nào.

---

## 6. Consistency Map & Verification

| Requirement Code | Plan Component | Expected Task | Exact Verification Command | Trace / Test Evidence | Post-Code Review Trigger |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **REQ-RET-07, 09** | Schema & Migration | **T001** | `dotnet build Cloud-DMS/src/CleanArchCqrs.Infrastructure/CleanArchCqrs.Infrastructure.csproj` | Migration `AddFileRetentionSubsystem` | DB Review |
| **REQ-RET-01 -> 05** | Setup & Update Policy | **T002** | `dotnet build Cloud-DMS/src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj`<br/>`dotnet build Cloud-DMS/src/CleanArchCqrs.API/CleanArchCqrs.API.csproj` | Unit tests cho `SetOwnDepartmentRetentionPolicy` | Security Review |
| **REQ-RET-06 -> 09** | Ingestion Assignment | **T003** | `dotnet build Cloud-DMS/src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj` | Test `UploadFileCommandHandler` gán đúng `ExpiresAt` | Code Review |
| **REQ-RET-10 -> 14** | Monitoring Worker | **T004** | `dotnet build Cloud-DMS/src/CleanArchCqrs.Infrastructure/CleanArchCqrs.Infrastructure.csproj` | Worker batch scan & Notification test | Arch Review |
| **REQ-RET-15 -> 18** | Expiring Query | **T005** | `dotnet build Cloud-DMS/src/CleanArchCqrs.API/CleanArchCqrs.API.csproj` | Test cô lập TenantId & chặn non-TenantAdmin 403 | Security Review |
| **REQ-RET-22, 23** | My Expiring Query | **T005** | `dotnet build Cloud-DMS/src/CleanArchCqrs.API/CleanArchCqrs.API.csproj` | Test cô lập OwnerId == currentUserId | Security Review |
| **REQ-RET-01 -> 05** | FE Department View | **T006** | `npm --prefix Cloud-DMS-FE run build` | Build 0 lỗi, form setup & sửa retention hoạt động | UI Review |
| **REQ-RET-12, 15 -> 23** | FE Expiring & Notifications | **T007** | `npm --prefix Cloud-DMS-FE run build` | Build 0 lỗi, tab expiring Tenant/User & notification | UI Review |
| **REQ-RET-01 -> 21** | Full-Stack Validation | **T008** | `dotnet test Cloud-DMS/dotnet-clean-architecture-cqrs-starter.sln`<br/>`npm --prefix Cloud-DMS-FE run build` | 100% tests PASS, build sạch 0 lỗi | Final Sign-off |

---

## 7. Performance & Security Assessment (MANDATORY GATE)

Cross-check toàn diện kiến trúc với 4 skill audit chuyên biệt theo quy chuẩn `sdd-plan`:

### 7.1 EF Core Performance Risks ([/efcore-performance-reviewer](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.agents/skills/efcore-performance-reviewer/SKILL.md))
| Rule | Component | Risk | Mitigation | Spec Impact |
| :--- | :--- | :--- | :--- | :--- |
| **[N+1]** | `FileRetentionMonitoringWorker` | Quét file và truy cập navigation `f.Owner`, `f.OwningDepartment` gây ra N+1 query lặp. | Sử dụng phép chiếu `Select(f => new ExpiringFileInfo { ... })` trực tiếp từ gốc hoặc `Include()` có chủ đích kết hợp `AsNoTracking()`. | `REQ-RET-11`, `REQ-RET-12` |
| **[PAGE]** | `FileRetentionMonitoringWorker` & `GetExpiringFilesQuery` | Quét tập dữ liệu lớn không phân trang hoặc nhảy trang sâu gây timeout. | Worker chia lô cố định `Take(500)` có `OrderBy(f => f.ExpiresAt)`. API query áp dụng phân trang có chặn `PageSize <= 100`. | `REQ-RET-14`, `REQ-RET-18` |
| **[CAS]** | `FileRetentionMonitoringWorker` | Cập nhật `ExpiryWarningSentAt = UtcNow` cho 500 file tải từng entity gây lãng phí roundtrip. | Sử dụng lệnh cập nhật theo khối `ExecuteUpdateAsync` trong EF Core 8 để thực thi 1 câu lệnh duy nhất trên MySQL. | `REQ-RET-12` |
| **[PROJ]** | `GetExpiringFilesQueryHandler` | Load toàn bộ entity `FileEntry` nặng (chứa metadata/hash) lên RAM trước khi map sang DTO. | Dùng LINQ Projection `Select` chiếu thẳng sang `ExpiringFileDto`, chỉ lấy đúng các cột cần thiết cho hiển thị. | `REQ-RET-15` |
| **[ROUNDTRIP]** | `UploadFileCommandHandler` | Truy vấn lại thực thể `Department` nhiều lần trong luồng commit upload. | Tận dụng bản ghi Department đã load trong ngữ cảnh xác thực hoặc chỉ select cột `RetentionDays` qua `Select(d => d.RetentionDays)`. | `REQ-RET-06`, `REQ-RET-07` |

### 7.2 API Security Risks - OWASP ([/api-security-auditor](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.agents/skills/api-security-auditor/SKILL.md))
| OWASP | Endpoint / Adapter | Risk | Mitigation | Spec Impact |
| :--- | :--- | :--- | :--- | :--- |
| **[A01]** | `PUT /api/department/retention-policy` | Trưởng phòng cố tình sửa thời hạn của phòng ban khác (BOLA/IDOR). | **Không nhận DepartmentId từ Client body/route**. Handler tự động trích xuất `DepartmentId` từ Claims token của Trưởng phòng (`ICurrentUserService`). | `REQ-RET-01`, `REQ-RET-03` |
| **[A01]** | `GET /api/files/expiring` | Nhân viên hoặc Trưởng phòng đọc lén danh sách file hết hạn toàn tổ chức. | Bắt buộc kiểm tra Policy `tenant.admin` tại Controller và lọc cứng `f.TenantId == currentTenantId` trong Handler. Chặn 403 Forbidden đối với mọi role khác. | `REQ-RET-16` |
| **[A01]** | `GET /api/files/my-expiring` | Người dùng xem trộm các file sắp hết hạn của người dùng khác (BOLA/IDOR). | Handler trích xuất `currentUserId` từ Claims token và lọc cứng `OwnerId == currentUserId && TenantId == currentTenantId`. | `REQ-RET-22`, `REQ-RET-23` |
| **[A03]** | `PUT /api/department/retention-policy` & `POST /api/department/setup` | Client gửi số ngày lưu trữ âm hoặc số 0 gây sai lệch tính toán `ExpiresAt`. | FluentValidation chặn tại tầng Application: `RuleFor(x => x.RetentionDays).GreaterThan(0)`. | `REQ-RET-04` |
| **[A04]** | `FileRetentionMonitoringWorker` | Worker bị khởi động lại gây bắn trùng lặp thông báo nhiều lần trong ngày. | Điều kiện lọc bắt buộc kiểm tra `f.ExpiryWarningSentAt == null` và cập nhật nguyên tử mốc thời gian ngay sau khi phát thông báo. | `REQ-RET-11`, `REQ-RET-12` |

### 7.3 Persistence Performance Risks ([/sql-performance-tuner](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.agents/skills/sql-performance-tuner/SKILL.md))
| Rule | Adapter / Query | Risk | Mitigation | Spec Impact |
| :--- | :--- | :--- | :--- | :--- |
| **[INDEX]** | `FileEntries` Table Scan | Bảng `FileEntries` có hàng triệu dòng, worker quét `ExpiresAt` và `ExpiryWarningSentAt` gây Full Table Scan. | Bổ sung Composite Index: `IX_FileEntries_RetentionCheck` trên `(TenantId, Lifecycle, ExpiresAt, ExpiryWarningSentAt)` có bộ lọc `IsDeleted = 0`. | `NFR-PERF-01` |
| **[LOCK]** | `FileRetentionMonitoringWorker` | Quét dữ liệu lớn gây khóa bảng hoặc cản trở thao tác đọc/ghi file của người dùng. | Thực thi truy vấn với `AsNoTracking()`, chia nhỏ lô 500 records và thực hiện trong khung giờ thấp điểm (02:00 AM UTC). | `NFR-PERF-01` |
| **[ARCH-01]** | Data Access Boundary | Trộn lẫn logic điều phối thông báo với persistence query. | Tách biệt Worker (điều phối định kỳ) với Repository/DbContext query qua Application Interface. | `ARCH-01` |

### 7.4 Trust Boundary & Security Findings ([/security-audit](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.agents/skills/security-audit/SKILL.md))
| Boundary | Data Flow | Risk | Mitigation | Spec Impact |
| :--- | :--- | :--- | :--- | :--- |
| **Client -> API Boundary** | `PUT /api/department/retention-policy` | Untrusted external payload (tham số `RetentionDays`). | Pipeline Validation xác thực kiểu dữ liệu và chặn số nguyên không hợp lệ trước khi vào Domain logic. | `REQ-RET-04` |
| **Tenant Isolation Boundary** | `GET /api/files/expiring` | TenantAdmin cố gắng truy cập dữ liệu của Tenant khác. | Trích xuất `currentTenantId` từ Jwt Claims đã ký; không chấp nhận `TenantId` truyền từ Query params. | `NFR-SEC-01` |
| **Secret & Configuration** | `appsettings.json` | Rò rỉ thông tin cấu hình nhạy cảm. | `WarningDaysBeforeExpiry` là thông số số học thuần túy (mặc định 7), không chứa secret hay connection string. | `NFR-SEC-01` |

> **Gate Decision:** **`PASSED`** (Toàn bộ rủi ro kỹ thuật, hiệu năng và bảo mật đều có biện pháp giảm thiểu mitigation cụ thể và đã được tích hợp vào kiến trúc).

---

## 8. Dependencies & Execution Sequence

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

## 9. Technical Risks & Mitigations

1. **Hiệu năng quét dữ liệu lớn lúc 02:00 AM UTC:**
   - *Rủi ro:* Bảng `FileEntries` có hàng triệu bản ghi, quét tuần tự có thể gây chậm CSDL.
   - *Mitigation:* Sử dụng Composite Index `IX_FileEntries_RetentionCheck`, chia lô `Take(500)`, `AsNoTracking()` và dùng `ExecuteUpdateAsync` để cập nhật cờ `ExpiryWarningSentAt` nguyên tử.
2. **Nguy cơ can thiệp chéo phòng ban (BOLA/IDOR):**
   - *Rủi ro:* Trưởng phòng cố tình gửi ID phòng ban khác để đổi thời hạn lưu trữ.
   - *Mitigation:* Không nhận `DepartmentId` từ client body hay route. Trích xuất trực tiếp `departmentId` từ Claims token của người dùng qua `ICurrentUserService`.
3. **Tràn ngập thông báo (Notification Flooding):**
   - *Rủi ro:* Hàng ngàn file hết hạn cùng lúc gây nghẽn notification của TenantAdmin.
   - *Mitigation:* Worker áp dụng cơ chế Gom nhóm (Notification Aggregation) — chỉ bắn duy nhất 01 thông báo tổng hợp cho TenantAdmin trong chu kỳ quét ngày.

---

## 10. Questions for Human Reviewer & Resolved Dispositions

### Q1: Hiệu lực của việc thay đổi thời hạn lưu trữ đối với các tệp tin cũ
- **Điều chưa rõ:** Khi Trưởng phòng điều chỉnh `RetentionDays` (ví dụ từ 30 ngày lên 60 ngày), các tệp tin đã tải lên trước đó có cần được cập nhật lại `ExpiresAt` hay không?
- **Quyết định đã phê duyệt (Human Decision):** **CÓ — Đồng ý với nguyên tắc:** Chính sách mới **chỉ áp dụng cho các tệp tin được tải lên từ thời điểm sau khi đổi chính sách**. Các tệp tin cũ giữ nguyên mốc `ExpiresAt` đã gán ban đầu để bảo đảm tính ổn định của vòng đời tài liệu và tránh xáo trộn chu kỳ dọn dẹp.
- **Trạng thái:** `RESOLVED (APPROVED BY HUMAN)`

### Q2: Ràng buộc bắt buộc RetentionDays khi thiết lập phòng ban
- **Điều chưa rõ:** Giá trị mặc định khi phòng ban chưa từng được cấu hình hoặc phòng ban khuyết Trưởng phòng?
- **Quyết định đã phê duyệt (Human Decision):** **Trưởng phòng là người tự setup phòng ban nên không có trường hợp khuyết Trưởng phòng.**
  - `RetentionDays` là **tham số bắt buộc nhập (> 0)** trong lệnh `SetupDepartmentCommand` (`POST /api/department/setup`).
  - Giao diện `SetupDepartmentView.tsx` bắt buộc Trưởng phòng phải chọn/nhập số ngày lưu trữ (gợi ý mặc định 30 ngày, nhưng bắt buộc xác nhận giá trị $> 0$).
  - Migration CSDL đặt mặc định 30 ngày chỉ với mục đích duy nhất là backfill dữ liệu lịch sử trên môi trường dev/staging.
- **Trạng thái:** `RESOLVED (APPROVED BY HUMAN)`

---

## 11. AI Recommendation & Human Final Review

### AI Agent Recommendation
- **Status:** `APPROVED`
- **Assessment:** Kế hoạch kiến trúc PLAN.md v1.2.0 đã tuân thủ 100% các tiêu chuẩn của skill `/sdd-plan`:
  1. Hoàn thành toàn diện **Performance & Security Gate** với 4 bảng đánh giá chi tiết (EF Core, OWASP, SQL Performance, Trust Boundary).
  2. Quyền tự quyết thời hạn lưu trữ thuộc về Trưởng phòng (`DepartmentAdmin`) 100% qua `SetupDepartment` và `SetOwnDepartmentRetentionPolicy`.
  3. Lược bỏ hoàn toàn API can thiệp của `TenantAdmin`, giữ TenantAdmin ở vai trò giám sát Quota và xóa dọn dẹp file hết hạn.
  4. Bổ sung hỗ trợ đầy đủ cho người dùng cá nhân (Employee) tra cứu và tải về sao lưu tệp tin sắp hết hạn của mình (`GET /api/files/my-expiring`).
  5. Giải quyết dứt điểm 2 câu hỏi kỹ thuật trong mục `Questions for Human reviewer`.
  6. Đầy đủ ma trận Consistency Map, phân loại State-Change và đồ thị phụ thuộc 8 task Full-Stack.
- **Next Step:** Tiến hành thực thi các task trong `TASKS.md`.

### Human Final Review
- **Reviewer:** Human Project Owner (@arch-board)
- **Decision:** APPROVED — Phê duyệt kế hoạch kiến trúc Department-Based File Retention & Expiration Lifecycle Plan v1.2.0
- **Timestamp:** 2026-10-31T18:05:27+07:00
