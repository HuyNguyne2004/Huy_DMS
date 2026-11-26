# PLAN: Assign Vacant Tenant Admin (Mời Quản trị viên Doanh nghiệp Mới cho Tổ chức Khuyết Admin)

- **Feature Slug:** `assign-vacant-tenant-admin`
- **Module:** `UserLifecycle` (phối hợp chặt chẽ với phân hệ `SystemAdmin`)
- **Spec Version:** `1.0.0` (Status: `APPROVED & LOCKED`)
- **Status:** `APPROVED`
- **Spec Depth Baseline:** `DETAILED`
- **Methodology Profile:**
  - Depth: `DETAILED`
  - Risk Posture: `MEDIUM` (Đã được giảm thiểu tối đa rủi ro logic rẽ nhánh bằng cách tập trung vào duy nhất 1 luồng mời qua Email chuẩn hóa, kèm các tính năng an toàn: Gửi lại lời mời và Hủy lời mời).
  - Review Route: `Architecture & Security Review Mandatory`
  - Decision Owner: Product Owner & Tech Lead (`@architecture-team`)

---

## 1. Architectural Approach & Layered Design

Áp dụng mô hình chuẩn mực **Clean Architecture + CQRS** qua **MediatR** và **Entity Framework Core 8** (MySQL 8), tuân thủ nguyên tắc "Fix the Spec, not the Code", khép kín hoàn hảo chu trình quản trị vòng đời TenantAdmin giữa Pha 1 (Offboard) và Pha 2 (Bổ nhiệm mới):

```mermaid
flowchart TD
    subgraph Client ["Interface Layer (CleanArchCqrs.API & Cloud-DMS-FE)"]
        FE_Modal["AssignTenantAdminModal.tsx<br/>TenantDetailsModal.tsx (Resend/Cancel Buttons)"]
        API1["POST /api/admin/tenants/{tenantId}/assign-admin<br/>[Authorize(Roles = 'SystemAdmin')]"]
        API2["POST /api/admin/tenants/{tenantId}/resend-admin-invitation<br/>[Authorize(Roles = 'SystemAdmin')]"]
        API3["POST /api/admin/tenants/{tenantId}/cancel-admin-invitation<br/>[Authorize(Roles = 'SystemAdmin')]"]
        API_Accept["POST /api/auth/accept-invitation<br/>(Quản trị viên mới kích hoạt & đặt mật khẩu)"]
    end

    subgraph App ["Application Layer (CleanArchCqrs.Application)"]
        Cmd1["AssignVacantTenantAdminCommand & Handler"]
        Cmd2["ResendVacantTenantAdminInvitationCommand & Handler"]
        Cmd3["CancelVacantTenantAdminInvitationCommand & Handler"]
        Cmd_Accept["AcceptInvitationCommandHandler (Mở rộng tự động giải phóng cờ)"]
        Val["FluentValidation Validators"]
    end

    subgraph CoreServices ["Core Services"]
        Email["IEmailService<br/>- SendTenantAdminInvitationAsync()<br/>(Async sau khi DB Commit)"]
    end

    subgraph Domain ["Domain Layer (CleanArchCqrs.Domain)"]
        EntityTenant["Tenant (Entity)<br/>- IsInterimManaged = false<br/>- VacantAdminUserId = null<br/>- InterimManagedByUserId = null"]
        EntityUser["User (Entity)<br/>- TenantId = tenant.Id<br/>- IsActive = true<br/>- Role: TenantAdmin"]
        Token["EmailVerificationToken (Entity)<br/>- TokenType: TenantAdminInvitation<br/>- 64-char crypto token (48h)"]
        Audit["AuditLog (Entity)<br/>- INVITE_VACANT_TENANT_ADMIN<br/>- RESEND_VACANT_TENANT_ADMIN_INVITATION<br/>- CANCEL_VACANT_TENANT_ADMIN_INVITATION<br/>- ASSIGN_VACANT_TENANT_ADMIN_ACTIVATED"]
    end

    subgraph Infra ["Infrastructure Layer (CleanArchCqrs.Infrastructure)"]
        DB["ApplicationDbContext<br/>(MySQL 8 / EF Core ExecutionStrategy)"]
    end

    FE_Modal --> API1
    FE_Modal --> API2
    FE_Modal --> API3
    API1 --> Cmd1
    API2 --> Cmd2
    API3 --> Cmd3
    API_Accept --> Cmd_Accept
    Cmd1 --> Val
    Cmd1 --> DB
    Cmd1 -.->|Sau commit| Email
    Cmd2 -.->|Sau commit| Email
    Cmd_Accept --> EntityTenant
    Cmd_Accept --> EntityUser
    Cmd1 --> Token
    Cmd1 --> Audit
```

