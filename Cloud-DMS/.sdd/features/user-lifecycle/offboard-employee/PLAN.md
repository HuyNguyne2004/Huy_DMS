# SDD Phase 2: Architecture Plan — Offboard Employee & Data Handover (Phương án A: Read-Only Snapshot)

> Implementation follow-up (2026-11-01): [Folder-sharing integration](FOLDER-SHARING-INTEGRATION.md)
> supersedes the per-file `FileShare` insertion details below for future handovers with one inherited
> Viewer folder grant. The Read-Only Snapshot business policy and historical review record remain intact.

- **Feature Slug:** `offboard-employee`
- **Module:** `UserLifecycle`
- **Version:** `1.2.0`
- **Status:** `APPROVED`
- **Inherited Depth:** `DETAILED`
- **Spec Reference:** [SPEC.md](SPEC.md)
- **Context Reference:** [CONTEXT.md](CONTEXT.md)
- **Core Engine Reference:** `CleanArchCqrs.Application.Common.Interfaces.IDataHandoverEngine` (Đã hoàn thiện & 32/32 tests PASS)
- **Architecture Profile:** `.NET 8 / EF Core 8 / MySQL Clean Architecture + CQRS + MediatR + FluentValidation`
- **Performance & Security Reviewers:** `efcore-performance-reviewer` & `api-security-auditor` (Tối ưu hóa toàn diện)

---

## 1. Architectural Approach & Design Patterns

### 1.1. Mô hình "Vỏ riêng — Ruột chung" (Separation of Concerns & DRY)
Kiến trúc tuân thủ triệt để mô hình **"Vỏ riêng — Ruột chung"**:
- **Cỗ máy Ruột chung (`IDataHandoverEngine`):** Đã được hiện thực hoàn chỉnh và kiểm thử toàn diện tại `CleanArchCqrs.Infrastructure.Services.DataHandoverEngine`:
  - `RevokeUserAccessAsync(...)`: Khóa tài khoản (`IsActive = false`), tăng `AuthorizationVersion++`, thu hồi RefreshTokens, hủy upload session pending và giải phóng QuotaReservation.
  - `TransferUserAssetsAsync(...)`: Chuyển giao toàn bộ cây thư mục và file sang `DriveKind.DepartmentShared` (`DriveOwnerId = DepartmentId`), gom vào thư mục cô lập `[Bàn giao] {Tên nhân sự} - {yyyy-MM-dd}`, duyệt cây theo từng tầng (Level-by-level BFS chống N+1), bảo lưu liên kết chia sẻ nội bộ outgoing, thu hồi incoming shares, và phát sinh outbox event `DocumentPermissionsChanged`.
- **Lớp Vỏ Nghiệp vụ Riêng (`OffboardEmployeeCommandHandler`):**
  - Đóng vai trò là **Bộ điều phối nghiệp vụ mỏng (Thin Orchestrator)** cho cấp Nhân viên phòng ban:
    1. Kiểm tra thẩm quyền Caller: Phải là `DepartmentAdmin` trực tiếp (`Caller.DepartmentId == Employee.DepartmentId`) hoặc `TenantAdmin`.
    2. Chống IDOR và vi phạm ranh giới phòng ban / tổ chức.
    3. Xác thực điều kiện nhân viên nghỉ việc: Phải có vai trò `Employee`, đang `IsActive = true`.
    4. Xác định người tiếp nhận / kịch bản:
       - **Kịch bản 1 (Đồng nghiệp cùng phòng):** Kiểm tra `TargetUser` cùng phòng ban, giữ nguyên vai trò `Employee` (không thăng chức).
       - **Kịch bản 2 (Trưởng phòng Custody):** Chỉ định Trưởng phòng quản trị thư mục tại Kho chung.
       - **Kịch bản 3 (Mời nhân sự mới qua Gmail):** Tạo `User` mới (vai trò `Employee`, `IsActive = false`), sinh token mời 48 giờ bằng mật mã an toàn (`RandomNumberGenerator`) và gửi Gmail.
    5. Thu hồi 100% Quota cá nhân người cũ hoàn trả về **Quỹ phòng ban (`Department.StorageQuotaBytes`)** qua `QuotaAllocationService.TransferOwnerAsync`.
    6. Thiết lập quyền **Chỉ đọc (Read-Only Snapshot)** trên Thư mục Bàn giao cho người tiếp nhận (Phương án A) bằng việc sinh `FileShare(CanRead = true, CanWrite = false, CanDelete = false)`.
    7. Ghi nhận `AuditLog` loại `OFFBOARD_EMPLOYEE`.

