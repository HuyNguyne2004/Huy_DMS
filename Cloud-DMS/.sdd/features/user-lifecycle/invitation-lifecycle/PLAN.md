# PLAN: Unified Invitation Lifecycle (Quản lý Vòng đời Lời mời Toàn diện: Resend & Cancel with Smart Cleanup)

- **Feature Slug:** `invitation-lifecycle`
- **Module:** `UserLifecycle` (tương tác chéo đa phân hệ: `SystemAdmin`, `TenantAdmin`, và `DepartmentAdmin`)
- **Spec Version:** `1.0.0` (Status: `APPROVED & LOCKED`)
- **Status:** `PENDING HUMAN REVIEW`
- **Spec Depth Baseline:** `DETAILED`
- **Methodology Profile:**
  - Depth: `DETAILED`
  - Risk Posture: `MEDIUM` (Quản lý ranh giới phân quyền Scope Guard đa cấp và dọn dẹp CSDL vật lý; đã có tiền lệ thành công tại `CancelVacantTenantAdminInvitation`).
  - Review Route: `Architecture & Security Review Mandatory`
  - Decision Owner: Product Owner & Tech Lead (`@architecture-team`)

---

## 1. Architectural Approach & Layered Design

Áp dụng chuẩn mực **Clean Architecture + CQRS** qua **MediatR**, **FluentValidation**, và **Entity Framework Core 8** (MySQL 8), kết hợp **Scope Guard Policy** và **Smart Cleanup Engine**.

```mermaid
flowchart TD
    subgraph Client ["Interface Layer (CleanArchCqrs.API & Cloud-DMS-FE)"]
        UI_SysAdmin["System Admin Portal<br/>(Tenant Management View)"]
        UI_TenantAdmin["Tenant Admin Portal<br/>(User & Dept Management)"]
        UI_DeptAdmin["Department Admin Portal<br/>(Employee Management)"]
        
        API_New["InvitationsController<br/>- POST /api/invitations/{id}/resend<br/>- POST /api/invitations/{id}/cancel<br/>- GET /api/invitations/pending"]
        API_Legacy["TenantsController (Legacy Facade)<br/>- POST /api/admin/tenants/{id}/resend-admin-invitation<br/>- POST /api/admin/tenants/{id}/cancel-admin-invitation"]
    end

    subgraph App ["Application Layer (CleanArchCqrs.Application.Features.Invitations)"]
        Cmd_Resend["ResendInvitationCommand & Handler"]
        Cmd_Cancel["CancelInvitationCommand & Handler (Smart Cleanup)"]
        Query_Pending["GetPendingInvitationsQuery & Handler"]
        
        Guard["ScopeGuardValidator / Policy Helper<br/>(Xác thực CreatedByUserId & Hierarchical Scope)"]
        Val["FluentValidation Validators"]
    end

    subgraph CoreServices ["Core & Auth Services"]
        Issuer["IInvitationIssuer<br/>(Token Revoke & Issue 48h)"]
        Email["IEmailService<br/>(Gửi Gmail kích hoạt sau khi Commit DB)"]
        Current["ICurrentUserService<br/>(Lấy UserId, Role, TenantId, DepartmentId)"]
    end

    subgraph Domain ["Domain Layer (CleanArchCqrs.Domain.Entities)"]
        UserEntity["User<br/>- CreatedByUserId<br/>- EmailConfirmed, IsActive<br/>- LastLoginAt, LastInvitationSentAt"]
        QuotaEntity["UserStorageQuota<br/>(Hoàn trả dung lượng khi dọn dẹp)"]
        RoleEntity["UserRole"]
        AuditEntity["AuditLog<br/>- RESEND_INVITATION<br/>- CANCEL_INVITATION"]
    end

    subgraph Infra ["Infrastructure Layer (CleanArchCqrs.Infrastructure)"]
        DB["ApplicationDbContext<br/>(ExecutionStrategy Transaction)"]
    end

    UI_SysAdmin --> API_New
    UI_SysAdmin --> API_Legacy
    UI_TenantAdmin --> API_New
    UI_DeptAdmin --> API_New

    API_Legacy -.->|Chuyển tiếp Target Admin Id| Cmd_Resend
    API_Legacy -.->|Chuyển tiếp Target Admin Id| Cmd_Cancel

    API_New --> Cmd_Resend
    API_New --> Cmd_Cancel
    API_New --> Query_Pending

    Cmd_Resend --> Guard
    Cmd_Cancel --> Guard
    Cmd_Resend --> Val
    Cmd_Cancel --> Val

    Cmd_Resend --> DB
    Cmd_Cancel --> DB
    Query_Pending --> DB

    Cmd_Resend --> Issuer
    Cmd_Cancel --> Issuer

    Cmd_Resend -.->|Sau commit| Email
    Cmd_Resend --> AuditEntity
    Cmd_Cancel --> AuditEntity
```

### 1.1 Phân bổ Trách nhiệm theo Tầng (Layered Responsibilities)

1. **Domain Layer (`CleanArchCqrs.Domain`):**
   * Sử dụng trường `User.CreatedByUserId` đã có sẵn để xác định chính chủ người tạo (Originator).
   * Bổ sung trường tùy chọn `User.LastInvitationSentAt` (DateTime?) để kiểm soát Rate Limiting 120s chống spam resend.
   * Bản ghi `AuditLog` ghi nhận sự kiện `RESEND_INVITATION` và `CANCEL_INVITATION`.
2. **Application Layer (`CleanArchCqrs.Application.Features.Invitations`):**
   * **Scope Guard:** Kiểm tra kết hợp giữa `CreatedByUserId == caller.UserId` VÀ phân cấp quản trị `caller.Role` / `caller.TenantId` / `caller.DepartmentId`.
   * **Smart Cleanup Engine:** Tự động nhận diện tài khoản mới (Hard-Delete User, UserRoles, UserStorageQuota) hoặc cựu nhân sự (Unlink Tenant/Department, Deactivate, thu hồi Quota).
   * **Token Coordination:** Gọi `IInvitationIssuer.IssueAsync` và `IInvitationIssuer.RevokeAsync`.
3. **Interface Layer (`CleanArchCqrs.API`):**
   * Controller mới: `Controllers/InvitationsController.cs` kế thừa `ApiControllerBase` với các attribute `[Authorize]`.
   * Controller cũ: `Controllers/Admin/TenantsController.cs` giữ nguyên 2 route cũ, bên trong tìm `pendingUser` và dispatch qua MediatR `CancelInvitationCommand` / `ResendInvitationCommand`.
4. **Infrastructure Layer (`CleanArchCqrs.Infrastructure`):**
   * Thực thi trong `IExecutionStrategy` để chống lỗi transient database.

---

## 2. REQ-to-Component Mapping

