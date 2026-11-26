# PLAN: Offboard Tenant Admin & Governance Handover (Vô hiệu hóa Quản trị viên Tổ chức & Chuyển giao Quyền Quản trị Tenant)

- **Feature Slug:** `offboard-tenant-admin` (alias: `offboard-tenant`)
- **Module:** `UserLifecycle` (phối hợp với phân hệ `SystemAdmin`)
- **Spec Version:** `1.0.0` (Status: `APPROVED & LOCKED`)
- **Status:** `APPROVED`
- **Spec Depth Baseline:** `DETAILED`
- **Methodology Profile:**
  - Depth: `DETAILED`
  - Risk Posture: `HIGH` (Bảo mật tài khoản cấp cao, tính liên tục của tổ chức trong Multi-Tenancy, bảo toàn Quota và phòng chống tấn công IDOR).
  - Review Route: `Architecture & Security Review Mandatory`
  - Decision Owner: Product Owner & Tech Lead (`@architecture-team`)

---

## 1. Architectural Approach & Layered Design

Áp dụng kiến trúc chuẩn **Clean Architecture + CQRS** qua **MediatR** và **Entity Framework Core 8**, tuân thủ nguyên tắc "Fix the Spec, not the Code", tách bạch rõ ràng giữa Pha 1 (Offboard) và Pha 2 (Bổ nhiệm sau giai đoạn khuyết Admin):

```mermaid
flowchart TD
    subgraph Client ["Interface Layer (CleanArchCqrs.API)"]
        API["TenantsController<br/>POST /api/admin/tenants/{tenantId}/offboard-admin<br/>[Authorize(Roles = 'SystemAdmin')]"]
    end

    subgraph App ["Application Layer (CleanArchCqrs.Application)"]
        Cmd["OffboardTenantAdminCommand"]
        Val["OffboardTenantAdminCommandValidator<br/>(FluentValidation)"]
        Handler["OffboardTenantAdminCommandHandler<br/>(Điều phối nghiệp vụ trong Atomic Transaction)"]
    end

    subgraph CoreServices ["Core Engines & Shared Services"]
        Engine["IDataHandoverEngine<br/>- RevokeUserAccessAsync()<br/>(Zero-Day Access Revocation)"]
        QuotaCanceller["IPendingQuotaRequestCanceller<br/>- CancelPendingForRequesterAsync()"]
        Email["IEmailService<br/>- SendTenantAdminInvitationAsync()<br/>(Chạy sau commit thành công)"]
    end

    subgraph Domain ["Domain Layer (CleanArchCqrs.Domain)"]
        EntityTenant["Tenant (Entity Extension)<br/>- IsInterimManaged<br/>- VacantAdminUserId<br/>- InterimManagedByUserId<br/>- InterimStartedAt"]
        EntityUser["User (Entity)<br/>- IsActive = false<br/>- TenantId = null (Detached)<br/>- AuthorizationVersion++"]
        EntityRole["UserRole (Entity)<br/>- Gỡ bỏ TenantAdmin role"]
        Audit["AuditLog<br/>- OFFBOARD_TENANT_ADMIN"]
    end

    subgraph Infra ["Infrastructure Layer (CleanArchCqrs.Infrastructure)"]
        DB["ApplicationDbContext<br/>(MySQL 8 / EF Core ExecutionStrategy)"]
    end

    API --> Cmd
    Cmd --> Val
    Val --> Handler
    Handler --> Engine
    Handler --> QuotaCanceller
    Handler --> EntityTenant
    Handler --> EntityUser
    Handler --> EntityRole
    Handler --> Audit
    Handler --> DB
    Handler -.->|Sau commit| Email
```

### 1.1 Phân tầng Kiến trúc (Layered Architecture Breakdown)

#### A. Domain Layer (`CleanArchCqrs.Domain`)
- **Mở rộng thực thể `Tenant` (`CleanArchCqrs.Domain.Entities.Tenant`):**
  Bổ sung 4 trường dữ liệu để lưu vết trạng thái khuyết Lead và tiếp quản lâm thời (kế thừa mô hình của `Department.VacantLeadUserId` trong `assign-vacant-department-lead`):
  ```csharp
  public bool IsInterimManaged { get; set; } = false;
  public Guid? VacantAdminUserId { get; set; }
  public Guid? InterimManagedByUserId { get; set; }
  public DateTime? InterimStartedAt { get; set; }
  ```
- **Thực thể `User`:**
  - Tận dụng phương thức `Inactive()` và tăng `AuthorizationVersion` để ngắt token tức thì (0 delay).
  - Tách tài khoản khỏi Tenant cũ: `user.TenantId = null`, chuyển thành tài khoản tự do (unassigned) nhưng **bảo tồn nguyên vẹn 100% hồ sơ danh tính** (`Email`, `FirstName`, `LastName`, `PhoneNumber`, `PasswordHash`).
- **Thực thể `UserRole`:** Gỡ bỏ bản ghi liên kết role `TenantAdmin` của người cũ.
- **Thực thể `AuditLog`:** Lưu vết lịch sử quản trị với loại sự kiện `OFFBOARD_TENANT_ADMIN`.