---

## 2. Tối Ưu Hóa Hiệu Năng EF Core (`efcore-performance-reviewer`)

Dựa trên chuẩn hóa từ `efcore-performance-reviewer`, Handler áp dụng các pattern tối ưu sau:

1. **[ROUNDTRIP] Gộp truy vấn Preflight kiểm tra User (Single Roundtrip):**
   - Thay vì query 2 lần riêng biệt cho `employee` và `targetUser`, gộp vào 1 truy vấn `Where(u => u.Id == employeeId || u.Id == targetUserId)` nạp đồng thời cả 2 user cùng danh sách `UserRoles` và `Role`.
2. **[PROJ] Tận dụng `AsNoTracking()` cho các truy vấn kiểm tra tồn tại:**
   - Kiểm tra trùng email người mới: Dùng `_context.Users.AsNoTracking().AnyAsync(u => u.Email == normalizedEmail)`.
3. **[N+1] Bulk Insert cho quyền Chỉ đọc của Người tiếp nhận:**
   - Khi cấp quyền đọc các file bàn giao cho `targetUser` (đồng nghiệp), thực hiện bulk tạo `FileShare` theo lô (Chunk 200) thay vì lặp qua từng file gây N+1 query.
4. **[THIN HANDLER] Giữ Handler mỏng (Thin Handler Pattern):**
   - Handler chỉ điều phối các preflight checks và gọi các service chuyên trách (`_dataHandoverEngine`, `_quotaAllocationService`), không chứa vòng lặp CSDL phức tạp.
5. **[MEMORY] Tận dụng kết quả trả về từ `TransferAssetsResult`:**
   - Sử dụng trực tiếp `result.TransferredFilesCount`, `result.TransferredBytes`, `result.TransferredFoldersCount` do Core Engine đã tính toán in-memory, triệt tiêu hoàn toàn các lệnh `COUNT()` và `SUM()` phát sinh thêm.

---

## 3. Tối Ưu Hóa Bảo Mật API & OWASP (`api-security-auditor`)

Tuân thủ nghiêm ngặt chuẩn an ninh OWASP Top 10 và Architecture Profile:

1. **[A01 Broken Access Control / IDOR Prevention]:**
   - **SEC-01 (Cross-Tenant Guard):** Kiểm tra `caller.TenantId == request.TenantId` và `employee.TenantId == request.TenantId`. Nếu có sự sai lệch, lập tức ghi AuditLog `SecurityTamperingAttempt` và trả về `403 Forbidden`.
   - **SEC-02 (Cross-Department Guard):** Nếu caller là `DepartmentAdmin`, kiểm tra bắt buộc `caller.DepartmentId == employee.DepartmentId`. Từ chối `403 Forbidden` nếu thao tác chéo phòng ban.
   - **SEC-03 (Target Department Isolation):** Nếu `TargetUserId` là đồng nghiệp, bắt buộc `targetUser.DepartmentId == employee.DepartmentId`.
   - **SEC-04 (Role Integrity):** Tuyệt đối không thăng chức `TargetUser` lên `DepartmentAdmin`; giữ nguyên `UserRoles` hiện có. Cấm offboard tài khoản mang role `DepartmentAdmin` hoặc `TenantAdmin` qua endpoint này (buộc dùng endpoint offboard Trưởng phòng).
   - **SEC-05 (Self-Handover Guard):** Nghiêm cấm `EmployeeId == TargetUserId`.
2. **[A02 Cryptographic Failures & Zero-Day Revocation]:**
   - **SEC-06 (Tức thì 0 giây):** Tăng `employee.AuthorizationVersion++` trong transaction, ép middleware từ chối Access Token cũ ngay lập tức.
   - **SEC-07 (Crypto Token 48h):** Token mời nhân viên mới sử dụng chuỗi ngẫu nhiên mật mã 64 ký tự hex (`RandomNumberGenerator.GetBytes(32)`), không dùng chuỗi suy đoán được, thời hạn chính xác 48 giờ.
3. **[A03 Injection & Input Sanitization]:**
   - **SEC-08:** `HandoverReason` bị giới hạn tối đa 500 ký tự; `NewEmployeeEmail` được chuẩn hóa (`Trim().ToLowerInvariant()`) và kiểm tra regex RFC 5322.