| Requirement (EARS) | Thành phần Kỹ thuật (Component) | Phương thức / Trách nhiệm | File Path |
| :--- | :--- | :--- | :--- |
| **EARS-01, 02, 03** | `InvitationsController`, `ICurrentUserService` | Kiểm tra JWT Authentication & Vai trò được phép (`SystemAdmin`, `TenantAdmin`, `DepartmentAdmin`). | `src/CleanArchCqrs.API/Controllers/InvitationsController.cs` |
| **EARS-04, 05, 06** | `InvitationScopeGuard` (Application Helper) | Chặn IDOR: Kiểm tra ranh giới TenantId, DepartmentId và cấp bậc Role. | `src/CleanArchCqrs.Application/Features/Invitations/Common/InvitationScopeGuard.cs` |
| **EARS-07A/B/C** | `ResendInvitationCommandHandler` | Xác thực Originator (`CreatedByUserId == caller.Id`) hoặc Scope Thẩm quyền hợp lệ trước khi gửi lại. | `src/CleanArchCqrs.Application/Features/Invitations/Commands/ResendInvitation/ResendInvitationCommandHandler.cs` |
| **EARS-08, 09** | `ResendInvitationCommandValidator` | Chặn tài khoản đã Active (`400`) và kiểm tra Rate Limit 120s (`429`). | `src/CleanArchCqrs.Application/Features/Invitations/Commands/ResendInvitation/ResendInvitationCommandValidator.cs` |
| **EARS-10, 11, 12** | `ResendInvitationCommandHandler`, `IInvitationIssuer`, `IEmailService` | Vô hiệu token cũ, cấp token mới 48h, gửi Gmail, ghi AuditLog. | `src/CleanArchCqrs.Application/Features/Invitations/Commands/ResendInvitation/ResendInvitationCommandHandler.cs` |
| **EARS-13A-E** | `CancelInvitationCommandHandler` | Xác thực Originator (`CreatedByUserId`) hoặc Hierarchical Scope; từ chối `403` nếu không có quyền. | `src/CleanArchCqrs.Application/Features/Invitations/Commands/CancelInvitation/CancelInvitationCommandHandler.cs` |
| **EARS-14, 15** | `CancelInvitationCommandHandler`, `IInvitationIssuer` | Kiểm tra chưa active; thu hồi toàn bộ token liên quan qua `IInvitationIssuer`. | `src/CleanArchCqrs.Application/Features/Invitations/Commands/CancelInvitation/CancelInvitationCommandHandler.cs` |
| **EARS-16** | `CancelInvitationCommandHandler` | **Smart Cleanup người ngoài:** Xóa UserRoles, UserStorageQuota (hoàn trả Quota), xóa bản ghi User. | `src/CleanArchCqrs.Application/Features/Invitations/Commands/CancelInvitation/CancelInvitationCommandHandler.cs` |
| **EARS-17** | `CancelInvitationCommandHandler` | **Smart Cleanup cựu nhân sự:** Gỡ `TenantId=null`, `DepartmentId=null`, `IsActive=false`, thu hồi Quota thừa. | `src/CleanArchCqrs.Application/Features/Invitations/Commands/CancelInvitation/CancelInvitationCommandHandler.cs` |
| **EARS-18** | `CancelInvitationCommandHandler`, `AuditLog` | Ghi nhận AuditLog `CANCEL_INVITATION` lưu rõ phương thức dọn dẹp. | `src/CleanArchCqrs.Application/Features/Invitations/Commands/CancelInvitation/CancelInvitationCommandHandler.cs` |
| **EARS-19, 20, 21**| `GetPendingInvitationsQueryHandler` | Truy vấn phân trang danh sách Pending theo Scope của caller, tính cờ `IsExpired`. | `src/CleanArchCqrs.Application/Features/Invitations/Queries/GetPendingInvitations/GetPendingInvitationsQueryHandler.cs` |
| **EARS-22, 23** | `TenantsController` | Facade tương thích ngược: Tìm pending user của Tenant rồi gọi Command mới. | `src/CleanArchCqrs.API/Controllers/Admin/TenantsController.cs` |

---

## 3. Data Flow Diagrams & State Change Classification

### 3.1 Data Flow 1: Gửi lại Lời mời (`ResendInvitation`)
`Client (JWT)` $\rightarrow$ `InvitationsController.Resend(userId)` $\rightarrow$ `ResendInvitationCommand` $\rightarrow$ `ScopeGuard.Validate(caller, target)` $\rightarrow$ `EF Core (Check Rate Limit & Active)` $\rightarrow$ `IInvitationIssuer.IssueAsync(48h)` $\rightarrow$ `DB Commit (Update LastInvitationSentAt)` $\rightarrow$ `IEmailService.SendAsync(Gmail)` $\rightarrow$ `AuditLog (RESEND_INVITATION)` $\rightarrow$ `200 OK`.

### 3.2 Data Flow 2: Hủy Lời mời với Smart Cleanup (`CancelInvitation`)
`Client (JWT)` $\rightarrow$ `InvitationsController.Cancel(userId)` $\rightarrow$ `CancelInvitationCommand` $\rightarrow$ `ScopeGuard.Validate(caller, target)` $\rightarrow$ `EF Core (Check Active)` $\rightarrow$ `IInvitationIssuer.RevokeAsync()` $\rightarrow$ `Smart Cleanup Branch`:
* *Nhánh A (Người ngoài):* `RemoveRange(UserRoles)` $\rightarrow$ `RemoveRange(UserStorageQuotas)` $\rightarrow$ `Remove(User)`.
* *Nhánh B (Cựu nhân sự):* `TenantId = null` $\rightarrow$ `DepartmentId = null` $\rightarrow$ `IsActive = false` $\rightarrow$ Thu hồi Quota thừa.
$\rightarrow$ `DB Commit` $\rightarrow$ `AuditLog (CANCEL_INVITATION)` $\rightarrow$ `200 OK`.

### 3.3 State-Change Classification

| Luồng / Component | Loại Thay đổi Trạng thái | Yêu cầu Checkpoint / Giao dịch |
| :--- | :--- | :--- |
| `ResendInvitationCommand` | **Persistence Data Mutation** (Token mới, cập nhật `LastInvitationSentAt`) | Bọc trong ExecutionStrategy Transaction; gửi email sau commit. |
| `CancelInvitationCommand` (Smart Cleanup) | **Destructive / Irreversible Mutation** (Xóa User, Role, Quota nếu là người ngoài) | Bắt buộc chạy trong Database Transaction nguyên tử; kiểm tra kỹ `LastLoginAt` trước khi xóa cứng. |
| `GetPendingInvitationsQuery` | **None** (Read-only Projection) | `AsNoTracking()`, không sinh transaction hay lock bảng. |

---

## 4. Consistency Map

| Requirement | Plan Component | Expected Task | Exact Verification Command | Trace / Review Trigger |
| :--- | :--- | :--- | :--- | :--- |
| **EARS-01–06** | `InvitationScopeGuard` | Task T1: Khởi tạo DTOs, Commands, ScopeGuard Helper | `dotnet test --filter FullyQualifiedName~InvitationScopeGuardTests` | Chặn IDOR 100% |
| **EARS-07–12** | `ResendInvitationCommandHandler` | Task T2: Cài đặt Handler Resend & Rate Limit | `dotnet test --filter FullyQualifiedName~ResendInvitationTests` | Rate limit 120s & Token 48h |
| **EARS-13–18** | `CancelInvitationCommandHandler` | Task T3: Cài đặt Handler Cancel & Smart Cleanup | `dotnet test --filter FullyQualifiedName~CancelInvitationTests` | Zero Quota Leakage & Hard Delete Clean |
| **EARS-19–21** | `GetPendingInvitationsQueryHandler` | Task T4: Cài đặt Query danh sách Pending | `dotnet test --filter FullyQualifiedName~GetPendingInvitationsTests` | Phân trang & Scope filter |
| **EARS-22–23** | `InvitationsController`, `TenantsController` | Task T5: Cài đặt Controller & Facade | `dotnet build` | Backward compatibility |

