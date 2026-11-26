# Kế hoạch triển khai khắc phục 8 lỗi từ Review toàn diện (SDD Phase 2 — PLAN)

> **Feature slug:** `code-review-remediation`  
> **Status:** `PENDING HUMAN REVIEW`  
> **Target Date:** 19/10/2026  
> **Methodology:** SDD Phase 2 (Clean Architecture + CQRS + Architecture Profile Gate)

---

## 1. Architectural Approach & Rationale

1. **Clean Architecture & Phân tầng nghiêm ngặt:**
   * **Domain:** Giữ nguyên các Entity cốt lõi (`User`, `Role`, `Department`, `AuditLog`, `UserStorageQuota`), bảo toàn các logic bất biến.
   * **Application:** Là trung tâm điều phối nghiệp vụ. Mọi truy vấn/thay đổi trạng thái đi qua CQRS (`IRequest<Result<T>>`), xác thực qua FluentValidation, kiểm soát phân quyền ngữ cảnh thông qua `ICurrentUserService` và `IFileAccessContextResolver`.
   * **Infrastructure:** Đóng gói MySQL EF Core adapter, Redis token/session cache, Qdrant vector search client. Xử lý bắt ngoại lệ concurrency (`DbUpdateException`) tại biên adapter để chuyển đổi thành Result failure nghiệp vụ trước khi văng ra ngoài.
   * **API / Presentation:** Controllers chỉ nhận request, chuyển qua MediatR và ánh xạ `Result<T>` sang mã phản hồi HTTP chuẩn (200, 400, 403, 404, 409).

2. **Nguyên tắc cốt lõi (Constitution & Clean Code):**
   * **Fail-closed & Anti-IDOR:** Quyền truy cập tài nguyên (Audit logs, Quota, Files) luôn bắt buộc kiểm tra `TenantId` và `DepartmentId` từ danh tính đã xác thực (`ICurrentUserService`), không tin tưởng `DepartmentId` từ client route/query param đối với vai trò dưới TenantAdmin.
   * **Concurrency Safety (Chống TOCTOU / Race condition):** Sử dụng kết hợp Concurrency Locking ở tầng Application và Unique Constraints ở tầng CSDL để đảm bảo tính bất biến "Mỗi phòng ban chỉ có 1 Trưởng phòng" và "Email là duy nhất".
   * **Passwordless / SSO First Consistency:** Xem Google SSO là phương thức xác thực bình đẳng với Password. Bất kể kích hoạt qua link AcceptInvitation hay Google OAuth Sign-In lần đầu, người dùng đều phải được cấp phát đầy đủ tài nguyên (`UserStorageQuota`) theo đúng quy trình onboarding.

---

## 2. REQ-to-Component Mapping