#### B. Application Layer (`CleanArchCqrs.Application`)
- **Namespace:** `CleanArchCqrs.Application.Features.UserLifecycle.Commands.OffboardTenantAdmin`
- **Thành phần:**
  - `TenantAdminOffboardScenario`: Enum gồm 2 giá trị (`InterimTakeover = 1`, `InviteNewTenantAdmin = 2`).
  - `OffboardTenantAdminCommand`: Immutable record chứa `TenantId`, `TenantAdminId`, `Scenario`, thông tin người mới (`NewAdminEmail`, `NewAdminFirstName`, `NewAdminLastName`, `NewAdminPhoneNumber`), và `Reason`.
  - `OffboardTenantAdminCommandValidator`: FluentValidation kiểm tra thẩm quyền, định dạng email, bắt buộc điền họ tên khi chọn kịch bản mời mới, chống tự offboard SystemAdmin.
  - `OffboardTenantAdminResultDto`: DTO phản hồi chứa chi tiết trạng thái, cờ tiếp quản hoặc ID/Email người được mời.
  - `OffboardTenantAdminCommandHandler`:
    1. Kiểm tra quyền `SystemAdmin` của caller qua `ICurrentUserService`.
    2. Kiểm tra `Tenant` và `TenantAdmin` có khớp và tồn tại trong CSDL.
    3. Mở Database Transaction nguyên tử (`ExecutionStrategy.ExecuteAsync`).
    4. Gọi `_dataHandoverEngine.RevokeUserAccessAsync(oldAdmin.Id, ct, autoSaveChanges: false)`: Khóa tài khoản, tăng `AuthorizationVersion++`, xóa RefreshTokens, hủy EmailTokens, hủy FileUploadSessions dở dang.
    5. Hủy các yêu cầu tăng Quota đang chờ duyệt của người cũ qua `_pendingCanceller`.
    6. Gỡ role `TenantAdmin` khỏi `UserRoles` và đặt `oldAdmin.TenantId = null`.
    7. **Tuyệt đối không gọi chuyển file (`Zero File Transfer by Design`):** Toàn bộ file và folder của Tenant giữ nguyên trạng.
    8. **Rẽ nhánh theo Kịch bản:**
       - *Kịch bản 1 (`InterimTakeover`):* Cập nhật `tenant.IsInterimManaged = true`, `tenant.VacantAdminUserId = oldAdmin.Id`, `tenant.InterimManagedByUserId = currentSystemAdmin.Id`, `tenant.InterimStartedAt = DateTime.UtcNow`.
       - *Kịch bản 2 (`InviteNewTenantAdmin`):*
         + Nếu email đã có sẵn trong bảng `Users` nhưng đang tự do (`TenantId == null` hoặc `IsActive == false`): Tái sử dụng bản ghi, gán `TenantId = tenant.Id`, gán role `TenantAdmin`.
         + Nếu email chưa từng tồn tại: Tạo mới `User` (`TenantId = tenant.Id`, `IsActive = false`, `EmailConfirmed = false`), gán role `TenantAdmin`, khởi tạo ví quota `UserStorageQuota = 0`.
         + Sinh mã mời 64 ký tự lưu vào `EmailVerificationToken` (hạn 48 giờ).
    9. Ghi nhận `AuditLog` chi tiết.
    10. Commit Database Transaction.
    11. Gửi Gmail mời kích hoạt qua `_emailService.SendTenantAdminInvitationAsync` ngoài transaction (bọc trong `try/catch` có logging cảnh báo, không làm rollback CSDL nếu mạng SMTP gián đoạn).

#### C. Infrastructure Layer (`CleanArchCqrs.Infrastructure`)
- **EF Core Persistence:** Cập nhật ánh xạ bảng `Tenants` trong `ApplicationDbContext` cho 4 trường mới (`IsInterimManaged`, `VacantAdminUserId`, `InterimManagedByUserId`, `InterimStartedAt`).
- Tái sử dụng `DataHandoverEngine` cho pha ngắt quyền.
- Tái sử dụng `EmailService` để gửi thư mời kích hoạt.

#### D. Interface Layer (`CleanArchCqrs.API`)
- **Controller:** Bổ sung endpoint trong `TenantsController`:
  ```http
  POST /api/admin/tenants/{tenantId}/offboard-admin
  [Authorize(Roles = "SystemAdmin")]
  ```

#### E. Frontend Layer (`Cloud-DMS-FE` / React + TypeScript + TailwindCSS)
- **UI Component Mới:** `OffboardTenantAdminModal.tsx` đặt tại `src/features/system-admin/components/OffboardTenantAdminModal.tsx`.
- **Điểm gắn kết Giao diện (Integration Touchpoints):**
  - `TenantDetailsModal.tsx`: Thêm nút thao tác an toàn `"Offboard Quản trị viên"` (icon `UserX`), gắn cờ trạng thái tiếp quản lâm thời (`IsInterimManaged`).
  - `TenantManagementView.tsx`: Cập nhật bảng danh sách hiển thị cờ `IsInterimManaged` và trạng thái quản trị viên.
- **API Client:** Hàm `offboardTenantAdminApi()` tại `src/features/system-admin/api/systemAdminCommands.ts`.
- **State Management & DTOs:** Mở rộng `SystemTenant` trong `src/features/system-admin/types/index.ts` và định nghĩa `OffboardTenantAdminPayload`, `OffboardTenantAdminResult`.

---

## 2. REQ-to-Component Mapping