---

## 5. Performance & Security Assessment (MANDATORY GATE)

### 5.1 EF Core Performance Risks (`/efcore-performance-reviewer`)
| Rule | Component | Risk | Mitigation | Spec Impact |
| :--- | :--- | :--- | :--- | :--- |
| `[N+1]` | `GetPendingInvitationsQueryHandler` | N+1 Query khi nạp RoleName và DepartmentName của danh sách User pending. | Dùng LINQ Projection (`.Select(u => new PendingInvitationDto { ... })`) để EF Core sinh 1 câu SQL `JOIN` duy nhất. Không dùng lazy loading hoặc client-side loop. | EARS-19 |
| `[PAGE]` | `GetPendingInvitationsQueryHandler` | Quét toàn bộ bảng nếu số lượng pending user lớn. | Áp dụng phân trang bắt buộc (`Skip((page - 1) * size).Take(size)`) với chỉ mục trên `(TenantId, DepartmentId, EmailConfirmed)`. | EARS-21 |
| `[ROUNDTRIP]` | `CancelInvitationCommandHandler` | Thực hiện nhiều query tuần tự để xóa Roles, Quotas và User. | Truy vấn nạp đồng thời `Include(u => u.UserRoles)` và thực thi xóa trong cùng 1 DbContext unit-of-work duy nhất (`SaveChangesAsync`). | EARS-16 |

### 5.2 API Security Risks - OWASP (`/api-security-auditor`)
| OWASP | Endpoint / Adapter | Risk | Mitigation | Spec Impact |
| :--- | :--- | :--- | :--- | :--- |
| `[A01] Broken Access Control` | `/api/invitations/{id}/cancel`, `/resend` | Tấn công IDOR: Caller sửa `userId` trên URL để hủy hoặc gửi lại tài khoản của Tenant/Department khác. | Đưa toàn bộ logic kiểm tra thẩm quyền `CreatedByUserId` và ranh giới `TenantId`/`DepartmentId` vào bên trong Application Handler (`InvitationScopeGuard`), không tin cậy input từ Client. | EARS-04, 05, 13E |
| `[A04] Insecure Design` | `/api/invitations/{id}/resend` | Spam Email Bombing làm cạn kiệt tài nguyên máy chủ thư hoặc đưa IP vào Blacklist. | Bắt buộc kiểm tra `LastInvitationSentAt` (Rate limit 120s tối thiểu giữa các lần gửi cho cùng một email). | EARS-09, NFR-RATE-01 |
| `[A03] Injection` | `GetPendingInvitationsQuery` | Kẻ xấu truyền chuỗi tìm kiếm độc hại trong `SearchTerm`. | Sử dụng EF Core Parameterized Queries (LINQ `.Contains(searchTerm)`), không dùng Raw SQL ghép chuỗi. | EARS-21 |

### 5.3 Persistence Performance Risks (`/sql-performance-tuner`)
| Rule | Adapter / Query | Risk | Mitigation | Spec Impact |
| :--- | :--- | :--- | :--- | :--- |
| `[INDEX]` | `Users` Table | Truy vấn lọc user pending theo `TenantId`, `DepartmentId`, `EmailConfirmed`, `IsActive` bị Table Scan. | Bảng `Users` đã có sẵn index trên `TenantId` và `DepartmentId`. Tận dụng tối đa Composite Filter `(TenantId, IsActive, EmailConfirmed)`. | EARS-19 |
| `[LOCK]` | `CancelInvitationCommandHandler` | Xóa User có thể gây Deadlock nếu có process khác đang đọc hoặc lock tài khoản. | Mở `ExecutionStrategy` với mức cô lập mặc định `ReadCommitted`, xóa nhanh theo khóa chính `Id`. | EARS-16 |

### 5.4 Trust Boundary & Security Findings (`/security-audit`)
| Boundary | Flow | Risk | Mitigation | Spec Impact |
| :--- | :--- | :--- | :--- | :--- |
| `Client -> API` | Caller JWT Payload | Token giả mạo hoặc claim role bị can thiệp. | Xác thực chữ ký số JWT tại ASP.NET Core Middleware; chỉ đọc thông tin từ `ICurrentUserService`. | EARS-01, 02 |
| `API -> Email Provider` | Gửi Email qua Gmail | Email service gặp lỗi gián đoạn mạng làm sập transaction CSDL. | Đặt `IEmailService.SendAsync` trong khối `try/catch` sau khi DB commit; ghi log warning nếu gửi mail lỗi, không rollback dữ liệu CSDL. | EARS-11, 12 |

> **Gate Decision:** `PASSED` (0 critical/high unmitigated risks). Mọi rủi ro đã có giải pháp triệt để ngay trong thiết kế.

---

## 6. Technical Risks & Mitigations

1. **Rủi ro Race Condition khi Hủy Lời mời đồng thời (Concurrent Cancel/Accept):**
   * *Nguy cơ:* Người dùng bấm kích hoạt email (`AcceptInvitation`) cùng lúc Quản trị viên bấm Hủy (`CancelInvitation`).
   * *Giải pháp:* Trước khi xóa, Handler kiểm tra lại trạng thái `user.EmailConfirmed || user.IsActive`. Nếu người dùng đã vừa kích hoạt xong, lập tức từ chối lệnh hủy và trả về lỗi `400 BadRequest`.
2. **Rủi ro Rò rỉ Hạn mức Quota (Quota Leakage):**
   * *Nguy cơ:* Xóa User mà không giải phóng `UserStorageQuota` khiến tổng dung lượng khả dụng của Phòng ban/Tổ chức bị suy hao.
   * *Giải pháp:* Cơ chế Smart Cleanup bắt buộc xóa bản ghi `UserStorageQuota` của user đó, tự động hoàn trả toàn bộ số byte chưa dùng về cho hạn mức chung của đơn vị.
3. **Rủi ro phá vỡ tương thích Frontend cũ:**
   * *Nguy cơ:* Các màn hình hiện tại đang gọi endpoint cũ tại `TenantsController` bị lỗi 404 nếu thay thế hoàn toàn.
   * *Giải pháp:* Giữ nguyên 2 action tại `TenantsController` làm facade chuyển tiếp, không làm thay đổi contract cũ.

---

## 7. Questions for Human Reviewer

### Q1: Vị trí lưu trữ thời điểm gửi thư mời gần nhất (`LastInvitationSentAt`)
- **Điều chưa rõ:** Spec quy định Rate Limit 120 giây giữa 2 lần gửi lại. Trường `LastInvitationSentAt` nên lưu trực tiếp trên bảng `Users` hay bảng `EmailVerificationTokens`?
- **Assumption hiện tại:** Đọc trực tiếp trường `UpdatedAt` / `CreatedAt` của bản ghi `EmailVerificationToken` mới nhất của người dùng này qua `_context.EmailVerificationTokens` (hoặc bổ sung trường `LastInvitationSentAt` trên User). Giải pháp lấy qua `EmailVerificationTokens.CreatedAt` không yêu cầu migrate DB schema mới.
- **Ảnh hưởng nếu assumption sai:** Nếu bắt buộc tạo cột mới trên bảng `Users`, cần sinh thêm 1 file EF Core Migration.
- **Câu hỏi cụ thể:** Bạn muốn tính Rate Limit dựa trên `CreatedAt` của Token trong bảng `EmailVerificationTokens` (không cần migration DB) hay muốn tạo cột `LastInvitationSentAt` mới trên bảng `Users`?