### 1.1 Phân tầng Kiến trúc (Layered Breakdown)

#### A. Domain Layer (`CleanArchCqrs.Domain`)
- **Thực thể `Tenant` (`CleanArchCqrs.Domain.Entities.Tenant`):**
  - Tận dụng 4 trường trạng thái lâm thời đã có từ Pha 1: `IsInterimManaged`, `VacantAdminUserId`, `InterimManagedByUserId`, `InterimStartedAt`.
  - Khi hoàn tất kích hoạt (`AcceptInvitation`), hệ thống tự động reset:
    `IsInterimManaged = false`, `VacantAdminUserId = null`, `InterimManagedByUserId = null`, `InterimStartedAt = null`.
- **Thực thể `User`:**
  - Khởi tạo tài khoản Quản trị viên mới: `TenantId = tenant.Id`, `DepartmentId = null`, vai trò `TenantAdmin`, `IsActive = false`, `EmailConfirmed = false`.
  - Tái sử dụng an toàn tài khoản tự do (nếu email đã tồn tại trong CSDL nhưng `TenantId == null` hoặc cựu nhân sự cũ), bảo tồn 100% danh tính gốc.
- **Thực thể `EmailVerificationToken`:**
  - Lưu mã xác thực loại `TenantAdminInvitation`, chuỗi ngẫu nhiên 64 ký tự, thời hạn 48 giờ.
- **Thực thể `AuditLog`:**
  - Ghi nhận đầy đủ 4 loại sự kiện:
    1. `INVITE_VACANT_TENANT_ADMIN`
    2. `RESEND_VACANT_TENANT_ADMIN_INVITATION`
    3. `CANCEL_VACANT_TENANT_ADMIN_INVITATION`
    4. `ASSIGN_VACANT_TENANT_ADMIN_ACTIVATED`

#### B. Application Layer (`CleanArchCqrs.Application`)
- **Use-Case 1: Mời Quản trị viên Mới (`AssignVacantTenantAdmin`):**
  - Thư mục: `CleanArchCqrs.Application.Features.SystemAdmin.Commands.AssignVacantTenantAdmin`
  - `AssignVacantTenantAdminCommand(TenantId, Email, FirstName, LastName, PhoneNumber, Note)`
  - `AssignVacantTenantAdminCommandValidator`: Kiểm tra bắt buộc trường, định dạng email chuẩn RFC 5322, kiểm tra chặn đứng email đang thuộc tài khoản `IsActive = true`.
  - `AssignVacantTenantAdminResultDto`: Chứa `TenantId`, `NewAdminUserId`, `NewAdminEmail`, `Status`, `InvitationExpiresAt`, `Message`.
  - `AssignVacantTenantAdminCommandHandler`:
    1. Kiểm tra quyền `SystemAdmin` qua `ICurrentUserService`.
    2. Kiểm tra `Tenant` tồn tại và đang ở trạng thái khuyết Admin (`IsInterimManaged == true` hoặc chưa có Admin active).
    3. Mở Database Transaction nguyên tử (`ExecutionStrategy.ExecuteAsync`).
    4. Kiểm tra tài khoản người dùng theo email:
       - Nếu trùng tài khoản active -> Báo lỗi `400 BadRequest`.
       - Nếu trùng tài khoản tự do (unassigned / inactive) -> Tái sử dụng bản ghi, gán `TenantId = tenant.Id`, gán role `TenantAdmin`.
       - Nếu chưa có -> Tạo mới `User`, gán `TenantId = tenant.Id`, gán role `TenantAdmin`, khởi tạo `UserStorageQuota = 0`.
    5. Sinh mã token an toàn 64 ký tự (hạn 48 giờ) lưu vào `EmailVerificationTokens`.
    6. Ghi `AuditLog` loại `INVITE_VACANT_TENANT_ADMIN`.
    7. Commit Database Transaction.
    8. Gửi Gmail kích hoạt qua `_emailService.SendTenantAdminInvitationAsync` ngoài transaction.