| Mã REQ | Vấn đề từ Review | Layer | Component / File Path | Tóm tắt thay đổi |
| :--- | :--- | :--- | :--- | :--- |
| **REQ-FIX-01** | [IDOR] Manager đọc được audit log phòng khác | Application & API | [`GetAuditLogsQuery.cs`](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Application/Features/SystemAdmin/Queries/GetAuditLogs/GetAuditLogsQuery.cs) | Ghim `effectiveDepartmentId` theo caller nếu caller là `Manager` hoặc `DepartmentAdmin`. Chặn IDOR chéo phòng ban. |
| **REQ-FIX-02** | [Race condition] Tạo trùng 2 DepartmentAdmin | Application & Infra | [`CreateDepartmentAdminCommandHandler.cs`](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/CreateDepartmentAdmin/CreateDepartmentAdminCommandHandler.cs) | Bọc kiểm tra bằng Concurrency Lock / Transaction Isolation hoặc kiểm tra trạng thái Trưởng phòng trên bản ghi Department. |
| **REQ-FIX-03** | [Quota] Tự cấp toàn bộ quota Tenant còn lại | Application | [`CreateDepartmentAdminCommandHandler.cs`](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/CreateDepartmentAdmin/CreateDepartmentAdminCommandHandler.cs) | Nếu `StorageQuotaBytes` để trống ở luồng self-setup, gán mặc định `personalQuotaBytes = 0L`. |
| **REQ-FIX-04** | [Auth] AcceptInvitation không bắt buộc mật khẩu | Application | [`AcceptInvitationCommand.cs`](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Application/Users/Commands/AcceptInvitation/AcceptInvitationCommand.cs) | **Giữ nguyên By-Design**: Chuẩn hóa tài liệu/comment xác nhận hỗ trợ chế độ Passwordless / Google Sign-In. |
| **REQ-FIX-05** | [SSO] Google Sign-In bỏ qua khởi tạo Quota | Infrastructure | [`GoogleAuthService.cs`](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Infrastructure/Services/Auth/GoogleAuthService.cs) | Tích hợp kiểm tra và khởi tạo `UserStorageQuota` cho user khi tự kích hoạt qua Google Sign-In lần đầu. |
| **REQ-FIX-06** | [TOCTOU] Trùng email khi tạo user trả lỗi HTTP 500 | Application | [`CreateDepartmentAdminCommandHandler.cs`](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/CreateDepartmentAdmin/CreateDepartmentAdminCommandHandler.cs) | Bọc `SaveChangesAsync` bằng `try ... catch (DbUpdateException)` bắt lỗi MySQL 1062 Duplicate entry $\rightarrow$ trả Result Failure HTTP 409. |
| **REQ-FIX-07** | [Database] Lệch Unique Index bảng `Roles` | Infrastructure & Tests | [`RoleConfiguration.cs`](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Infrastructure/Persistence/Configurations/RoleConfiguration.cs), [`SearchReadSchemaTests.cs`](file:///d:/Ky%209/DoAn_2/Cloud-DMS/tests/CloudDms.IntegrationTests/Persistence/SearchReadSchemaTests.cs) | Xóa index `IX_Roles_Name` toàn cục, chuẩn hóa Unique Index `IX_Roles_TenantId_Name` cho Multi-tenant, cập nhật migration và test assert. |
| **REQ-FIX-08** | [Search] Semantic search bỏ qua filter `FolderId` | Application & Infra | [`QdrantVectorSearchService.cs`](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Infrastructure/Search/QdrantVectorSearchService.cs), [`SearchFilesQueryHandler.cs`](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Application/Features/Files/Queries/SearchFiles/SearchFilesQueryHandler.cs) | Bổ sung cơ chế pre-filter danh sách FileId theo Folder hoặc nới lỏng Vector Candidate Budget khi có `FolderId` để phục hồi Recall. |

---

## 3. Data Flow Chi tiết

```mermaid
sequenceDiagram
    autonumber
    actor Client as Người dùng / API Client
    participant Controller as Presentation (API Controller)
    participant Handler as Application Handler (CQRS)
    participant DB as Infrastructure (MySQL EF Core)

    Note over Client, DB: [REQ-FIX-01: Chống IDOR Audit Logs]
    Client->>Controller: GET /api/department/{deptId}/logs
    Controller->>Handler: Send(GetAuditLogsQuery)
    Handler->>Handler: Validate callerRole: Nếu Manager/DeptAdmin, ép effectiveDeptId = user.DepartmentId
    Handler->>DB: Query AuditLogs (Where TenantId == callerTenant && DepartmentId == effectiveDeptId)
    DB-->>Handler: PaginatedList<AuditLogDto>
    Handler-->>Controller: Result<PaginatedList<AuditLogDto>>.Success
    Controller-->>Client: HTTP 200 OK (Chỉ dữ liệu của phòng ban hợp lệ)

    Note over Client, DB: [REQ-FIX-05: Google SSO Onboarding & Quota]
    Client->>Controller: POST /api/auth/google/callback
    Controller->>Handler: Send(GoogleLoginCallbackCommand)
    Handler->>DB: Kiểm tra tài khoản & Pending Invitation
    alt Có pending invitation
        Handler->>DB: user.Active(), user.EmailConfirmed = true, inv.MarkAsUsed()
        Handler->>DB: Khởi tạo UserStorageQuota (nếu chưa có)
    end
    DB-->>Handler: Lưu phiên & cập nhật thành công
    Handler-->>Client: AccessToken + RefreshToken + User Profile đầy đủ
```

---

## 4. State-Change Classification

| Component / Flow | State-Change Category | Checkpoint Cần thiết | Ghi chú |
| :--- | :--- | :--- | :--- |
| `GetAuditLogsQueryHandler` | `none` (Read-only query) | Không | Chỉ điều chỉnh filter phân quyền chống lộ lọt thông tin. |
| `CreateDepartmentAdminCommandHandler` | `persistence schema / business-data mutation` | Có | Thay đổi logic phân bổ Quota cá nhân ban đầu & bắt lỗi trùng CSDL. |
| `GoogleAuthService.AuthenticateGoogleUserAsync` | `business-data mutation` | Có | Khởi tạo bản ghi `UserStorageQuota` cho user mới kích hoạt. |
| `RoleConfiguration` & Migration mới | `persistence schema mutation` | Có (Migration Gate) | Thay đổi Schema CSDL bảng `Roles` (Drop unique index toàn cục). |
| `QdrantVectorSearchService` & Handler | `none` (Query filter & budget) | Không | Không đổi schema Qdrant hay MySQL; cải thiện độ chính xác tìm kiếm. |

---

## 5. Consistency Map & Verification Matrix

| Requirement | Plan Component | Task dự kiến | Exact Verification Command | Trace / Test Evidence | Trigger Review |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **REQ-FIX-01** | `GetAuditLogsQueryHandler` | Task 1 | `dotnet test tests/CleanArchCqrs.Tests/DepartmentAdmin/DepartmentAdminSecurityTests.cs --filter "GetAuditLogs"` | Manager gọi chéo phòng ban nhận `Failure` | Post-code review |
| **REQ-FIX-02** | `CreateDepartmentAdminCommandHandler` | Task 2 | `dotnet test tests/CleanArchCqrs.Tests/TenantAdmin/CreateDepartmentAdminCommandHandlerTests.cs` | 2 thread đồng thời chỉ 1 thread thành công | Post-code review |
| **REQ-FIX-03** | `CreateDepartmentAdminCommandHandler` | Task 3 | `dotnet test tests/CleanArchCqrs.Tests/TenantAdmin/CreateDepartmentAdminCommandHandlerTests.cs` | Self-setup không truyền quota nhận `0L` | Post-code review |
| **REQ-FIX-04** | `AcceptInvitationCommandHandler` | Task 4 | `dotnet test tests/CleanArchCqrs.Tests/ --filter "AcceptInvitation"` | Chấp nhận lời mời không mật khẩu thành công | Post-code review |
| **REQ-FIX-05** | `GoogleAuthService` | Task 5 | `dotnet test tests/CloudDms.IntegrationTests/Authorization/AuthSessionIntegrationTests.cs` | User kích hoạt qua Google có `UserStorageQuota` | Post-code review |
| **REQ-FIX-06** | `CreateDepartmentAdminCommandHandler` | Task 6 | `dotnet test tests/CleanArchCqrs.Tests/TenantAdmin/CreateDepartmentAdminCommandHandlerTests.cs` | Double-submit ném `DbUpdateException` trả về Result.Failure | Post-code review |
| **REQ-FIX-07** | `RoleConfiguration` + Migration | Task 7 | `dotnet test tests/CloudDms.IntegrationTests/Persistence/SearchReadSchemaTests.cs` | Migration chạy sạch, assert index multi-tenant pass | Schema audit |
| **REQ-FIX-08** | `QdrantVectorSearchService` | Task 8 | `dotnet test tests/CloudDms.IntegrationTests/Files/SearchReadEndToEndTests.cs` | Semantic search trong folder trả về đúng file trong folder | Search benchmark |

---

## 6. Technical Risks & Mitigations

1. **Rủi ro 1: Deadlock khi khóa bản ghi chống Race Condition (REQ-FIX-02)**
   * *Nguy cơ:* Nếu dùng transaction isolation mức `Serializable` hoặc khóa cấp table, các thao tác tạo người dùng khác có thể bị timeout hoặc deadlock khi tải cao.
   * *Giải pháp giảm thiểu:* Sử dụng khóa mức hàng (row-level lock) trên bản ghi `Department` được chỉ định, hoặc lưu trữ cờ `HasAdmin` / `LeaderUserId` trên chính bảng `Department` với optimistic concurrency check (`RowVersion`).

2. **Rủi ro 2: Ảnh hưởng dữ liệu khi Drop Unique Index `IX_Roles_Name` (REQ-FIX-07)**
   * *Nguy cơ:* Migration drop index `IX_Roles_Name` nếu chạy trên cơ sở dữ liệu production cũ có thể bị lock bảng hoặc xung đột với các foreign key hiện tại.
   * *Giải pháp giảm thiểu:* Migration sử dụng câu lệnh an toàn `DROP INDEX IF EXISTS` qua raw SQL trong migration up, đồng thời bảo toàn index `IX_Roles_TenantId_Name`. Viết rollback down script an toàn.

3. **Rủi ro 3: Suy giảm hiệu năng tìm kiếm khi nới lỏng Vector Candidate Budget (REQ-FIX-08)**
   * *Nguy cơ:* Nếu tăng số lượng vector candidate lấy từ Qdrant từ 32 lên 128 hay 256 khi có `FolderId`, thời gian mạng và thời gian deserialize JSON payload từ Qdrant sẽ tăng lên.
   * *Giải pháp giảm thiểu:* Giữ nguyên timeout 4 giây cho nhánh semantic (`semanticDeadline`), nếu Qdrant phản hồi chậm sẽ tự động rơi vào chế độ `degraded = true` để trả kết quả từ keyword search mà không làm treo request của người dùng.

---

## 7. Questions for Human Reviewer (Bắt buộc theo SDD Plan)

### Q1: Chiến lược khóa ngăn chặn trùng DepartmentAdmin (REQ-FIX-02)
* **Điều chưa rõ:** Hiện tại `Department` chưa có trường `LeaderId` mà Trưởng phòng được xác định thông qua bảng trung gian `UserRoles` (`Role.Name == "DepartmentAdmin"`).
* **Assumption hiện tại:** Kế hoạch sẽ áp dụng khóa lạc quan/hàng tại `CreateDepartmentAdminCommandHandler` để kiểm tra và lưu trong cùng một DbContext Transaction mà không thay đổi cấu trúc bảng `Departments` hiện có (tránh migration lớn).
* **Ảnh hưởng nếu assumption sai:** Nếu bạn muốn đảm bảo 100% bằng ràng buộc CSDL cứng, chúng ta sẽ cần tạo thêm cột `LeaderId` (Nullable Guid) trên bảng `Departments` kèm Unique Constraint.
* **Câu hỏi cụ thể:** Bạn muốn giữ cách quản lý qua `UserRoles` + Transaction Lock trong code, hay muốn thêm cột `LeaderId` trực tiếp vào bảng `Departments` qua Migration?

### Q2: Quota khởi tạo cho user kích hoạt qua Google SSO (REQ-FIX-05)
* **Điều chưa rõ:** Khi user đăng nhập Google lần đầu để kích hoạt tài khoản pending, dung lượng `UserStorageQuota` nên lấy theo trần nào nếu tài khoản là DepartmentAdmin tự thiết lập?
* **Assumption hiện tại:** Nếu user thuộc phòng ban đã có hạn mức, quota cá nhân mặc định lấy theo hạn mức cấu hình của Tenant/Department. Nếu là self-setup chưa có phòng ban, mặc định cấp `0 Bytes` (tương tự REQ-FIX-03) cho tới khi phòng ban được tạo.
* **Ảnh hưởng nếu assumption sai:** Nếu cấp mặc định 10GB như luồng TenantAdmin cũ, tenant có thể bị thâm hụt quota khả dụng ngoài ý muốn.
* **Câu hỏi cụ thể:** Bạn có đồng ý với mức mặc định 0 Bytes cho tài khoản self-setup chưa gán phòng ban khi login bằng Google SSO không?

---

## 8. Lộ trình triển khai (Execution Phases)

* [ ] **Giai đoạn 1 (Bảo mật & Auth/SSO):**
  * Sửa lỗi #1 (IDOR Audit Log trong `GetAuditLogsQuery.cs`).
  * Sửa lỗi #5 (Khởi tạo `UserStorageQuota` trong `GoogleAuthService.cs`).
  * Cập nhật doc/comment cho lỗi #4 (Passwordless design).
* [ ] **Giai đoạn 2 (Toàn vẹn dữ liệu & Concurrency):**
  * Sửa lỗi #3 (Default Quota 0 Bytes cho self-setup).
  * Sửa lỗi #6 (Try-catch `DbUpdateException` trùng email trả về HTTP 409).
  * Sửa lỗi #2 (Khóa transaction chống tạo trùng DepartmentAdmin).
* [ ] **Giai đoạn 3 (Database Schema & Tests):**
  * Sửa lỗi #7 (Cập nhật `RoleConfiguration.cs`, tạo migration chuẩn hóa Multi-tenant Role Index, sửa assert test).
* [ ] **Giai đoạn 4 (Chất lượng tìm kiếm):**
  * Sửa lỗi #8 (Cải thiện recall semantic search khi có `FolderId`).
* [ ] **Giai đoạn 5 (Kiểm thử toàn diện):**
  * Chạy `dotnet test` toàn bộ solution. Báo cáo kết quả nghiệm thu.

---

## AI Agent Recommendation

- **Status:** `PENDING HUMAN REVIEW`
- **Scope:** 8 mục lỗi theo review toàn diện ngày 19/10/2026.
- **Next Action:** Chờ Human Reviewer xem xét, trả lời 2 câu hỏi kỹ thuật (Q1, Q2) và phê duyệt kế hoạch.

---

## Human Final Review

- **Decision:** `PENDING`
- **Reviewer:** `@project-owner`
- **UpdatedAt:** `2026-10-19 18:10:00`
- **Notes:** Đang chờ người dùng kiểm tra và ghi nhận quyết định phê duyệt để bắt đầu triển khai code.