---

## 8. Frontend Architecture & File Structure (Cloud-DMS-FE)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement §10 task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Cung cấp giao diện cho cả 3 cấp quản trị để xem, gửi lại và hủy lời mời đang chờ, khớp 1-1 với 3 endpoint của `InvitationsController`.

**Architecture:** Một feature dùng chung `src/features/invitations/` chứa toàn bộ api/types/hook/components; ba portal hiện có chỉ *nhúng* bảng vào view quản lý người dùng sẵn có, không tự viết lại logic. Phân quyền hiển thị dựa trên `user.role` từ `AuthContext`; backend vẫn là nơi quyết định cuối cùng (403).

**Tech Stack:** React 19, TypeScript 5.7, Vite 8, Tailwind 4, axios (qua `@/api/axiosClient`), `lucide-react` cho icon. Không có `react-router` — điều hướng theo role trong `App.tsx` và theo tab state trong từng Portal.

**Spec:** `.sdd/features/user-lifecycle/invitation-lifecycle/SPEC.md` v1.0.0 (`APPROVED & LOCKED`)

### 8.1 Global Constraints

- Path alias: `@/*` tới `./src/*` (khai báo ở cả `tsconfig.json` và `vite.config.ts`).
- Mọi lệnh gọi API đi qua `apiClient` từ `@/api/axiosClient`. Interceptor đã `return response.data`, nên hàm api **không** được dùng `res.data` của axios; theo đúng chuẩn đang dùng trong repo: `return res?.value ?? res?.data ?? res`.
- Interceptor đã tự thêm `Idempotency-Key` cho mọi POST — **không** tự sinh lại trong feature này.
- Interceptor đã xử lý sẵn `401` (refresh 1 lần), `403`, `429`, `503` và trả về `Error(message)`. Feature chỉ cần bắt lỗi rồi đưa `(e as Error).message` vào toast.
- URL trong `API_ENDPOINTS` không chứa tiền tố `/api` (BASE_URL đã là `/api`).
- Toast dùng `const { toast } = useToast()` từ `@/hooks/useToast`.
- Component dùng lại `@/components/common` (`Button`, `Badge`, `Input`, `ModalWrapper`) và `@/components/feedback` (`ConfirmDialog`, `LoadingSpinner`). Không tạo primitive mới.
- Rate limit resend: **120000 ms**. Token lifetime: **48 giờ**. Page size mặc định: **20**.
- Toàn bộ chuỗi hiển thị cho người dùng viết bằng tiếng Việt, khớp thông điệp ở SPEC §6.

### 8.2 File Structure

| File | Trách nhiệm |
| :--- | :--- |
| `src/features/invitations/types/invitation.types.ts` | DTO khớp contract SPEC §5.1 + filter query |
| `src/features/invitations/api/invitationsApi.ts` | 3 hàm gọi API, unwrap theo chuẩn repo |
| `src/features/invitations/utils/resendCooldown.ts` | Tính thời gian còn phải chờ trước khi resend |
| `src/features/invitations/hooks/usePendingInvitations.ts` | State danh sách + phân trang + tìm kiếm + 2 action |
| `src/features/invitations/components/InvitationStatusBadge.tsx` | Badge trạng thái chờ / hết hạn + thời gian còn lại |
| `src/features/invitations/components/PendingInvitationsTable.tsx` | Bảng + ô tìm kiếm + phân trang + 2 nút hành động |
| `src/features/invitations/components/CancelInvitationModal.tsx` | Xác nhận hủy, nêu rõ hệ quả dọn dẹp |
| `src/features/invitations/index.ts` | Barrel export |
| `src/api/endpoints.ts` (modify) | Thêm nhóm `INVITATIONS` |

Ba điểm nhúng (modify, không tạo view/tab mới):

| Portal | File nhúng | Lý do |
| :--- | :--- | :--- |
| DepartmentAdmin | `src/features/department-admin/views/StaffManagementView.tsx` | Tab `staff` đã tồn tại trong `DepartmentNavTab` |
| TenantAdmin | `src/features/tenants/views/TenantUsersView.tsx` | Nơi TenantAdmin đã quản lý người dùng của Tenant |
| SystemAdmin | `src/features/system-admin/views/TenantManagementView.tsx` | Nơi SystemAdmin đã quản lý Tenant và TenantAdmin |

### 8.3 Review Focus

Năm lớp đầu vào mà SPEC hàm ý nhưng không mô tả hành vi UI, xếp theo mức dễ gây khó chịu nhất cho người dùng:

1. **Bấm "Gửi lại" hai lần trong 120s** — nút phải tự khóa và đếm ngược, không để người dùng ăn lỗi `429` rồi đoán phải chờ bao lâu. (phủ ở Task F3, F5)
2. **`lastInvitationSentAt` là `null`** (lời mời chưa từng được gửi lại) — không được coi là "vừa gửi xong" rồi khóa nút vĩnh viễn. (phủ ở Task F3)
3. **Hủy lời mời xong nhưng hàng vẫn còn trên bảng** — sau khi hủy phải tải lại danh sách, nếu không người dùng sẽ bấm tiếp và nhận `404`. (phủ ở Task F4, F7)
4. **Trang cuối rỗng sau khi hủy hàng cuối cùng** — `pageNumber` phải lùi lại, không để bảng trắng trơn. (phủ ở Task F4)
5. **`tokenExpiresAt` đã qua nhưng `isExpired` do server trả về là `false`** (lệch giờ client/server) — badge phải tin `isExpired` của server, không tự tính lại. (phủ ở Task F5)

---

## 9. Frontend REQ-to-Component Mapping