| Requirement | Component | Layer | File Path | Trách nhiệm |
| :--- | :--- | :--- | :--- | :--- |
| **EARS-01, 02, 03** | `DataHandoverEngine`, `OffboardTenantAdminCommandHandler` | App / Infra | `src/CleanArchCqrs.Infrastructure/Services/DataHandoverEngine.cs` | Khóa tài khoản (`IsActive = false`), tăng `AuthorizationVersion++`, xóa `RefreshTokens`, hủy `EmailTokens`. |
| **EARS-04** | `OffboardTenantAdminCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/UserLifecycle/Commands/OffboardTenantAdmin/OffboardTenantAdminCommandHandler.cs` | Gỡ role `TenantAdmin` khỏi `UserRoles`, đặt `User.TenantId = null`, bảo tồn 100% hồ sơ danh tính trong bảng `Users`. |
| **EARS-05** | `DataHandoverEngine`, `IPendingQuotaRequestCanceller` | App / Infra | `src/CleanArchCqrs.Infrastructure/Services/DataHandoverEngine.cs` | Hủy `FileUploadSessions` dở dang, giải phóng `QuotaReservations`, hủy pending `QuotaRequests`. |
| **EARS-06, 07, 08** | `OffboardTenantAdminCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/UserLifecycle/Commands/OffboardTenantAdmin/OffboardTenantAdminCommandHandler.cs` | **Zero File Transfer:** Không duyệt file, không tạo thư mục bàn giao, giữ nguyên 100% tệp tin/phòng ban và Quota tổ chức. |
| **EARS-09** | `OffboardTenantAdminCommandHandler`, `Tenant` Entity | App / Domain | `src/CleanArchCqrs.Domain/Entities/Tenant.cs` | Kịch bản 1: Đánh dấu `IsInterimManaged = true`, lưu vết `VacantAdminUserId` và `InterimManagedByUserId`. |
| **EARS-10** | `OffboardTenantAdminCommandHandler`, `IEmailService` | Application | `src/CleanArchCqrs.Application/Features/UserLifecycle/Commands/OffboardTenantAdmin/OffboardTenantAdminCommandHandler.cs` | Kịch bản 2: Tạo user mới, gán role `TenantAdmin`, sinh token 48h và gửi Gmail kích hoạt. |
| **EARS-11** | `OffboardTenantAdminCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/UserLifecycle/Commands/OffboardTenantAdmin/OffboardTenantAdminCommandHandler.cs` | Tái sử dụng bản ghi `User` có sẵn trong bảng `Users` nếu email người mới đang ở trạng thái tự do. |
| **EARS-12** | `OffboardTenantAdminCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/UserLifecycle/Commands/OffboardTenantAdmin/OffboardTenantAdminCommandHandler.cs` | Ghi bản ghi `AuditLog` loại `OFFBOARD_TENANT_ADMIN`. |
| **EARS-13..20** | `OffboardTenantAdminCommandValidator`, `OffboardTenantAdminCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/UserLifecycle/Commands/OffboardTenantAdmin/OffboardTenantAdminCommandValidator.cs` | Kiểm tra quyền SystemAdmin, kiểm tra Tenant/TenantAdmin tồn tại và hợp lệ, validate email người mới, chống tự offboard. |
| **EARS-21, 22** | `Tenant` Entity, `AssignUserRolesCommandHandler` | Domain / App | `src/CleanArchCqrs.Domain/Entities/Tenant.cs` | Cơ chế reset cờ khi có Lead mới (Pha 2: `assign-vacant-tenant-admin`) và điều chuyển cựu Admin sang Tenant khác. |
| **FE-UI-01, 02** | `OffboardTenantAdminModal` | Frontend (FE) | `src/features/system-admin/components/OffboardTenantAdminModal.tsx` | Modal lựa chọn 2 kịch bản (Takeover vs Invite), xác thực form, cảnh báo Zero File Transfer & Quota Preservation. |
| **FE-API-01** | `offboardTenantAdminApi` | Frontend (FE) | `src/features/system-admin/api/systemAdminCommands.ts` | Gửi HTTP POST tới `/api/admin/tenants/{tenantId}/offboard-admin` kèm JWT token SystemAdmin. |
| **FE-INT-01** | `TenantDetailsModal`, `TenantManagementView` | Frontend (FE) | `src/features/system-admin/components/TenantDetailsModal.tsx` | Nút kích hoạt modal offboard, hiển thị badge "Tiếp quản lâm thời", cảnh báo Tenant khuyết Admin. |

---

## 3. Data Flow Diagrams

### 3.1 Luồng 1: Tiếp quản Lâm thời (Interim Takeover)
```mermaid
sequenceDiagram
    autonumber
    actor Admin as SystemAdmin
    participant API as TenantsController
    participant Handler as OffboardTenantAdminCommandHandler
    participant Engine as DataHandoverEngine
    participant DB as ApplicationDbContext

    Admin->>API: POST /api/admin/tenants/{tenantId}/offboard-admin (Scenario: InterimTakeover)
    API->>Handler: Send(OffboardTenantAdminCommand)
    Handler->>DB: Kiểm tra quyền SystemAdmin, tìm Tenant và TenantAdmin
    Handler->>DB: BeginTransaction (IsolationLevel.ReadCommitted)
    Handler->>Engine: RevokeUserAccessAsync(oldAdmin.Id)
    Engine-->>Handler: IsActive = false, AuthVersion++, Clear Tokens/Sessions
    Handler->>DB: Gỡ role TenantAdmin, đặt oldAdmin.TenantId = null
    Handler->>DB: tenant.IsInterimManaged = true, VacantAdminUserId = oldAdmin.Id, InterimManagedBy = admin.Id
    Handler->>DB: Insert AuditLog(OFFBOARD_TENANT_ADMIN)
    Handler->>DB: CommitTransaction()
    Handler-->>API: OffboardTenantAdminResultDto (IsInterimTakeover = true)
    API-->>Admin: 200 OK
```

### 3.2 Luồng 2: Mời TenantAdmin Mới Kế nhiệm (Invite New TenantAdmin)
```mermaid
sequenceDiagram
    autonumber
    actor Admin as SystemAdmin
    participant API as TenantsController
    participant Handler as OffboardTenantAdminCommandHandler
    participant Engine as DataHandoverEngine
    participant Email as EmailService
    participant DB as ApplicationDbContext

    Admin->>API: POST /api/admin/tenants/{tenantId}/offboard-admin (Scenario: InviteNewTenantAdmin, NewAdminEmail)
    API->>Handler: Send(OffboardTenantAdminCommand)
    Handler->>DB: Kiểm tra Email người mới (không được active tại Tenant khác)
    Handler->>DB: BeginTransaction()
    Handler->>Engine: RevokeUserAccessAsync(oldAdmin.Id)
    Handler->>DB: Gỡ role TenantAdmin cũ, đặt oldAdmin.TenantId = null
    alt Email đã có trong CSDL nhưng đang tự do
        Handler->>DB: Tái sử dụng User cũ, gán TenantId = tenant.Id, cấp role TenantAdmin
    else Email chưa từng tồn tại
        Handler->>DB: Tạo mới User(IsActive = false), UserRoles(TenantAdmin), UserStorageQuota(0)
    end
    Handler->>DB: Insert EmailVerificationToken (48 hours)
    Handler->>DB: Insert AuditLog(OFFBOARD_TENANT_ADMIN)
    Handler->>DB: CommitTransaction()
    Handler->>Email: SendTenantAdminInvitationAsync() (try/catch best-effort)
    Handler-->>API: OffboardTenantAdminResultDto (IsNewAdminInvited = true)
    API-->>Admin: 200 OK
```