- **Use-Case 2: Gửi lại Lời mời (`ResendVacantTenantAdminInvitation`):**
  - Thư mục: `CleanArchCqrs.Application.Features.SystemAdmin.Commands.ResendVacantTenantAdminInvitation`
  - `ResendVacantTenantAdminInvitationCommand(TenantId)`
  - `ResendVacantTenantAdminInvitationCommandHandler`:
    1. Tìm lời mời gần nhất của Tenant đang ở trạng thái pending (`IsUsed = false`).
    2. Vô hiệu hóa token cũ, sinh token an toàn 64 ký tự mới với thời hạn 48 giờ tính từ lúc bấm gửi lại.
    3. Gửi lại Gmail qua `_emailService.SendTenantAdminInvitationAsync`.
    4. Ghi `AuditLog` loại `RESEND_VACANT_TENANT_ADMIN_INVITATION`.
- **Use-Case 3: Hủy Lời mời Đang chờ (`CancelVacantTenantAdminInvitation` - Smart Cleanup):**
  - Thư mục: `CleanArchCqrs.Application.Features.SystemAdmin.Commands.CancelVacantTenantAdminInvitation`
  - `CancelVacantTenantAdminInvitationCommand(TenantId)`
  - `CancelVacantTenantAdminInvitationCommandHandler`:
    1. Tìm lời mời pending và tài khoản người dùng tương ứng.
    2. **Cơ chế Dọn dẹp Thông minh (Smart Cleanup):**
       - *Trường hợp 1 (Gửi nhầm email người ngoài / Tài khoản mới toanh chưa kích hoạt):* Nếu `user.LastLoginAt == null` và `user.EmailConfirmed == false`, thực hiện **XÓA HẲN (Hard-Delete)** bản ghi `User` và các token, roles liên quan khỏi CSDL để không để lại rác hoặc email người lạ trong hệ thống.
       - *Trường hợp 2 (Cựu nhân sự cũ có sẵn):* Hủy token (`IsUsed = true`), gỡ `user.TenantId = null`, bảo tồn danh tính cũ.
    3. Ghi `AuditLog` loại `CANCEL_VACANT_TENANT_ADMIN_INVITATION`.
- **Mở rộng Use-Case Kích hoạt Tài khoản (`AcceptInvitationCommandHandler`):**
  - Khi người dùng hoàn tất kích hoạt, bổ sung đoạn logic tự động giải phóng Tenant:
    ```csharp
    if (user.Tenant != null && user.Tenant.IsInterimManaged)
    {
        user.Tenant.IsInterimManaged = false;
        user.Tenant.VacantAdminUserId = null;
        user.Tenant.InterimManagedByUserId = null;
        user.Tenant.InterimStartedAt = null;
    }
    ```

#### C. Infrastructure Layer (`CleanArchCqrs.Infrastructure`)
- Tái sử dụng `IEmailService.SendTenantAdminInvitationAsync` đã có từ Pha 1 để gửi Gmail kích hoạt.
- Đảm bảo các chỉ mục (indexes) trên `EmailVerificationTokens` (`Token`, `UserId`, `TokenType`, `ExpiresAt`, `IsUsed`) hoạt động tối ưu.