| Requirement (EARS) | Thành phần Frontend | Trách nhiệm |
| :--- | :--- | :--- |
| **EARS-19** (danh sách theo scope) | `usePendingInvitations`, `PendingInvitationsTable` | Gọi `GET /invitations/pending`; **không** tự lọc theo scope ở client — server đã lọc. Client chỉ truyền `tenantId`/`departmentId` khi SystemAdmin muốn thu hẹp. |
| **EARS-20** (`IsExpired`, `RemainingTime`) | `InvitationStatusBadge` | Đọc `isExpired` từ response; hiển thị thời gian còn lại suy ra từ `tokenExpiresAt`. |
| **EARS-21** (phân trang + tìm kiếm) | `usePendingInvitations`, `PendingInvitationsTable` | `pageNumber`/`pageSize`/`searchTerm`; debounce ô tìm kiếm bằng `useDebounce` sẵn có ở `@/hooks`. |
| **EARS-07A/B** (quyền resend) | `PendingInvitationsTable` | Hiện nút cho `SystemAdmin`/`TenantAdmin`/`DepartmentAdmin`. Không tái hiện logic Originator ở client. |
| **EARS-09** (rate limit 120s) | `resendCooldown.ts`, `PendingInvitationsTable` | Khóa nút + đếm ngược dựa trên `lastInvitationSentAt` của chính hàng đó. |
| **EARS-10** (token mới 48h) | `usePendingInvitations.resend` | Sau khi thành công, toast kèm `newExpiresAt` rồi `reload()`. |
| **EARS-13A-E** (quyền cancel) | `CancelInvitationModal` | Gửi lệnh; lỗi `403` do interceptor dịch sẵn, chỉ cần toast. |
| **EARS-16 / EARS-17** (Smart Cleanup) | `CancelInvitationModal` | Cảnh báo trước khi hủy; sau khi hủy đọc `cleanupAction` để chọn thông điệp (xóa sạch tài khoản vs gỡ liên kết). |
| **EARS-02/03/06, §6 bảng lỗi** | `@/api/axiosClient` (đã có) | Không viết thêm xử lý lỗi HTTP trong feature. |
| **EARS-08 / EARS-14** (tài khoản đã kích hoạt) | `usePendingInvitations` | Không cần kiểm tra ở client: tài khoản đã kích hoạt không xuất hiện trong danh sách pending. Nếu hàng bị cũ, server trả `400` và interceptor đã dịch thành `Error(message)` để toast. |
| **EARS-01, 04, 05, 11, 12, 15, 18** | *(thuần backend)* | JWT, Scope Guard chống IDOR, gửi email, AuditLog và thu hồi token nằm hoàn toàn phía server. Ghi ở đây để người đọc biết là đã xét, không phải bỏ sót. |
| **EARS-22/23** (facade cũ) | *(không làm gì)* | `resendVacantTenantAdminInvitationApi` và `cancelVacantTenantAdminInvitationApi` đã tồn tại ở `src/features/system-admin/api/systemAdminCommands.ts` nhưng **chưa có UI nào gọi**. Plan này không xoá và không gọi chúng; màn hình mới dùng endpoint `/invitations/*` chung. |

---

## 10. Frontend Implementation Tasks

**Phụ thuộc:** Task F1-F6 chỉ cần `apiClient` được mock, nên làm được **trước khi** backend xong. Task F7 cần backend đã chạy để kiểm thử thủ công.

### Task F0: Dựng hạ tầng test cho FE

Repo FE hiện **không có test runner** (`package.json` chỉ có `dev`/`build`/`preview`/`lint`). Mọi task dưới đây cần một runner. Đây là **quyết định của người viết plan**, không phải yêu cầu từ SPEC — xem §11.3 Q-FE-01.

**Files:**
- Modify: `package.json`
- Modify: `vite.config.ts`
- Create: `src/test/setup.ts`

- [ ] **Step 1: Thêm devDependencies**

```bash
npm i -D vitest@3.2.4 jsdom@26.1.0 @testing-library/react@16.3.0 \
  @testing-library/dom@10.4.0 @testing-library/user-event@14.6.1 \
  @testing-library/jest-dom@6.6.3
```

- [ ] **Step 2: Thêm script vào `package.json`**

`"test": "vitest run"` và `"test:watch": "vitest"`.

- [ ] **Step 3: Thêm khối `test` vào `vite.config.ts`**

`environment: 'jsdom'`, `globals: true`, `setupFiles: ['./src/test/setup.ts']`. Alias `@` đã có sẵn, dùng lại.

- [ ] **Step 4: Tạo `src/test/setup.ts`**

Chỉ một dòng import `@testing-library/jest-dom/vitest`.

- [ ] **Step 5: Xác nhận runner chạy**

Run: `npm test`
Expected: exit 0 (báo "No test files found" là hợp lệ ở bước này)

- [ ] **Step 6: Commit**

```bash
git add package.json package-lock.json vite.config.ts src/test/setup.ts
git commit -m "chore(test): add vitest + testing-library harness"
```

---

### Task F1: DTO types & endpoints

**Files:**
- Create: `src/features/invitations/types/invitation.types.ts`
- Modify: `src/api/endpoints.ts`
- Test: `src/features/invitations/types/invitation.types.test.ts`

**Interfaces:**
- Consumes: `PagedResult<T>` từ `@/types/common.types`
- Produces: `PendingInvitationDto`, `ResendInvitationResultDto`, `CancelInvitationResultDto`, `InvitationCleanupAction`, `GetPendingInvitationsFilter`, `API_ENDPOINTS.INVITATIONS`

- [ ] **Step 1: Viết test đang fail**

```ts
import { API_ENDPOINTS } from '@/api/endpoints';

describe('API_ENDPOINTS.INVITATIONS', () => {
  it('builds the resend route without an /api prefix', () => {
    expect(API_ENDPOINTS.INVITATIONS.RESEND('abc')).toBe('/invitations/abc/resend');
  });
  it('builds the cancel route', () => {
    expect(API_ENDPOINTS.INVITATIONS.CANCEL('abc')).toBe('/invitations/abc/cancel');
  });
  it('exposes the pending route', () => {
    expect(API_ENDPOINTS.INVITATIONS.PENDING).toBe('/invitations/pending');
  });
});
```

- [ ] **Step 2: Chạy test để xác nhận fail**

Run: `npx vitest run src/features/invitations/types/invitation.types.test.ts`
Expected: FAIL — `INVITATIONS` undefined

- [ ] **Step 3: Thêm nhóm `INVITATIONS` vào `API_ENDPOINTS`**

```ts
INVITATIONS: {
  PENDING: '/invitations/pending',
  RESEND: (userId: string) => `/invitations/${userId}/resend`,
  CANCEL: (userId: string) => `/invitations/${userId}/cancel`,
},
```

- [ ] **Step 4: Tạo `invitation.types.ts`**

Khai báo đúng theo SPEC §5.1, tên trường camelCase. `PendingInvitationDto` gồm: `userId`, `fullName`, `email`, `roleName`, `tenantId`, `tenantName`, `departmentId`, `departmentName`, `quotaBytes: number`, `createdAt: string`, `lastInvitationSentAt: string | null`, `tokenExpiresAt: string`, `isExpired: boolean`. `InvitationCleanupAction` là union của hai chuỗi `HARD_DELETED` và `UNLINKED_FORMER_EMPLOYEE` (giá trị theo DTO ở SPEC §5.1). `GetPendingInvitationsFilter` gồm `tenantId?`, `departmentId?`, `searchTerm?`, `pageNumber?`, `pageSize?`.

- [ ] **Step 5: Chạy test để xác nhận pass**

Run: `npx vitest run src/features/invitations/types/invitation.types.test.ts`
Expected: PASS (3 tests)

- [ ] **Step 6: Commit**

```bash
git add src/features/invitations/types src/api/endpoints.ts
git commit -m "feat(invitations): add DTO types and API endpoints"
```

---

### Task F2: `invitationsApi`

**Files:**
- Create: `src/features/invitations/api/invitationsApi.ts`
- Test: `src/features/invitations/api/invitationsApi.test.ts`

**Interfaces:**
- Consumes: Task F1 types; `apiClient` từ `@/api/axiosClient`
- Produces:
  - `invitationsApi.getPending(filter?: GetPendingInvitationsFilter): Promise<PagedResult<PendingInvitationDto>>`
  - `invitationsApi.resend(targetUserId: string): Promise<ResendInvitationResultDto>`
  - `invitationsApi.cancel(targetUserId: string): Promise<CancelInvitationResultDto>`