---

## 4. Performance & Security Assessment

### 4.1 EF Core Performance Risks ([`/efcore-performance-reviewer`](file:///d:/Ky%209/DoAn_2/.agents/skills/efcore-performance-reviewer/SKILL.md))

| Rule | Component | Risk | Mitigation | Spec Impact |
| :--- | :--- | :--- | :--- | :--- |
| **`[N+1]`** | `OffboardTenantAdminCommandHandler` | Nguy cơ truy vấn N+1 khi load thông tin Tenant, User, UserRoles | Tải eager loading `Include(u => u.UserRoles).ThenInclude(ur => ur.Role)` trong 1 truy vấn duy nhất. Không duyệt vòng lặp truy vấn CSDL. | N/A (PASSED) |
| **`[ROUNDTRIP]`** | `OffboardTenantAdminCommandHandler` | Nhiều lệnh SaveChangesAsync rời rạc gây lãng phí network roundtrip | Gom toàn bộ thao tác khóa user, cập nhật tenant, tạo user mới, sinh token vào **duy nhất 1 lệnh `SaveChangesAsync`** trước khi commit transaction. | N/A (PASSED) |
| **`[CAS]`** | `Tenant` & `User` Updates | Xung đột đồng thời khi 2 SystemAdmin cùng offboard 1 TenantAdmin | Kiểm tra trạng thái `oldAdmin.IsActive == true` và `tenant.IsInterimManaged == false` trước khi thực thi. Nếu trạng thái đã thay đổi, từ chối ngay với `400 BadRequest`. | [EARS-16](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.sdd/features/user-lifecycle/offboard-tenant-admin/SPEC.md#L95) |
| **`[IO]`** | Storage Adapters | Chạy I/O di chuyển file không cần thiết | Tuân thủ tuyệt đối nguyên tắc **Zero File Transfer**: Không gọi bất kỳ adapter storage I/O nào. | [EARS-06](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.sdd/features/user-lifecycle/offboard-tenant-admin/SPEC.md#L66) |

### 4.2 API Security Risks ([`/api-security-auditor`](file:///d:/Ky%209/DoAn_2/.agents/skills/api-security-auditor/SKILL.md) & OWASP)

| OWASP | Endpoint / Adapter | Risk | Mitigation | Spec Impact |
| :--- | :--- | :--- | :--- | :--- |
| **`[A01]`** | `TenantsController` | Broken Access Control: Người dùng nặc danh hoặc TenantAdmin tự gọi offboard chính mình hoặc tổ chức khác | Áp dụng policy `[Authorize(Roles = "SystemAdmin")]` tại Controller; kiểm tra `ICurrentUserService` bên trong Handler. Chỉ duy nhất `SystemAdmin` mới có quyền thực thi. | [EARS-13](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.sdd/features/user-lifecycle/offboard-tenant-admin/SPEC.md#L92) |
| **`[A02]`** | Token Dispatch | Rò rỉ mã mời qua URL hoặc log | Mã mời sinh ngẫu nhiên 64 ký tự mật mã bảo mật (`Guid + Guid`), thời hạn 48 giờ, chỉ gửi trực tiếp qua Gmail, không bao giờ trả về qua API response. | [NFR-SEC-02](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.sdd/features/user-lifecycle/offboard-tenant-admin/SPEC.md#L106) |
| **`[A03]`** | Input Validation | Injection qua Email, Tên, Số điện thoại | Kiểm tra chặt chẽ bằng `OffboardTenantAdminCommandValidator`: Regex Email chuẩn, giới hạn độ dài chuỗi, trim whitespace. | [EARS-17](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.sdd/features/user-lifecycle/offboard-tenant-admin/SPEC.md#L96) |
| **`[A04]`** | Token Revocation | TenantAdmin cũ tiếp tục dùng JWT cũ để phá hoại | Zero-Day Revocation: Tăng `AuthorizationVersion++` ngay trong transaction. Middleware kiểm tra `claim.auth_ver < user.AuthorizationVersion` từ chối tức thì (độ trễ 0 giây). | [EARS-02](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.sdd/features/user-lifecycle/offboard-tenant-admin/SPEC.md#L60) |

### 4.3 Persistence Performance Risks ([`/sql-performance-tuner`](file:///d:/Ky%209/DoAn_2/.agents/skills/sql-performance-tuner/SKILL.md))

| Rule | Query / Index | Risk | Mitigation | Spec Impact |
| :--- | :--- | :--- | :--- | :--- |
| **`[INDEX]`** | Tra cứu `Users.Email` | Table scan khi kiểm tra trùng lặp email người mới | Cột `Users.Email` đã có Unique Index trong CSDL. Truy vấn `.FirstOrDefaultAsync(u => u.Email == normalizedEmail)` chạy trên index, đạt O(log N). | N/A (PASSED) |
| **`[INDEX]`** | Tra cứu `Tenants.VacantAdminUserId` | Truy vấn kiểm tra Tenant đang khuyết Lead | Thêm Index trên cột `Tenants.VacantAdminUserId` và `Tenants.IsInterimManaged` trong file cấu hình EF Core. | N/A (PASSED) |
| **`[LOCK]`** | Concurrency Contention | Deadlock khi cập nhật đồng thời Tenant và User | Áp dụng `IsolationLevel.ReadCommitted` kết hợp Execution Strategy có retry tự động. | [NFR-TX-01](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.sdd/features/user-lifecycle/offboard-tenant-admin/SPEC.md#L109) |

---

## 5. Rollback & Fault Tolerance Strategy

1. **Database Rollback:** Toàn bộ nghiệp vụ cập nhật `User`, `Tenant`, `UserRole`, `UserStorageQuota`, `EmailVerificationToken` và `AuditLog` nằm trọn trong 1 giao dịch CSDL. Bất kỳ ngoại lệ nào phát sinh sẽ rollback 100%, bảo toàn trạng thái ban đầu của TenantAdmin và Tenant.
2. **Resilient Email Dispatch:**
   - Việc gọi `_emailService.SendTenantAdminInvitationAsync` được đặt **sau khi transaction đã commit thành công**.
   - Bọc trong khối `try/catch` có ghi log cảnh báo: Nếu dịch vụ SMTP gặp sự cố ngoại tuyến, CSDL không bị rollback; kết quả trả về thông báo tài khoản đã được tạo nhưng cần gửi lại thư mời qua tính năng `ResendInvitation`.

---

## 6. Verification & Test Strategy

| Test Suite | Đường dẫn File Test | Lệnh Kiểm thử (CLI) | Mục tiêu Kiểm chứng |
| :--- | :--- | :--- | :--- |
| **Unit Test 1** | `tests/CleanArchCqrs.Tests/UserLifecycle/OffboardTenantAdminCommandHandlerTests.cs` | `dotnet test --filter FullyQualifiedName~OffboardTenantAdminCommandHandlerTests` | - Kịch bản 1: InterimTakeover thành công, lưu vết `VacantAdminUserId` và `IsInterimManaged`.<br/>- Kịch bản 2: Mời người mới thành công, tạo token 48h và gửi Gmail.<br/>- Kịch bản 3: Tái sử dụng tài khoản có sẵn trong bảng `Users`.<br/>- Khẳng định 0 cuộc gọi tới engine chuyển file (`Zero File Transfer`).<br/>- Validation: Bắt lỗi khi người gọi không phải SystemAdmin, sai Tenant, hoặc email trùng active user. |
| **Integration Test** | `tests/CleanArchCqrs.Tests/SystemAdmin/OffboardTenantAdminEndpointTests.cs` | `dotnet test --filter FullyQualifiedName~OffboardTenantAdminEndpointTests` | - Gọi API qua HTTP client kiểm tra mã trạng thái `200 OK`, `400 BadRequest`, `403 Forbidden`.<br/>- Kiểm tra tính nguyên tử của CSDL khi có lỗi xảy ra. |
| **Frontend UI Test** | `src/features/system-admin/components/__tests__/OffboardTenantAdminModal.test.tsx` | `npm test -- OffboardTenantAdminModal` | - Kiểm tra render 2 kịch bản, toggle form mời mới.<br/>- Kiểm tra client-side validation khi thiếu email/họ tên.<br/>- Kiểm tra gọi `offboardTenantAdminApi` với payload chuẩn.<br/>- Kiểm tra hiển thị màn hình Success và gọi `onSuccess` callback. |

---

## 7. Ranh giới Tách Phân hệ: Pha 1 vs Pha 2

Căn cứ vào mô hình chuẩn mực của dự án tại `assign-vacant-department-lead` và `offboard-department-admin`, quy trình quản trị cấp Tenant được chuẩn hóa thành **2 tính năng độc lập**:

```text
┌────────────────────────────────────────────────────────┐
│  Pha 1: offboard-tenant-admin (TÍNH NĂNG HIỆN TẠI)     │
│  - Actor: SystemAdmin                                  │
│  - Input: TenantAdminId cần offboard                   │
│  - Output: Khóa người cũ, Zero File Transfer,          │
│    Tenant.IsInterimManaged = true, VacantAdminUserId   │
└──────────────────────────┬─────────────────────────────┘
                           │ (Giai đoạn tạm quyền)
                           ▼
┌────────────────────────────────────────────────────────┐
│  Pha 2: assign-vacant-tenant-admin (TÍNH NĂNG KẾ TIẾP) │
│  - Actor: SystemAdmin                                  │
│  - Input: TenantId đang khuyết Admin                   │
│  - Output: Bổ nhiệm TenantAdmin mới kế nhiệm,          │
│    Reset cờ IsInterimManaged = false,                  │
│    VacantAdminUserId = null                            │
└────────────────────────────────────────────────────────┘
```

---

## 8. Frontend Architecture & Implementation Plan (Giao diện Quản trị Cấp cao)

### 8.1 Kiến trúc Component & Luồng Trải nghiệm Người dùng (UX Flow)

```mermaid
flowchart TD
    TMV["TenantManagementView.tsx<br/>- Hiển thị danh sách Tenant<br/>- Badge: Tiếp quản lâm thời"] 
    TDM["TenantDetailsModal.tsx<br/>- Chi tiết Tenant & Quota<br/>- Nút: Offboard Quản trị viên"]
    
    Modal["OffboardTenantAdminModal.tsx<br/>- Modal Quản trị Offboard Cấp cao"]
    
    API["systemAdminCommands.ts<br/>- offboardTenantAdminApi()"]

    TMV -->|Chọn Tenant| TDM
    TDM -->|Bấm Offboard| Modal
    Modal -->|Chọn Kịch bản 1: Takeover| S1["Tiếp quản Lâm thời<br/>- Xác nhận ngắt quyền<br/>- Giữ nguyên Quota/File"]
    Modal -->|Chọn Kịch bản 2: Invite| S2["Mời TenantAdmin Mới<br/>- Form Email/Tên/SĐT<br/>- Gửi token 48h"]
    
    S1 -->|Xác nhận| API
    S2 -->|Xác nhận| API
    API -->|Thành công| Success["Màn hình Hoàn tất & Cập nhật State"]
```

### 8.2 Chi tiết Component Mới: `OffboardTenantAdminModal.tsx`

- **Đường dẫn:** `src/features/system-admin/components/OffboardTenantAdminModal.tsx`
- **Props Interface:**
  ```typescript
  interface OffboardTenantAdminModalProps {
    isOpen: boolean;
    onClose: () => void;
    tenant: SystemTenant | null;
    currentAdmin: {
      id: string;
      fullName: string;
      email: string;
      isActive: boolean;
    } | null;
    onSuccess: (result: OffboardTenantAdminResult) => void;
  }
  ```
- **State Quản lý bên trong Modal:**
  ```typescript
  type ScenarioType = 'INTERIM_TAKEOVER' | 'INVITE_EMAIL';

  const [scenario, setScenario] = useState<ScenarioType>('INTERIM_TAKEOVER');
  const [newAdminEmail, setNewAdminEmail] = useState('');
  const [newAdminFirstName, setNewAdminFirstName] = useState('');
  const [newAdminLastName, setNewAdminLastName] = useState('');
  const [newAdminPhoneNumber, setNewAdminPhoneNumber] = useState('');
  const [reason, setReason] = useState('Nghỉ việc / Chuyển giao quyền điều hành tổ chức');
  const [isLoading, setIsLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [result, setResult] = useState<OffboardTenantAdminResult | null>(null);
  ```

- **Thiết kế UI trực quan (Visual Sections):**
  1. **Header Cảnh báo Nguy hiểm:** Icon `UserX` màu đỏ/cam, Tiêu đề `"Vô hiệu hóa Quản trị viên Tổ chức"`, phụ đề hiển thị tên và mã Tenant.
  2. **Thẻ Thông tin Quản trị viên Hiện tại:** Hiển thị Họ tên, Email, trạng thái hoạt động của TenantAdmin sắp bị khóa.
  3. **Lựa chọn Kịch bản Chuyển giao (2 Selection Cards):**
     - **Card 1 — SystemAdmin Tiếp quản Lâm thời (`INTERIM_TAKEOVER`):**
       + Icon: `ShieldAlert` (màu hổ phách / amber).
       + Nội dung giải thích: *"Áp dụng khi tổ chức chưa có nhân sự thay thế ngay. SystemAdmin sẽ tạm thời tiếp quản quyền điều hành để các phòng ban và quota tiếp tục vận hành bình thường. Thông tin cựu Admin được lưu trữ an toàn trong CSDL để sẵn sàng điều chuyển sang Tenant khác."*
     - **Card 2 — Mời Quản trị viên Mới qua Email (`INVITE_EMAIL`):**
       + Icon: `Mail` (màu xanh dương).
       + Nội dung giải thích: *"Khóa tài khoản cũ và gửi Gmail mời kích hoạt tài khoản 48 giờ cho người mới kế nhiệm."*
       + Khi chọn Card 2, tự động mở rộng Form nhập: `Email`, `Họ`, `Tên`, `Số điện thoại`.
  4. **Hộp Cảnh báo Kiến trúc (Architecture Alert Box):**
     - Màu nền xanh dương nhạt (`bg-blue-50 border-blue-200`):
     - Nội dung: *"Đặc thù hệ thống: Quản trị viên Tổ chức không trực tiếp quản lý tệp tin. Toàn bộ cây thư mục, tệp tin và hạn mức Quota của các phòng ban trong tổ chức được BẢO TOÀN NGUYÊN VẸN 100%."*
  5. **Màn hình Thành công (Success State):**
     - Hiển thị khi API trả về thành công: Icon `CheckCircle2` xanh lá, thông báo chi tiết kịch bản đã thực hiện, email đã gửi lời mời (nếu có), nút `"Đóng và Làm mới"`.

### 8.3 Điểm Tích hợp Giao diện (Integration Touchpoints)

1. **Tích hợp vào `TenantDetailsModal.tsx`:**
   - Trong tab `Overview` (Tổng quan), tại phần hiển thị thông tin Đại diện Tổ chức (`Tenant Admin`):
     - Nếu Tenant đang có Admin hoạt động (`!tenant.isInterimManaged`):
       Hiển thị nút nguy hiểm an toàn:
       ```tsx
       <button
         type="button"
         onClick={() => setIsOffboardModalOpen(true)}
         className="inline-flex items-center gap-1.5 px-3 py-1.5 text-xs font-medium text-rose-700 bg-rose-50 hover:bg-rose-100 rounded-lg border border-rose-200 transition-colors"
       >
         <UserX className="w-3.5 h-3.5" />
         Offboard Quản trị viên
       </button>
       ```
     - Nếu Tenant đang ở trạng thái tiếp quản lâm thời (`tenant.isInterimManaged === true`):
       Hiển thị Badge cảnh báo màu hổ phách:
       ```tsx
       <div className="inline-flex items-center gap-1 px-2.5 py-1 rounded-full text-xs font-semibold bg-amber-50 text-amber-700 border border-amber-200">
         <ShieldAlert className="w-3.5 h-3.5" />
         Tiếp quản lâm thời (Khuyết Admin)
       </div>
       ```
2. **Tích hợp vào `TenantManagementView.tsx`:**
   - Cập nhật bộ lọc và cột hiển thị trạng thái:
     - Thêm trạng thái lọc `"Interim Managed"` (Đang tiếp quản lâm thời).
     - Hàng bảng hiển thị rõ ràng icon và màu sắc tương ứng để SystemAdmin nhận biết ngay Tenant nào đang cần bổ nhiệm quản trị viên chính thức.

### 8.4 Frontend API Client & Contracts

File: `src/features/system-admin/api/systemAdminCommands.ts`

```typescript
export interface OffboardTenantAdminPayload {
  tenantAdminId: string;
  scenario: 1 | 2; // 1: InterimTakeover, 2: InviteNewTenantAdmin
  newAdminEmail?: string;
  newAdminFirstName?: string;
  newAdminLastName?: string;
  newAdminPhoneNumber?: string;
  reason?: string;
}

export interface OffboardTenantAdminResult {
  tenantId: string;
  tenantName: string;
  tenantCode: string;
  offboardedAdminId: string;
  offboardedAdminEmail: string;
  scenario: number;
  isSuccess: boolean;
  message: string;
  isInterimTakeover: boolean;
  interimManagedByEmail?: string;
  isNewAdminInvited: boolean;
  newAdminUserId?: string;
  newAdminEmail?: string;
  invitationExpiresAt?: string;
  offboardedAt: string;
}

export const offboardTenantAdminApi = async (
  tenantId: string,
  payload: OffboardTenantAdminPayload
): Promise<OffboardTenantAdminResult> => {
  const response = await apiClient.post<OffboardTenantAdminResult>(
    `/api/admin/tenants/${tenantId}/offboard-admin`,
    payload
  );
  return response.data;
};
```

### 8.5 Mở rộng TypeScript Type (`src/features/system-admin/types/index.ts`)

Mở rộng interface `SystemTenant` để đồng bộ với 4 trường dữ liệu mới từ CSDL:
```typescript
export interface SystemTenant {
  id: string;
  name: string;
  code: string;
  description?: string;
  status: TenantStatus;
  storageQuotaBytes: number;
  storageUsedBytes: number;
  // Các trường mới phục vụ tiếp quản lâm thời:
  isInterimManaged?: boolean;
  vacantAdminUserId?: string | null;
  interimManagedByUserId?: string | null;
  interimStartedAt?: string | null;
}
```

### 8.6 Không gian Điều hành Lâm thời của SystemAdmin khi Tenant Khuyết Admin (Interim Management Workspace)

Để giải quyết triệt để nhu cầu **SystemAdmin cần màn hình trực quan để điều hành tổ chức khi Tenant đang khuyết Admin**, kiến trúc tận dụng và nâng cấp chế độ Drill-Down sẵn có trong hệ thống (`SystemAdminPortal.tsx` → `<TenantPortal tenantId={deepDetailTenantId} />`):

```mermaid
flowchart TD
    SAP["SystemAdminPortal.tsx<br/>Màn hình Quản trị Tối cao"] -->|Click 'Truy cập Không gian Tiếp quản'| TP["TenantPortal.tsx (Interim Workspace)<br/>Chế độ Tiếp quản Lâm thời"]
    
    subgraph InterimWorkspace ["KHÔNG GIAN TIẾP QUẢN LÂM THỜI (INTERIM MANAGEMENT)"]
        Banner["TenantBanner.tsx<br/>- Cảnh báo: Chế độ Tiếp quản Lâm thời (Khuyết Admin)<br/>- Nút: [UserPlus] Bổ nhiệm Quản trị viên Mới"]
        
        V1["TenantDepartmentsView.tsx<br/>- Tạo phòng ban mới<br/>- Bổ nhiệm / Offboard Trưởng phòng"]
        V2["TenantQuotaView.tsx<br/>- Phân bổ Quota xuống các phòng ban<br/>- Cân bằng hạn mức dung lượng"]
        V3["TenantSettingsView.tsx<br/>- Thiết lập chính sách lưu trữ<br/>- Cấu hình số ngày lưu trữ thùng rác"]
    end
    
    TP --> Banner
    TP --> V1
    TP --> V2
    TP --> V3
    
    Banner -->|Bấm Bổ nhiệm| AssignModal["AssignVacantTenantAdminModal.tsx<br/>- Mời Admin mới qua Gmail (48h)<br/>- HOẶC Chọn cựu Admin (VacantAdminUserId)<br/>- Kết thúc giai đoạn khuyết Admin"]
```

#### 8.6.1 Điểm Kích hoạt từ Phía SystemAdmin (`TenantDetailsModal.tsx` & `TenantManagementView.tsx`)
1. **Tại `TenantDetailsModal.tsx` (Khi `tenant.isInterimManaged === true`):**
   - Thay vì chỉ hiển thị nút xem thông thường, modal kích hoạt một Banner cảnh báo màu hổ phách (`amber-50`):
     `"Tổ chức này hiện đang KHUYẾT Quản trị viên chính thức và đang do Quản trị viên Toàn hệ thống tiếp quản lâm thời."`
   - Cung cấp **2 nút hành động trọng tâm**:
     - Nút 1 (Chính): `[ExternalLink] Truy cập Không gian Tiếp quản (Interim Workspace)`: Gọi `onOpenPortal(tenant)` đưa SystemAdmin vào thẳng không gian điều hành của Tenant đó.
     - Nút 2: `[UserPlus] Bổ nhiệm Quản trị viên Mới`: Mở modal bổ nhiệm để kết thúc giai đoạn khuyết Admin.
2. **Tại `TenantManagementView.tsx`:**
   - Trong bảng danh sách Tenant, cột Trạng thái hiển thị Badge đặc biệt:
     `[ShieldAlert] Tiếp quản Lâm thời` (màu hổ phách).
   - Menu hành động nhanh bổ sung nút: `[Sliders] Điều hành Lâm thời` để truy cập tức thì.

#### 8.6.2 Banner Cảnh báo Tiếp quản Lâm thời trên `TenantBanner.tsx`
Khi SystemAdmin bước vào `TenantPortal` của một Tenant đang khuyết Admin (`isInterimManaged === true`), giao diện hiển thị thanh cảnh báo toàn màn hình ngay dưới Breadcrumb:
```tsx
{tenant.isInterimManaged && (
  <div className="mb-4 p-4 rounded-xl bg-amber-50 border border-amber-200 text-amber-900 flex flex-col sm:flex-row sm:items-center justify-between gap-3 shadow-2xs">
    <div className="flex items-center gap-3">
      <div className="p-2 bg-amber-100 rounded-lg text-amber-700">
        <ShieldAlert className="w-5 h-5" />
      </div>
      <div>
        <h4 className="text-sm font-bold text-amber-900 flex items-center gap-2">
          CHẾ ĐỘ TIẾP QUẢN LÂM THỜI (INTERIM MANAGEMENT)
          <span className="text-[10px] px-2 py-0.5 rounded bg-amber-200 text-amber-800 font-semibold uppercase">Khuyết Admin</span>
        </h4>
        <p className="text-xs text-amber-700 mt-0.5">
          Bạn đang điều hành Tenant này dưới tư cách Quản trị viên Toàn hệ thống. Bạn có đầy đủ quyền quản lý cấu trúc phòng ban và điều phối quota cho tổ chức.
        </p>
      </div>
    </div>
    <button
      type="button"
      onClick={() => setIsAssignModalOpen(true)}
      className="inline-flex items-center gap-2 px-3.5 py-2 text-xs font-semibold rounded-lg bg-amber-600 hover:bg-amber-700 text-white transition-colors shrink-0 shadow-2xs cursor-pointer"
    >
      <UserPlus className="w-4 h-4" />
      Bổ nhiệm Quản trị viên Mới
    </button>
  </div>
)}
```

#### 8.6.3 Danh mục Nghiệp vụ SystemAdmin Thực thi trong Không gian Tiếp quản
Trong chế độ này, SystemAdmin đóng vai trò đại diện cao nhất của Tenant và thực hiện mọi nghiệp vụ quản trị tổ chức một cách mượt mà:
1. **Quản lý Phòng ban (`TenantDepartmentsView.tsx`):**
   - Tạo phòng ban mới cho tổ chức (`CreateDepartmentModal`).
   - Bổ nhiệm Trưởng phòng cho phòng ban (`CreateDepartmentAdminModal` / `AssignVacantDepartmentLeadModal`).
   - Vô hiệu hóa hoặc điều chuyển Trưởng phòng khi có biến động nhân sự.
2. **Điều phối Hạn mức Lưu trữ (`TenantQuotaView.tsx`):**
   - Cấp phát thêm Quota từ ngân sách Tenant xuống từng phòng ban (`AllocateDepartmentStorageQuotaModal`).
   - Thu hồi quota từ các phòng ban hoạt động kém để tái phân bổ cho phòng ban trọng điểm.
3. **Cấu hình & Giám sát (`TenantSettingsView.tsx` & `TenantOverviewView.tsx`):**
   - Thiết lập số ngày lưu giữ tệp tin thùng rác (Retention Days).
   - Theo dõi biểu đồ tăng trưởng dữ liệu và lưu lượng sử dụng của toàn bộ tổ chức.

#### 8.6.4 Kết thúc Giai đoạn Tiếp quản qua Modal Bổ nhiệm (`AssignVacantTenantAdminModal.tsx`)
Bất kỳ lúc nào, từ Banner lâm thời hoặc từ màn hình System Admin, SystemAdmin có thể nhấn `"Bổ nhiệm Quản trị viên Mới"`:
- Cho phép chọn:
  1. **Mời nhân sự mới qua Gmail:** Nhập Email, Họ tên, SĐT để gửi mã kích hoạt 48 giờ.
  2. **Tái bổ nhiệm từ tài khoản có sẵn:** Hệ thống tự động gợi ý tài khoản của cựu TenantAdmin (`VacantAdminUserId`) hoặc cho phép chọn một tài khoản unassigned trong bảng `Users`.
- Sau khi bổ nhiệm thành công:
  - Cập nhật Tenant: `isInterimManaged = false`, `vacantAdminUserId = null`, `interimManagedByUserId = null`.
  - Banner lâm thời tự động biến mất; Tenant quay trở lại chế độ vận hành độc lập bình thường với Quản trị viên chính thức mới.

---

## AI Agent Recommendation

- **Status:** `APPROVED`
- **Scope:** SDD Phase 2 Architecture Plan cho Feature `offboard-tenant-admin` (`.sdd/features/user-lifecycle/offboard-tenant-admin/PLAN.md`).
- **Recommendation:** Phê duyệt tài liệu PLAN.md với đầy đủ kiến trúc Backend Clean Architecture, kế hoạch triển khai Frontend React chuyên sâu (`OffboardTenantAdminModal`, tích hợp `TenantDetailsModal` & `TenantManagementView`), ánh xạ 22 yêu cầu EARS, đánh giá rủi ro an ninh & hiệu năng (EF Core, OWASP, SQL Tuner), chiến lược giao dịch nguyên tử và phân tách ranh giới rõ ràng với Pha 2 (`assign-vacant-tenant-admin`).
- **Evidence:** 
  - SPEC.md đã được Human duyệt `APPROVED & LOCKED` ngày 2026-11-07.
  - Performance & Security Gate đạt trạng thái `PASSED` (0 critical risk).
  - Tận dụng `DataHandoverEngine.RevokeUserAccessAsync` đã có sẵn và đạt 5/5 unit tests PASS.
- **Risks and assumptions:** 
  - Cần migration bổ sung 4 cột cho bảng `Tenants` trong EF Core trước khi triển khai code nghiệp vụ.
- **Alternatives considered:**
  - *Phương án gộp cả Pha 2 vào tính năng này:* Vi phạm nguyên tắc Single Responsibility (SRP), làm command handler bị phình to và nhập nhằng ngữ nghĩa giữa "Cho nghỉ việc" và "Bổ nhiệm kế nhiệm sau này".
- **Required human decision:** Human reviewer xem xét và phê duyệt PLAN.md (`APPROVED`) để sẵn sàng tiến hành phân rã công việc tại Pha 3 (`TASKS.md`).

---

## Human Final Review

- **Status:** APPROVED
- **Decision:** Phê duyệt toàn diện PLAN.md bao gồm Backend Clean Architecture và Frontend Interim Workspace cho SystemAdmin.
- **Reviewer:** User (Product Owner / Tech Lead)
- **Reviewed at:** 2026-11-07T16:05:28+07:00
- **Follow-up:** /sdd-tasks --feature=offboard-tenant-admin