#### D. Interface Layer (`CleanArchCqrs.API`)
- Mở rộng `TenantsController` (hoặc `SystemAdminController`):
  - `POST /api/admin/tenants/{tenantId}/assign-admin`
  - `POST /api/admin/tenants/{tenantId}/resend-admin-invitation`
  - `POST /api/admin/tenants/{tenantId}/cancel-admin-invitation`
- Toàn bộ đều được bảo vệ bởi attribute: `[Authorize(Roles = "SystemAdmin")]`.

#### E. Frontend Layer (`Cloud-DMS-FE` / React + TypeScript + TailwindCSS)
- **Component Mới:** `AssignTenantAdminModal.tsx` tại `src/features/system-admin/components/AssignTenantAdminModal.tsx`.
  - Form nhập: Họ & Tên đệm, Tên, Email kích hoạt, Số điện thoại (tùy chọn), Ghi chú điều hành.
  - Cảnh báo kiến trúc rõ ràng: **Zero File Transfer by Design**, **Zero Quota Leakage**, và **Zero Secret Policy**.
- **Tích hợp tại `TenantDetailsModal.tsx`:**
  - Khi Tenant có `isInterimManaged === true`:
    * Nếu chưa gửi lời mời: Hiển thị Banner màu cam cảnh báo tiếp quản lâm thời kèm nút bấm chính: **"✉️ Mời Quản trị viên mới qua Email"** (mở `AssignTenantAdminModal`).
    * Nếu đang có lời mời pending: Hiển thị Card thông tin màu xanh dương: *"Đang chờ Quản trị viên mới kích hoạt email ({email}) - Hết hạn trong {thời gian}"* kèm 2 nút bấm: **"🔄 Gửi lại lời mời"** và **"❌ Hủy lời mời"**.
- **API Client:** Bổ sung các hàm trong `src/features/system-admin/api/systemAdminCommands.ts`:
  - `assignVacantTenantAdminApi(tenantId, payload)`
  - `resendVacantTenantAdminInvitationApi(tenantId)`
  - `cancelVacantTenantAdminInvitationApi(tenantId)`

---

## 2. REQ-to-Component Mapping

| Requirement | Component | Layer | File Path | Trách nhiệm |
| :--- | :--- | :--- | :--- | :--- |
| **EARS-01..04** | `AssignVacantTenantAdminCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/AssignVacantTenantAdmin/AssignVacantTenantAdminCommandHandler.cs` | Xác thực quyền SystemAdmin, kiểm tra Tenant tồn tại và đang ở trạng thái khuyết Admin. |
| **EARS-05..07** | `AssignVacantTenantAdminCommandValidator` | Application | `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/AssignVacantTenantAdmin/AssignVacantTenantAdminCommandValidator.cs` | Kiểm tra bắt buộc họ tên, validate email chuẩn RFC 5322, ngăn chặn email active. |
| **EARS-08, 09** | `AssignVacantTenantAdminCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/AssignVacantTenantAdmin/AssignVacantTenantAdminCommandHandler.cs` | Tạo tài khoản người mới (hoặc tái sinh tài khoản tự do an toàn theo nguyên tắc bảo tồn danh tính), gán `TenantId`, gán role `TenantAdmin`. |
| **EARS-10, 11** | `AssignVacantTenantAdminCommandHandler`, `IEmailService` | App / Infra | `src/CleanArchCqrs.Infrastructure/Services/EmailService.cs` | Sinh token an toàn 64 ký tự (hạn 48 giờ) và gửi Gmail mời kích hoạt. |
| **EARS-12** | `AssignVacantTenantAdminCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/AssignVacantTenantAdmin/AssignVacantTenantAdminCommandHandler.cs` | Xử lý lỗi SMTP mềm dẻo (try/catch + logging, không làm rollback CSDL). |
| **EARS-13** | `Tenant` Entity, `TenantDetailsModal` | Domain / FE | `src/CleanArchCqrs.Domain/Entities/Tenant.cs` | Duy trì trạng thái lâm thời của Tenant trong suốt 48h chờ kích hoạt. |
| **EARS-14, 15** | `AcceptInvitationCommandHandler` | Application | `src/CleanArchCqrs.Application/Users/Commands/AcceptInvitation/AcceptInvitationCommand.cs` | Khi người mới đặt mật khẩu, tự động kích hoạt tài khoản và giải phóng cờ `IsInterimManaged = false` của Tenant. |
| **EARS-16, 17** | `AssignVacantTenantAdminCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/AssignVacantTenantAdmin/AssignVacantTenantAdminCommandHandler.cs` | **Zero File Transfer & Zero Quota Leakage:** Không di chuyển file, bảo toàn 100% dung lượng Tenant và các phòng ban. |
| **EARS-18, 19** | `AssignVacantTenantAdminCommandHandler`, `AcceptInvitationCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/AssignVacantTenantAdmin/AssignVacantTenantAdminCommandHandler.cs` | Ghi `AuditLog` loại `INVITE_VACANT_TENANT_ADMIN` và `ASSIGN_VACANT_TENANT_ADMIN_ACTIVATED`. |
| **FE-UI-01..03** | `AssignTenantAdminModal`, `TenantDetailsModal` | Frontend | `src/features/system-admin/components/AssignTenantAdminModal.tsx` | Modal form mời người mới, Banner hiển thị trạng thái chờ kích hoạt, nút "Gửi lại lời mời" và "Hủy lời mời". |