- [ ] **Step 1: Viết test đang fail**

Mock `@/api/axiosClient` bằng `vi.mock`, lấy `mockGet` / `mockPost` ra để assert.

```ts
it('getPending normalizes an empty payload to a safe PagedResult', async () => {
  mockGet.mockResolvedValue(undefined);
  const res = await invitationsApi.getPending();
  expect(res.items).toEqual([]);
  expect(res.totalCount).toBe(0);
});
it('getPending unwraps a Result-wrapped payload', async () => {
  mockGet.mockResolvedValue({ value: { items: [{ userId: 'u1' }], totalCount: 1 } });
  expect((await invitationsApi.getPending()).items).toHaveLength(1);
});
it('getPending sends the default paging params', async () => {
  mockGet.mockResolvedValue({ items: [], totalCount: 0 });
  await invitationsApi.getPending();
  expect(mockGet).toHaveBeenCalledWith('/invitations/pending', {
    params: { tenantId: undefined, departmentId: undefined, searchTerm: undefined, pageNumber: 1, pageSize: 20 },
  });
});
it('getPending sends an empty searchTerm as undefined', async () => {
  mockGet.mockResolvedValue({ items: [], totalCount: 0 });
  await invitationsApi.getPending({ searchTerm: '' });
  expect(mockGet.mock.calls[0][1].params.searchTerm).toBeUndefined();
});
it('resend posts to the resend route', async () => {
  mockPost.mockResolvedValue({ targetUserId: 'u1' });
  await invitationsApi.resend('u1');
  expect(mockPost).toHaveBeenCalledWith('/invitations/u1/resend');
});
it('cancel returns the cleanup action', async () => {
  mockPost.mockResolvedValue({ cleanupAction: 'HARD_DELETED' });
  expect((await invitationsApi.cancel('u1')).cleanupAction).toBe('HARD_DELETED');
});
```

- [ ] **Step 2: Chạy test để xác nhận fail**

Run: `npx vitest run src/features/invitations/api/invitationsApi.test.ts`
Expected: FAIL — module không tồn tại

- [ ] **Step 3: Cài đặt `invitationsApi`**

Theo đúng khuôn `src/features/quota/api/quotaApi.ts`: object literal, mỗi method `async`, unwrap `res?.value ?? res?.data ?? res`. `getPending` trả về object đã chuẩn hoá đủ 6 trường của `PagedResult` với giá trị mặc định an toàn (`items: []`, `totalCount: 0`, `pageNumber: 1`, `totalPages: 1`, `hasPreviousPage: false`, `hasNextPage: false`).

- [ ] **Step 4: Chạy test để xác nhận pass**

Run: `npx vitest run src/features/invitations/api/invitationsApi.test.ts`
Expected: PASS (6 tests)

- [ ] **Step 5: Commit**

```bash
git add src/features/invitations/api
git commit -m "feat(invitations): add invitationsApi client"
```

---

### Task F3: Tiện ích cooldown resend

**Files:**
- Create: `src/features/invitations/utils/resendCooldown.ts`
- Test: `src/features/invitations/utils/resendCooldown.test.ts`

**Interfaces:**
- Produces: `RESEND_COOLDOWN_MS = 120000`; `resendCooldownRemainingMs(lastInvitationSentAt: string | null, now?: Date): number`

> Lý do tồn tại: interceptor ở `axiosClient` dịch `429` thành thông điệp "thử lại sau {retry-after ?? 60} giây", mà SPEC không quy định backend gửi header `Retry-After` — nếu thiếu header, người dùng sẽ thấy "60 giây" trong khi ngưỡng thật là 120. Tính cooldown từ `lastInvitationSentAt` có sẵn trong `PendingInvitationDto` tránh phụ thuộc vào header đó hoàn toàn.

- [ ] **Step 1: Viết test đang fail**

```ts
const NOW = new Date('2026-11-13T10:00:00Z');

it('returns 0 when the invitation was never resent', () => {
  expect(resendCooldownRemainingMs(null, NOW)).toBe(0);
});
it('returns 0 once 120s have fully elapsed', () => {
  expect(resendCooldownRemainingMs('2026-11-13T09:58:00Z', NOW)).toBe(0);
});
it('returns the remainder mid-cooldown', () => {
  expect(resendCooldownRemainingMs('2026-11-13T09:59:30Z', NOW)).toBe(90000);
});
it('clamps a future timestamp to the full cooldown', () => {
  expect(resendCooldownRemainingMs('2026-11-13T10:05:00Z', NOW)).toBe(RESEND_COOLDOWN_MS);
});
it('returns 0 for an unparseable timestamp', () => {
  expect(resendCooldownRemainingMs('not-a-date', NOW)).toBe(0);
});
```

- [ ] **Step 2: Chạy test để xác nhận fail**

Run: `npx vitest run src/features/invitations/utils/resendCooldown.test.ts`
Expected: FAIL — module không tồn tại

- [ ] **Step 3: Cài đặt `resendCooldownRemainingMs`**

Kẹp kết quả vào khoảng từ 0 đến `RESEND_COOLDOWN_MS`. `NaN` sau khi parse thì trả `0` — ưu tiên cho người dùng thao tác được hơn là khóa nút vì dữ liệu lỗi.

- [ ] **Step 4: Chạy test để xác nhận pass**

Run: `npx vitest run src/features/invitations/utils/resendCooldown.test.ts`
Expected: PASS (5 tests)

- [ ] **Step 5: Commit**

```bash
git add src/features/invitations/utils
git commit -m "feat(invitations): add resend cooldown helper"
```

---

### Task F4: Hook `usePendingInvitations`

**Files:**
- Create: `src/features/invitations/hooks/usePendingInvitations.ts`
- Test: `src/features/invitations/hooks/usePendingInvitations.test.tsx`

**Interfaces:**
- Consumes: Task F2 `invitationsApi`; `useDebounce` từ `@/hooks`
- Produces: `usePendingInvitations(initial?: GetPendingInvitationsFilter)` trả về
  `{ items, totalCount, pageNumber, totalPages, isLoading, error, searchTerm, setSearchTerm, setPageNumber, reload, resend, cancel }`
  với `resend(userId: string): Promise<ResendInvitationResultDto>` và `cancel(userId: string): Promise<CancelInvitationResultDto>`, cả hai đều `reload()` sau khi thành công.

- [ ] **Step 1: Viết test đang fail**

Dùng `renderHook` + `waitFor`, mock `invitationsApi`.

```ts
it('loads the first page on mount', async () => {});
it('exposes the error message when loading fails', async () => {});
it('reloads after a successful resend', async () => {});
it('reloads after a successful cancel', async () => {});
it('steps back a page when the last row of a non-first page is cancelled', async () => {
  // pageNumber 2, trang chỉ còn 1 hàng -> sau cancel, pageNumber === 1
});
it('does not reload when cancel rejects', async () => {});
it('treats a null lastInvitationSentAt row as resendable', async () => {});
```

- [ ] **Step 2: Chạy test để xác nhận fail**

Run: `npx vitest run src/features/invitations/hooks/usePendingInvitations.test.tsx`
Expected: FAIL — module không tồn tại

- [ ] **Step 3: Cài đặt hook**