4. **[A04 Insecure Design / Anti-Abuse (EARS-24 - Phương án A)]:**
   - **SEC-09 (Read-Only Snapshot Enforcement):**
     - Thư mục Bàn giao đặt trong `DriveKind.DepartmentShared`. Theo kiến trúc phân quyền của `DriveAccessService.EnsureCanManageAsync`, nhân viên thường (`Employee`) không có quyền Manage trên `DepartmentShared`.
     - Người tiếp nhận chỉ nhận quyền `FileShare(CanRead = true, CanWrite = false, CanDelete = false)`.
     - Khi người tiếp nhận cố tình gửi lệnh Upload tệp hoặc sửa xóa vào Thư mục Bàn giao, hệ thống chặn đứng với mã lỗi `403 Forbidden` (`EARS-24`).
     - Người tiếp nhận muốn làm tiếp bắt buộc phải Sao chép (Copy) sang Kho cá nhân (`DriveKind.Personal`) của mình (lúc này mới tính Quota cá nhân người tiếp nhận).
5. **[A09 Logging & Audit Failures]:**
   - **SEC-10:** Ghi nhận `AuditLog` chi tiết: Action = `OFFBOARD_EMPLOYEE`, ghi rõ Caller, Employee bị khóa, Target nhận bàn giao, kịch bản bàn giao, số files, số bytes, và lý do bàn giao.

---

## 4. REQ-to-Component Mapping

| Requirement (SPEC EARS) | Trách nhiệm Component | File thực thi theo Clean Architecture |
| :--- | :--- | :--- |
| **EARS-01, 02, 03, 04** (Zero-Day Revocation & Cleanup) | `IDataHandoverEngine.RevokeUserAccessAsync` | `CleanArchCqrs.Application/Common/Interfaces/IDataHandoverEngine.cs`<br/>`CleanArchCqrs.Infrastructure/Services/DataHandoverEngine.cs` |
| **EARS-05, 06, 07, 08** (Bàn giao về Kho chung & Bảo lưu Shares) | `IDataHandoverEngine.TransferUserAssetsAsync` | `CleanArchCqrs.Application/Common/Interfaces/IDataHandoverEngine.cs`<br/>`CleanArchCqrs.Infrastructure/Services/DataHandoverEngine.cs` |
| **EARS-10, 11** (Thu hồi Quota về Quỹ phòng ban, Bảo toàn Quota người nhận) | `QuotaAllocationService.TransferOwnerAsync` | `CleanArchCqrs.Application/Features/Quota/Services/QuotaAllocationService.cs` |
| **EARS-12, 13, 14** (3 Kịch bản tiếp nhận & Phân quyền Read-only) | `OffboardEmployeeCommandHandler` | `CleanArchCqrs.Application/Features/UserLifecycle/Commands/OffboardEmployee/OffboardEmployeeCommandHandler.cs` |
| **EARS-16 -> 23** (Validation & Security Guards) | `OffboardEmployeeCommandValidator` & Handler Preflights | `CleanArchCqrs.Application/Features/UserLifecycle/Commands/OffboardEmployee/OffboardEmployeeCommandValidator.cs` |
| **EARS-24** (Chặn Ghi vào Thư mục Bàn giao Chỉ đọc - Phương án A) | `DriveAccessService` & `UploadFileCommandHandler` | `CleanArchCqrs.Application/Features/Drive/Services/DriveAccessService.cs` |
| **EARS-15** (Audit Trail) | `AuditLog` persistence trong Handler transaction | `CleanArchCqrs.Application/Features/UserLifecycle/Commands/OffboardEmployee/OffboardEmployeeCommandHandler.cs` |
| **API Endpoints** | Controller Endpoints | `CleanArchCqrs.API/Controllers/Department/DepartmentEmployeesController.cs`<br/>`CleanArchCqrs.API/Controllers/Tenant/TenantEmployeesController.cs` |

---

## 5. Data Flow Diagram (Sau Tối Ưu Hóa)