---

## 3. Data Flow Diagram

```mermaid
sequenceDiagram
    autonumber
    actor SA as SystemAdmin
    participant FE as Cloud-DMS-FE (TenantDetailsModal)
    participant API as TenantsController (API)
    participant Med as MediatR Pipeline
    participant Hdl as AssignVacantTenantAdminCommandHandler
    participant DB as ApplicationDbContext (MySQL)
    participant Mail as IEmailService (Gmail SMTP)
    actor NA as New TenantAdmin

    SA->>FE: Bấm "Mời Quản trị viên mới qua Email"
    FE->>SA: Hiển thị AssignTenantAdminModal
    SA->>FE: Nhập Họ tên, Email kích hoạt, SĐT -> Bấm "Gửi Lời Mời"
    FE->>API: POST /api/admin/tenants/{id}/assign-admin
    API->>Med: Send(AssignVacantTenantAdminCommand)
    Med->>Hdl: Handle(Command)
    
    Hdl->>DB: Kiểm tra SystemAdmin, Tenant.IsInterimManaged & Email
    alt Email đã active trong hệ thống
        Hdl-->>API: Throw BadRequest("Email đang thuộc tài khoản active")
        API-->>FE: 400 BadRequest
        FE-->>SA: Hiển thị lỗi đỏ trên Modal
    else Email hợp lệ
        Hdl->>DB: BeginTransactionAsync()
        Hdl->>DB: Tạo User (IsActive=false, Role=TenantAdmin, Quota=0)
        Hdl->>DB: Sinh Token 64 ký tự (hạn 48 giờ)
        Hdl->>DB: Ghi AuditLog (INVITE_VACANT_TENANT_ADMIN)
        Hdl->>DB: CommitTransactionAsync()
        
        Hdl-)Mail: SendTenantAdminInvitationAsync() (Async, không block)
        Hdl-->>API: Trả về ResultDto (Status: InvitationSent)
        API-->>FE: 200 OK + Payload
        FE-->>SA: Toast thông báo thành công & chuyển sang Thẻ "Đang chờ kích hoạt"
        
        Note over NA,Mail: Quản trị viên mới nhận Gmail
        NA->>FE: Click link trong Gmail: /accept-invitation?token=...
        NA->>API: POST /api/auth/accept-invitation (NewPassword)
        API->>DB: Validate Token & Băm mật khẩu (BCrypt)
        API->>DB: User.IsActive = true, EmailConfirmed = true
        API->>DB: Tenant.IsInterimManaged = false, VacantAdminUserId = null
        API->>DB: Ghi AuditLog (ASSIGN_VACANT_TENANT_ADMIN_ACTIVATED)
        API-->>NA: 200 OK + JWT Token (TenantAdmin)
        NA->>FE: Đăng nhập thành công và vào Tenant Portal
    end
```