`useEffect` nạp lại khi `pageNumber` hoặc `searchTerm` (đã debounce 300ms) đổi. Giữ `pageSize = 20` cố định. Khi `cancel` thành công và trang đang hiển thị chỉ còn 1 phần tử ở trang lớn hơn 1, giảm `pageNumber` đi 1 thay vì `reload()` một trang rỗng. Lỗi lấy từ `(e as Error).message` vì interceptor đã dịch sẵn.

- [ ] **Step 4: Chạy test để xác nhận pass**

Run: `npx vitest run src/features/invitations/hooks/usePendingInvitations.test.tsx`
Expected: PASS (7 tests)

- [ ] **Step 5: Commit**

```bash
git add src/features/invitations/hooks
git commit -m "feat(invitations): add usePendingInvitations hook"
```

---

### Task F5: `InvitationStatusBadge` + `PendingInvitationsTable`

**Files:**
- Create: `src/features/invitations/components/InvitationStatusBadge.tsx`
- Create: `src/features/invitations/components/PendingInvitationsTable.tsx`
- Create: `src/features/invitations/index.ts`
- Test: `src/features/invitations/components/PendingInvitationsTable.test.tsx`

**Interfaces:**
- Consumes: Task F3 `resendCooldownRemainingMs`, Task F4 hook, `Badge`/`Button`/`Input` từ `@/components/common`, `LoadingSpinner` từ `@/components/feedback`, `@/utils/quotaUnitUtils` để format `quotaBytes`
- Produces:
  - `InvitationStatusBadge({ isExpired, tokenExpiresAt }: { isExpired: boolean; tokenExpiresAt: string })`
  - `PendingInvitationsTable({ tenantId, departmentId, onCancelRequested }: { tenantId?: string; departmentId?: string; onCancelRequested: (inv: PendingInvitationDto) => void })`
  - barrel export cả hai cộng `invitationsApi` và types

- [ ] **Step 1: Viết test đang fail**

```ts
it('renders one row per pending invitation with email and role', async () => {});
it('shows the expired badge when isExpired is true even if tokenExpiresAt is in the future', async () => {});
it('disables the resend button while the 120s cooldown is active', async () => {});
it('enables the resend button when lastInvitationSentAt is null', async () => {});
it('calls onCancelRequested with the row when the cancel button is clicked', async () => {});
it('renders the empty state when there are no pending invitations', async () => {});
```

- [ ] **Step 2: Chạy test để xác nhận fail**

Run: `npx vitest run src/features/invitations/components/PendingInvitationsTable.test.tsx`
Expected: FAIL — module không tồn tại

- [ ] **Step 3: Cài đặt hai component**

`InvitationStatusBadge`: `isExpired` thì `Badge` đỏ với chữ "Đã hết hạn"; ngược lại `Badge` vàng với chữ "Đang chờ" kèm số giờ còn lại suy ra từ `tokenExpiresAt`. Cột bảng: Họ tên, Email, Vai trò, Phòng ban, Hạn mức, Trạng thái, Hành động. Nút "Gửi lại" disabled khi `resendCooldownRemainingMs(row.lastInvitationSentAt) > 0`, nhãn hiện số giây còn lại. Ô tìm kiếm bind `searchTerm`. Trạng thái rỗng hiển thị "Không có lời mời nào đang chờ."

- [ ] **Step 4: Chạy test để xác nhận pass**

Run: `npx vitest run src/features/invitations/components/PendingInvitationsTable.test.tsx`
Expected: PASS (6 tests)

- [ ] **Step 5: Commit**

```bash
git add src/features/invitations/components src/features/invitations/index.ts
git commit -m "feat(invitations): add pending invitations table and status badge"
```

---

### Task F6: `CancelInvitationModal`

**Files:**
- Create: `src/features/invitations/components/CancelInvitationModal.tsx`
- Test: `src/features/invitations/components/CancelInvitationModal.test.tsx`

**Interfaces:**
- Consumes: `ModalWrapper` từ `@/components/common`, Task F1 types
- Produces: `CancelInvitationModal({ invitation, isSubmitting, onClose, onConfirm }: { invitation: PendingInvitationDto | null; isSubmitting: boolean; onClose: () => void; onConfirm: (userId: string) => void })`

- [ ] **Step 1: Viết test đang fail**

```ts
it('renders nothing when invitation is null', () => {});
it('shows the target email in the confirmation copy', () => {});
it('warns that the account and its quota may be removed', () => {});
it('calls onConfirm with the target user id', async () => {});
it('disables the confirm button while isSubmitting', () => {});
```

- [ ] **Step 2: Chạy test để xác nhận fail**

Run: `npx vitest run src/features/invitations/components/CancelInvitationModal.test.tsx`
Expected: FAIL — module không tồn tại

- [ ] **Step 3: Cài đặt modal**

Theo khuôn `src/features/department-admin/components/OffboardEmployeeModal.tsx`. Nội dung cảnh báo nêu cả hai hệ quả có thể xảy ra — xóa sạch tài khoản nếu người được mời chưa từng đăng nhập, hoặc gỡ liên kết tổ chức/phòng ban nếu là cựu nhân sự — và rằng hạn mức sẽ được hoàn trả. **Không** tự suy đoán nhánh nào sẽ chạy: server quyết định và trả về `cleanupAction`.

- [ ] **Step 4: Chạy test để xác nhận pass**

Run: `npx vitest run src/features/invitations/components/CancelInvitationModal.test.tsx`
Expected: PASS (5 tests)

- [ ] **Step 5: Commit**

```bash
git add src/features/invitations/components/CancelInvitationModal.tsx
git commit -m "feat(invitations): add cancel invitation confirmation modal"
```

---

### Task F7: Nhúng vào 3 Portal

**Files:**
- Modify: `src/features/department-admin/views/StaffManagementView.tsx`
- Modify: `src/features/tenants/views/TenantUsersView.tsx`
- Modify: `src/features/system-admin/views/TenantManagementView.tsx`
- Test: `src/features/invitations/components/invitationsIntegration.test.tsx`

**Interfaces:**
- Consumes: Task F5 `PendingInvitationsTable`, Task F6 `CancelInvitationModal`, Task F4 hook, `useToast` từ `@/hooks/useToast`

- [ ] **Step 1: Viết test đang fail**

```ts
it('shows a success toast carrying the new expiry after a resend', async () => {});
it('shows the hard-delete message when cleanupAction is HARD_DELETED', async () => {});
it('shows the unlink message when cleanupAction is UNLINKED_FORMER_EMPLOYEE', async () => {});
it('removes the cancelled row from the table after confirming', async () => {});
it('surfaces the interceptor error message when cancel is forbidden', async () => {});
```

- [ ] **Step 2: Chạy test để xác nhận fail**

Run: `npx vitest run src/features/invitations/components/invitationsIntegration.test.tsx`
Expected: FAIL

- [ ] **Step 3: Nhúng vào từng view**

Mỗi view thêm một khối có tiêu đề "Lời mời đang chờ" đặt dưới bảng người dùng hiện có, giữ state `invitationToCancel` cục bộ nối `PendingInvitationsTable.onCancelRequested` với `CancelInvitationModal`. `StaffManagementView` truyền `departmentId` từ `DepartmentContext`; `TenantUsersView` truyền `tenantId` từ `TenantContext`; `TenantManagementView` truyền `tenantId` của Tenant đang chọn, hoặc bỏ trống để xem toàn hệ thống. Toast lấy thông điệp từ `result.message` của server; khi cần phân biệt hệ quả thì dựa trên `result.cleanupAction`.