```mermaid
sequenceDiagram
    autonumber
    actor Caller as DepartmentAdmin / TenantAdmin
    participant API as DepartmentEmployeesController
    participant Val as OffboardEmployeeCommandValidator
    participant Handler as OffboardEmployeeCommandHandler
    participant Engine as IDataHandoverEngine
    participant QuotaSvc as QuotaAllocationService
    participant DB as MySQL Database (DbContext)
    participant Email as IEmailService

    Caller->>API: POST /api/department/employees/offboard (Payload)
    API->>Val: Validate request parameters (XOR target, email format, reason length)
    Val-->>API: Validation OK
    API->>Handler: MediatR.Send(OffboardEmployeeCommand)

    rect rgb(245, 248, 255)
    note over Handler, DB: Transaction IsolationLevel.ReadCommitted
    Handler->>DB: Single Preflight Query: Nạp đồng thời Employee & TargetUser (gộp 1 roundtrip)
    Handler->>Handler: Validate IDOR, Tenant, Department, Role (chống Privilege Escalation)
    
    Handler->>Engine: 1. RevokeUserAccessAsync(employeeId)
    Engine->>DB: IsActive = false, AuthVersion++, xóa Tokens, abort sessions, release reservations
    
    Handler->>QuotaSvc: 2. Thu hồi Quota cá nhân người cũ về Quỹ phòng ban
    QuotaSvc->>DB: TransferOwnerAsync(sourceUserId -> null, Quota phòng ban hồi phục)
    
    Handler->>Engine: 3. TransferUserAssetsAsync(DestinationDriveKind.DepartmentShared, deptId)
    Engine->>DB: Tạo [Bàn giao]..., Level-by-level update DriveKind/DriveOwnerId, Outbox events
    
    opt Nếu kịch bản là Đồng nghiệp (Kịch bản 1)
    Handler->>DB: Bulk insert FileShare(CanRead=true, CanWrite=false) cho TargetUser (Chunk 200)
    end

    opt Nếu mời nhân sự mới qua Gmail (Kịch bản 3)
    Handler->>DB: Insert User mới (Employee, IsActive=false) & InvitationToken (Crypto 48h)
    end

    Handler->>DB: 4. Ghi AuditLog ("OFFBOARD_EMPLOYEE")
    Handler->>DB: Commit Transaction
    end

    opt Post-Commit External Action
    Handler->>Email: Gửi Gmail kích hoạt tài khoản 48h (Non-blocking)
    end

    Handler-->>API: Result.Success(OffboardEmployeeResultDto)
    API-->>Caller: 200 OK (Chi tiết bàn giao Kho chung & Quota đã hoàn trả)
```

---

## 6. Verification & Test Plan

| Test Case | Mục tiêu kiểm chứng | Exact Command |
| :--- | :--- | :--- |
| **Kịch bản 1: Đồng nghiệp cùng phòng** | Bàn giao vào Kho chung, quyền Read-only qua FileShare, Quota người cũ về Quỹ phòng ban, role không đổi | `dotnet test --filter "FullyQualifiedName~OffboardEmployeeCommandHandlerTests.Handover_To_Colleague"` |
| **Kịch bản 2: Trưởng phòng Custody** | Bàn giao vào Kho chung, Trưởng phòng quản lý, kho cá nhân Trưởng phòng sạch sẽ | `dotnet test --filter "FullyQualifiedName~OffboardEmployeeCommandHandlerTests.Handover_To_DepartmentAdmin"` |
| **Kịch bản 3: Mời người mới qua Gmail** | Tạo tài khoản Employee mới, sinh token crypto 48h, gửi email | `dotnet test --filter "FullyQualifiedName~OffboardEmployeeCommandHandlerTests.Invite_New_Employee"` |
| **EARS-24: Chặn Ghi Thư mục Bàn giao** | Thử Upload vào Thư mục Bàn giao bị từ chối 403 Forbidden | `dotnet test --filter "FullyQualifiedName~OffboardEmployeeSecurityTests.Write_To_Handover_Folder_Forbidden"` |
| **Security IDOR & Cross-Dept** | Chặn thao tác chéo phòng ban / chéo tenant (403 Forbidden) | `dotnet test --filter "FullyQualifiedName~OffboardEmployeeSecurityTests.CrossDepartment_Forbidden"` |
| **Regression Suite** | Đảm bảo 100% các bài test hiện có (bao gồm 32 tests DataHandoverEngine & OffboardDeptAdmin) tiếp tục PASS | `dotnet test --filter "FullyQualifiedName~DataHandoverEngine|FullyQualifiedName~Offboard"` |

---

## 7. AI Recommendation và Human Final Review

### AI Recommendation
- **Status:** `APPROVED`
- **Đề xuất:** Kế hoạch kiến trúc PLAN.md v1.2.0 đã được tối ưu hóa sâu bởi `efcore-performance-reviewer` (gộp query preflight, bulk insert FileShare, thin handler) và `api-security-auditor` (chống IDOR, Zero-Day Revocation tức thì, mật mã hóa token 48h, và chặn ghi EARS-24 theo Phương án A).

### Human Final Review
- **Status:** `APPROVED`
- **Reviewer:** Authorized Human Reviewer (Project Owner)
- **Decision:** APPROVED
- **Reviewed At:** 2026-10-30T13:00:00Z
- **Notes / Adjustments:** Đã phê duyệt tối ưu hóa hiệu năng và bảo mật.