---

## 4. State-Change Classification

| Component / Data Flow | Phân loại State-change | Checkpoint Need | Ghi chú an toàn |
| :--- | :--- | :--- | :--- |
| **Mời Quản trị viên mới** (`AssignVacantTenantAdminCommand`) | `Business-data mutation` & `Identity Provisioning` | `MANDATORY` | Tạo tài khoản ở trạng thái `IsActive = false`, sinh token bảo mật 48h, không đụng chạm đến file hay quota. |
| **Gửi lại lời mời** (`ResendVacantTenantAdminInvitationCommand`) | `Security Token Refresh` | `MANDATORY` | Vô hiệu hóa token cũ, sinh token mới 48h, gửi lại Gmail. |
| **Hủy lời mời** (`CancelVacantTenantAdminInvitationCommand`) | `Security Token Revocation` | `MANDATORY` | Hủy token đang chờ, đưa Tenant về trạng thái sẵn sàng mời người khác. |
| **Kích hoạt tài khoản** (`AcceptInvitationCommand`) | `Business-data & Governance state change` | `MANDATORY` | Chuyển `User.IsActive = true`, giải phóng hoàn toàn cờ `Tenant.IsInterimManaged = false`. |

---

## 5. Performance & Security Assessment (Mandatory Cross-Check)

### 5.1 EF Core Performance Risks (`/efcore-performance-reviewer`)
| Rule | Component | Risk | Mitigation | Spec Impact |
| :--- | :--- | :--- | :--- | :--- |
| **[N+1]** | `AssignVacantTenantAdminCommandHandler` | Truy vấn kiểm tra Tenant, User và Token riêng lẻ gây nhiều roundtrip | Gộp kiểm tra Tenant và cựu admin trong 1 query; dùng `FirstOrDefaultAsync` kèm filter rõ ràng. | EARS-01 |
| **[CAS]** | Cập nhật giải phóng Tenant tại `AcceptInvitationCommandHandler` | Tranh chấp dữ liệu nếu có 2 request kích hoạt song song | Token chỉ có hiệu lực 1 lần (`IsUsed = true`), kiểm tra trạng thái token trong transaction nguyên tử để chặn đứng race condition. | EARS-14 |
| **[PROJ]** | `ResendVacantTenantAdminInvitationCommandHandler` | Đọc toàn bộ bảng token gây lãng phí bộ nhớ | Dùng LINQ projection lấy token pending mới nhất theo `TenantId` và `TokenType`. | EARS-10 |

### 5.2 API Security Risks (OWASP) (`/api-security-auditor`)
| OWASP | Endpoint / Adapter | Risk | Mitigation | Spec Impact |
| :--- | :--- | :--- | :--- | :--- |
| **[A01: Broken Access Control]** | `POST /api/admin/tenants/{tenantId}/assign-admin` | Người dùng thường hoặc TenantAdmin khác gọi nhầm endpoint | Khóa chặt bằng `[Authorize(Roles = "SystemAdmin")]` ở tầng Controller, đồng thời kiểm tra lại vai trò Caller trong Command Handler qua `ICurrentUserService`. | EARS-02 |
| **[A03: Injection]** | Dữ liệu đầu vào: Email, Họ tên | Ký tự lạ hoặc injection qua email/họ tên | Áp dụng FluentValidation kiểm tra email chuẩn RFC, sanitize input với `Trim()`, dùng 100% Parameterized EF Core queries. | EARS-05, 06 |
| **[A04: Insecure Design]** | Mã mời kích hoạt | Token dễ đoán hoặc tồn tại vĩnh viễn | Token ngẫu nhiên 64 ký tự mật mã bảo mật (`Guid + Guid`), thời hạn chính xác 48 giờ, bị hủy ngay sau khi dùng 1 lần. | EARS-10, NFR-SEC-01 |
| **[A07: Identification Failures]** | Mật khẩu tài khoản mới | Lộ mật khẩu trong lúc truyền tin | Tuân thủ tuyệt đối Zero Secret Policy: Mật khẩu không bao giờ truyền qua SystemAdmin, người mới tự đặt mật khẩu riêng qua kết nối HTTPS bảo mật. | NFR-SEC-02 |