- [ ] **Step 4: Chạy toàn bộ test và typecheck**

Run: `npm test` rồi `npm run lint`
Expected: PASS cả hai, `tsc --noEmit` không báo lỗi

- [ ] **Step 5: Commit**

```bash
git add src/features/department-admin/views/StaffManagementView.tsx src/features/tenants/views/TenantUsersView.tsx src/features/system-admin/views/TenantManagementView.tsx src/features/invitations
git commit -m "feat(invitations): surface pending invitations in all three admin portals"
```

---

## 11. Frontend Risks, Decisions & Open Question

### 11.1 Quyết định của người viết plan (không phải yêu cầu từ SPEC)

1. **Một feature dùng chung, không phải ba bản sao.** `src/features/invitations/` được cả 3 portal nhúng. Lý do giống hệt lý do backend gom về một Feature: tránh trùng lặp logic cooldown và thông điệp dọn dẹp ở ba nơi.
2. **Không tạo tab/view mới.** Nhúng vào view quản lý người dùng sẵn có của từng portal — tránh phải sửa union type điều hướng, và giữ lời mời nằm cạnh danh sách người dùng, đúng ngữ cảnh người dùng đang làm việc.
3. **Cooldown tính từ `lastInvitationSentAt`, không dựa vào header `Retry-After`.** Xem ghi chú ở Task F3.
4. **Client không tái hiện Scope Guard.** Chỉ hiện/ẩn nút theo `user.role`; quyền thật do server quyết định. Tái hiện logic Originator ở client sẽ lệch khỏi backend ngay lần backend đổi quy tắc.
5. **Badge tin `isExpired` của server.** Không tự so `tokenExpiresAt` với giờ máy client, tránh sai khi lệch giờ.

### 11.2 Rủi ro

| Rủi ro | Giảm thiểu |
| :--- | :--- |
| Backend chưa có endpoint `/invitations/*` (`InvitationsController` hiện chưa tồn tại) nên Task F7 không kiểm thử thủ công được | Task F1-F6 mock `apiClient` nên làm song song được; chỉ xếp Task F7 sau khi backend Task T5 xong |
| `PendingInvitationDto.tokenExpiresAt` và `lastInvitationSentAt` phụ thuộc câu hỏi Q1 ở §7 chưa chốt | Nếu backend không cấp được 2 trường này thì `InvitationStatusBadge` và cooldown mất nguồn dữ liệu. Chốt Q1 trước khi bắt đầu Task F3 |
| Hai bộ giá trị `cleanupAction` khác nhau giữa SPEC §5.1 và EARS-18 | Plan này dùng bộ ở §5.1 (`HARD_DELETED` / `UNLINKED_FORMER_EMPLOYEE`) vì đó là contract của DTO mà FE deserialize |
| Thêm toolchain test vào repo FE làm nặng `node_modules` | FE hiện chưa có CI nên không ảnh hưởng pipeline; `vitest` dùng chung `vite.config.ts` đã có nên chi phí cấu hình gần như bằng 0 |

### 11.3 Open Question for Human Reviewer

#### Q-FE-01: Có đồng ý thêm test runner vào Cloud-DMS-FE?

- **Điều chưa rõ:** Repo FE hiện không có bất kỳ test runner nào (`package.json` chỉ có `dev`, `build`, `preview`, `lint`). Toàn bộ Task F1-F7 được viết theo TDD nên cần một runner.
- **Assumption hiện tại:** Thêm `vitest` + `@testing-library/react` + `jsdom` (Task F0). `vitest` tái sử dụng `vite.config.ts` sẵn có.
- **Ảnh hưởng nếu assumption sai:** Nếu không muốn thêm test toolchain, phải bỏ toàn bộ Step "viết test / chạy test" trong Task F1-F7 và chuyển sang kiểm thử thủ công; khi đó `npm run lint` (`tsc --noEmit`) là lưới an toàn duy nhất.
- **Câu hỏi cụ thể:** Bạn muốn thêm `vitest` + `@testing-library/react` vào FE (giữ nguyên plan như trên), hay bỏ các bước test và chỉ kiểm thử thủ công?

---

## Scoped corrective plan — INV-RESEND-SYNC-1 (2026-11-21)

The original broad plan review remains historical/pending; only this correction is authorized by ManhNT's explicit decision in `.sdd/reviews/resend-invitation-version-sync-2026-11-21.md`.

1. Persist canonical team/direct governance, scoped profile/constraints and task grants; do not alter the locked Constitution.
2. Move resend version increment, invitation issuance/outbox enqueue and audit creation into the existing authorization coordinator's persistence callback. The coordinator owns commit; the callback must not independently save.
3. Fail closed when the coordinator or caller identity is missing. Retain optional constructor shape for existing negative-path/test callers, but do not retain a successful uncoordinated resend fallback.
4. Send email only after the mutation call succeeds and the callback actually produced this request's token. An idempotency receipt for an already-started operation must not send a fabricated or replayed token.
5. Exercise tenant/global scope routing, repeated allowed resends, pre-callback failure, rolled-back issuance, callback ordering, absent coordinator, and existing guards. Use exact approved profile commands.
6. Write the recovery runbook and post-code review. MySQL/Redis integration, production projection repair, delivery approval and invitee-performed activation remain explicitly unverified until separately executed under review.

Traceability: REQ-RS-001..005 in the corrective SPEC addendum; execution and file boundaries in `TASKS.md`; no schema, dependency, DTO, Auth guard or frontend changes.

## AI Agent Recommendation

- **Status:** PENDING HUMAN REVIEW
- **Scope:** SDD Phase 2 Architecture Planning cho Feature `invitation-lifecycle` (`.sdd/features/user-lifecycle/invitation-lifecycle/PLAN.md`).
- **Recommendation:** Phê duyệt tài liệu PLAN.md v1.0.0 với thiết kế Clean Architecture, Scope Guard chống IDOR, Smart Cleanup Engine dọn sạch CSDL, phân tích Performance & Security Gate `PASSED` và duy trì tương thích ngược 100%; sẵn sàng chuyển tiếp sang Pha 3 (`TASKS.md`).
- **Evidence:**
  - Kế thừa toàn bộ 23 mệnh đề EARS và Feature Lock từ `SPEC.md` đã `APPROVED & LOCKED`.
  - Kết quả kiểm định Performance & Security Gate đạt 100% tiêu chuẩn (0 rủi ro không có phương án kiểm soát).
  - Không phá vỡ các API endpoint hiện hành của SystemAdmin.
- **Required human decision:** Human reviewer xem xét và phê duyệt `PLAN.md` v1.0.0, đồng thời quyết định câu hỏi kỹ thuật tại Section 7 để tiến hành phân rã công việc (`TASKS.md`).

---

## Human Final Review

- **Status:** PENDING
- **Decision:** [Pending Human Review]
- **Reviewer:** [Authorized Human Reviewer]
- **Reviewed at:** [Unreviewed]
- **Follow-up:** [Pending]