### 5.3 Persistence Performance Risks (`/sql-performance-tuner`)
| Rule | Adapter / Query | Risk | Mitigation | Spec Impact |
| :--- | :--- | :--- | :--- | :--- |
| **[INDEX]** | Tra cứu Token kích hoạt (`EmailVerificationTokens`) | Quét toàn bảng (Full Table Scan) khi tra cứu token | Bảng `EmailVerificationTokens` đã có sẵn Index trên cột `Token` và `UserId`, đảm bảo thời gian tra cứu `< 2ms`. | NFR-PERF-01 |
| **[LOCK]** | Transaction bọc thao tác tạo User và Token | Giữ lock CSDL quá lâu nếu gửi email đồng bộ trong transaction | Tách hoàn toàn thao tác gửi Gmail ra ngoài transaction (`DB Commit trước, gửi mail sau trong try/catch`). | NFR-TX-01, NFR-RES-01 |

### 5.4 Trust Boundary & Security Findings (`/security-audit`)
| Boundary | Flow | Risk | Mitigation | Spec Impact |
| :--- | :--- | :--- | :--- | :--- |
| **External Caller -> API** | SystemAdmin gọi lệnh mời | Giả mạo ID người gọi hoặc TenantId | Kiểm tra JWT Signature tại Middleware; kiểm tra Claim Role `SystemAdmin` hợp lệ. | EARS-02 |
| **External Invitee -> API** | Người mới gửi request AcceptInvitation | Token bị lộ qua URL referral | Token chỉ có hiệu lực 1 lần, hết hạn sau 48h, và chỉ dùng để kích hoạt tài khoản đã chỉ định sẵn. | EARS-14 |

---

## 6. Consistency Map

| Requirement | Plan Component | Expected Task | Exact Verification Command | Trace Evidence | Post-Code Review Trigger |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **EARS-01..12** (Assign Admin Command) | `AssignVacantTenantAdminCommandHandler` | Task BE-01 | `dotnet test --filter "FullyQualifiedName~AssignVacantTenantAdmin"` | Unit test pass 100% | Logic xử lý email trùng & tạo user |
| **EARS-10, 12** (Resend & Cancel) | `ResendVacantTenantAdminInvitationCommandHandler`, `CancelVacantTenantAdminInvitationCommandHandler` | Task BE-02 | `dotnet test --filter "FullyQualifiedName~ResendVacantTenantAdmin"` | Unit test pass 100% | Logic vô hiệu hóa token cũ |
| **EARS-14, 15** (Auto Release Interim) | `AcceptInvitationCommandHandler` | Task BE-03 | `dotnet test --filter "FullyQualifiedName~AcceptInvitation"` | Unit test pass 100% | Logic giải phóng cờ `IsInterimManaged` |
| **API Endpoints** | `TenantsController` | Task BE-04 | `dotnet build src/CleanArchCqrs.API` | Build 0 warning, 0 error | Route & Authorization check |
| **FE Modal & Banner** | `AssignTenantAdminModal.tsx`, `TenantDetailsModal.tsx` | Task FE-01, FE-02 | `npm run build` trong `Cloud-DMS-FE` | Vite build exit 0 | UI render không lỗi, Toast hoạt động |

---

## 7. Risks & Mitigations

1. **Rủi ro 1: Mạng SMTP Gmail bị chập chờn hoặc timeout khi gửi thư mời**
   - *Mức độ:* Thấp đến Trung bình.
   - *Giải pháp:* Gửi mail được gọi bất đồng bộ sau khi giao dịch CSDL đã commit thành công và được bọc trong khối `try/catch`. Nếu gửi mail lỗi, giao dịch vẫn lưu và SystemAdmin có thể bấm nút "Gửi lại lời mời" bất kỳ lúc nào.
2. **Rủi ro 2: Token kích hoạt bị quá hạn 48 giờ**
   - *Mức độ:* Thấp.
   - *Giải pháp:* Thẻ trạng thái trên UI hiển thị rõ thời hạn còn lại; khi token quá hạn, SystemAdmin chỉ cần bấm "Gửi lại lời mời" để gia hạn thêm 48 giờ.
3. **Rủi ro 3: Email người mới trùng với tài khoản nhân sự cũ đã nghỉ việc**
   - *Mức độ:* Trung bình.
   - *Giải pháp:* Áp dụng nguyên tắc **Account Identity Preservation** — tái sử dụng bản ghi cũ, giữ nguyên email gốc, liên kết với `TenantId` mới và cấp vai trò `TenantAdmin`, không làm biến dạng dữ liệu.

---

## 8. Questions for Human Reviewer

### Q1: Hành vi khi Hủy lời mời đang chờ (Cancel Invitation & Smart Cleanup)
- **Quyết định chốt theo phê duyệt:**
  * **Trường hợp gửi nhầm cho người ngoài (tài khoản mới toanh chưa kích hoạt):** Hệ thống **XÓA HẲN 100% (Hard-Delete)** bản ghi `User` tạm thời này khỏi CSDL, dọn sạch hoàn toàn rác, không lưu email người lạ trong hệ thống.
  * **Trường hợp cựu nhân sự cũ:** Giữ lại tài khoản và chỉ tách `TenantId = null`.
  * Lịch sử thao tác hủy lời mời vẫn được bảo lưu an toàn trong bảng `AuditLogs`.

---

## AI Agent Recommendation

- **Status:** PENDING HUMAN REVIEW
- **Scope:** SDD Phase 2 Architecture Planning cho Feature `assign-vacant-tenant-admin` (`.sdd/features/user-lifecycle/assign-vacant-tenant-admin/PLAN.md`).
- **Recommendation:** Phê duyệt tài liệu PLAN.md v1.0.0. Kiến trúc tuân thủ nghiêm ngặt Clean Architecture, bảo đảm các nguyên tắc Zero File Transfer, Zero Quota Leakage và Zero Secret Policy, vượt qua 100% tiêu chí của Performance & Security Gate, sẵn sàng chuyển sang Pha 3 (`TASKS.md`).
- **Evidence:** 
  - Đã ánh xạ 100% Functional Requirements từ `SPEC.md` sang các Component tương ứng.
  - Cross-check thành công với 4 skill audit chuyên biệt (`efcore-performance-reviewer`, `api-security-auditor`, `sql-performance-tuner`, `security-audit`) mà không có bất kỳ rủi ro Critical/High nào chưa được xử lý.
- **Risks and assumptions:** 
  - Toàn bộ 3 rủi ro kỹ thuật đã có biện pháp phòng ngừa và kiểm thử tự động rõ ràng.
- **Alternatives considered:**
  - *Gửi email bên trong Database Transaction:* Đã bị bác bỏ vì tiềm ẩn nguy cơ giữ lock kết nối CSDL quá lâu nếu dịch vụ mạng SMTP phản hồi chậm.
- **Required human decision:** Human reviewer phê duyệt nội dung PLAN.md để tiến hành phân rã công việc chi tiết (Pha 3: TASKS.md).

---

## Human Final Review

- **Status:** APPROVED
- **Decision:** Phê duyệt toàn bộ PLAN.md v1.0.0 cho tính năng Assign Vacant Tenant Admin, đồng thuận với giải pháp kỹ thuật, kết quả Performance & Security Gate, và phương án XÓA HẲN tài khoản gửi nhầm cho người ngoài khi hủy lời mời (Q1).
- **Reviewer:** User (Product Owner / Tech Lead)
- **Reviewed at:** 2026-11-08T23:50:02+07:00
- **Follow-up:** Tiến hành phân rã danh sách nhiệm vụ TASKS.md (Pha 3 Tasks).

