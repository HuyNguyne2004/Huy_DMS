# SDD Phase 0: Context Discovery — Quản lý Vòng đời Lời mời Toàn diện (Unified Invitation Lifecycle: Resend & Cancel with Smart Cleanup)

- **Module:** `UserLifecycle` (tương tác chéo giữa `SystemAdmin`, `TenantAdmin`, và `DepartmentAdmin`)
- **Feature Slug:** `invitation-lifecycle`
- **Version:** `1.0.0`
- **Scope:** Chuẩn hóa và hợp nhất toàn bộ quy trình quản lý vòng đời lời mời tham gia hệ thống Cloud-DMS (100% Invitation-First, Zero Self-Registration). Cung cấp cơ chế **Gửi lại lời mời (Resend Invitation)** và **Hủy lời mời (Cancel Invitation)** tích hợp **Dọn dẹp Thông minh (Smart Cleanup)** cho cả 3 cấp Quản trị viên: Quản trị viên Toàn hệ thống (`SystemAdmin`), Quản trị viên Doanh nghiệp (`TenantAdmin`), và Trưởng phòng ban (`DepartmentAdmin`), đảm bảo cách ly dữ liệu đa khách thuê (Multi-Tenancy) và bảo toàn hạn mức lưu trữ (Storage Quota).
- **Status:** `APPROVED`
- **Spec Depth Baseline:** `DETAILED`

---

## 1. Intent Packet (Mục tiêu Cốt lõi)

### WHAT (Hệ thống cần làm gì ở góc độ người dùng / nghiệp vụ)
Cung cấp giải pháp chuẩn hóa, tập trung duy nhất cho toàn bộ hệ thống để quản lý các lời mời tham gia Cloud-DMS từ thời điểm phát hành đến khi kích hoạt hoặc kết thúc:
1. **Gửi lại Lời mời (Resend Invitation):**
   - Cho phép người mời có thẩm quyền gửi lại email kích hoạt cho một tài khoản đang ở trạng thái chờ kích hoạt (`Pending`).
   - Hệ thống tự động thu hồi/hủy bỏ token cũ, sinh một token kích hoạt bảo mật mới với thời hạn chuẩn 48 giờ, và gửi email thông báo mới qua Gmail.
   - Cơ chế bảo vệ chống spam (Rate Limiting): Không cho phép gửi lại dồn dập (ví dụ: tối thiểu cách nhau 2 phút/lần).
2. **Hủy Lời mời & Dọn dẹp Thông minh (Cancel Invitation with Smart Cleanup):**
   - Cho phép người mời có thẩm quyền hủy bỏ lời mời đã gửi trước khi người nhận kích hoạt thành công.
   - **Kịch bản A (Người ngoài / Gửi nhầm email):** Nếu tài khoản chưa từng đăng nhập (`LastLoginAt == null`) và chưa từng xác nhận email (`EmailConfirmed == false`), hệ thống thực hiện dọn dẹp sạch sẽ:
     * Hủy token kích hoạt đang lưu hành.
     * Thu hồi và xóa bỏ các bản ghi phân bổ hạn mức lưu trữ tạm thời (`UserStorageQuota`).
     * Xóa các vai trò liên kết (`UserRole`).
     * Xóa bỏ bản ghi `User` tạm ra khỏi CSDL, đảm bảo không để lại tài khoản rác (Database Cleansing 100%).
   - **Kịch bản B (Cựu nhân sự cũ / Tái bổ nhiệm):** Nếu tài khoản đã từng hoạt động trước đó:
     * Thu hồi token lời mời.
     * Gỡ bỏ liên kết phòng ban/tổ chức hiện tại (`TenantId = null` hoặc `DepartmentId = null`).
     * Vô hiệu hóa tài khoản (`IsActive = false`), bảo toàn dữ liệu lịch sử danh tính (`Account Identity Preservation`).
3. **Phân quyền đa cấp nghiêm ngặt (Multi-tenant Scope Guard & IDOR Defense):**
   - `SystemAdmin`: Quản lý toàn bộ lời mời trong hệ thống, đặc biệt là lời mời `TenantAdmin` (kể cả trường hợp khuyết Admin - Vacant Tenant).
   - `TenantAdmin`: Chỉ được phép Resend/Cancel các lời mời thuộc chính Tenant của mình (mời Trưởng phòng ban `DepartmentAdmin`, mời nhân viên cấp Tenant). Tuyệt đối cấm thao tác xuyên Tenant.
   - `DepartmentAdmin`: Chỉ được phép Resend/Cancel các lời mời nhân viên (`Employee`) thuộc chính Tenant và Department do mình quản lý.
4. **Kiểm toán An ninh (Audit Logging):**
   - Tự động ghi nhận `AuditLog` chi tiết cho mọi hành động `INVITATION_RESENT` và `INVITATION_CANCELLED` kèm thông tin người thực hiện, lý do, và kết quả dọn dẹp dữ liệu.

### WHY (Động lực và Giá trị mang lại)
- **Giải quyết tình trạng phân mảnh mã nguồn:** Hiện tại chỉ có `SystemAdmin` sở hữu lệnh hủy/gửi lại lời mời cho TenantAdmin khuyết (`CancelVacantTenantAdminInvitation` / `ResendVacantTenantAdminInvitation`), trong khi TenantAdmin và DepartmentAdmin hoàn toàn thiếu công cụ này khi lỡ gửi nhầm email hoặc token 48h bị quá hạn.
- **Tuân thủ triệt để chính sách Zero Secret & Zero Self-Registration:** Hệ thống không cho phép người dùng tự đăng ký tự do, toàn bộ người dùng vào hệ thống đều qua Lời mời. Do đó, vòng đời lời mời cần được xem là một Subsystem hạng nhất.
- **Dọn sạch rác dữ liệu (Smart Cleanup):** Khi mời nhầm một email không tồn tại hoặc gửi nhầm người ngoài, hệ thống tự động xóa sạch quota và bản ghi user, tránh lãng phí hạn mức lưu trữ của tổ chức và phòng ban.
- **Trải nghiệm nhất quán (Seamless UX):** Tạo tiền đề cho Frontend xây dựng một Bảng Quản lý Lời mời đang chờ (*Pending Invitations Table*) đồng nhất trên giao diện System Admin, Tenant Admin và Department Admin.

### Definition of Done (DoD của Pha 0)
- [x] Làm rõ bức tranh nghiệp vụ toàn diện của Vòng đời Lời mời (Invitation Lifecycle) trên cả 3 cấp vai trò.
- [x] Xác lập cơ chế phân quyền theo ranh giới tổ chức/phòng ban (Scope Boundaries) chống IDOR.
- [x] Quy định chuẩn cơ chế Dọn dẹp Thông minh (Smart Cleanup) phân biệt giữa tài khoản rác tạo mới và cựu nhân sự cũ.
- [x] Xác định các trạng thái State Machine của một Lời mời (`PENDING`, `EXPIRED`, `CANCELLED`, `ACCEPTED`).
- [x] Hoàn thiện Domain Glossary, Business Rules, Methodology Profile và Open Questions.
- [x] Ghi nhận khối AI Agent Recommendation và Human Final Review ở trạng thái `PENDING HUMAN REVIEW`.

### Decision Owner
- Product Owner & Tech Lead (`@architecture-team`).

---

## 2. Business Context & User Pain Points

| Vấn đề / Nỗi đau (User Pain) | Kỳ vọng giải quyết (Desired Behavior) |
| :--- | :--- |
| **Gõ nhầm email khi mời nhân sự:** TenantAdmin hoặc DepartmentAdmin lỡ gõ sai email nhân viên mới. Hiện tại không có cách nào hủy lời mời này, dẫn đến tài khoản "ma" tồn tại mãi trong DB và chiếm giữ hạn mức lưu trữ (Quota). | **Nút "Hủy lời mời" (Cancel Invitation) kèm Smart Cleanup:** Cho phép hủy ngay lập tức. Hệ thống tự động xóa sạch tài khoản và hoàn trả hạn mức Quota đã cấp về cho quỹ chung của tổ chức/phòng ban. |
| **Email lời mời bị trôi hoặc hết hạn sau 48h:** Ứng viên/nhân viên không kịp kiểm tra hòm thư, token 48h hết hiệu lực. Quản trị viên không có nút để gửi lại, phải xóa nhân viên rồi tạo lại từ đầu rất phiền phức. | **Nút "Gửi lại lời mời" (Resend Invitation):** Cho phép bấm 1 click để vô hiệu token cũ, gia hạn token mới thêm 48 giờ và gửi lại email kích hoạt ngay lập tức. |
| **Logic bị phân mảnh và phân tán:** Hiện tại chỉ có `SystemAdmin` được viết riêng tính năng Resend/Cancel cho `TenantAdmin` khuyết (`CancelVacantTenantAdminInvitation`), các vai trò khác không dùng được. | **Chuẩn hóa thành 1 Feature chung:** Gom logic lõi vào Feature dùng chung, phân quyền theo Scope Caller, áp dụng đồng bộ cho cả SystemAdmin, TenantAdmin và DepartmentAdmin. |
| **Nguy cơ tấn công xuyên tổ chức (IDOR):** Nếu mở tính năng Resend/Cancel mà không kiểm soát ranh giới nghiêm ngặt, TenantAdmin của công ty A có thể hủy lời mời của công ty B. | **Chính sách Scope Guard nghiêm ngặt:** Handler tự động đối chiếu `TenantId` và `DepartmentId` của người gọi với đối tượng mục tiêu. Bất kỳ sự vi phạm ranh giới nào đều bị chặn đứng (`403 Forbidden`). |

---

## 3. Domain Glossary (Thuật ngữ Nghiệp vụ)

- **Invitation (Lời mời tham gia):** Bản ghi yêu cầu cấp quyền truy cập vào hệ thống Cloud-DMS gửi tới một email đích kèm theo vai trò (`TenantAdmin`, `DepartmentAdmin`, `Employee`), hạn mức lưu trữ ban đầu và ranh giới phòng ban/tổ chức.
- **Pending Invitation (Lời mời đang chờ):** Trạng thái lời mời đã được phát hành nhưng người nhận chưa kích hoạt (`EmailConfirmed == false && IsActive == false`).
- **Invitation Token:** Chuỗi mã an toàn ngẫu nhiên (64 ký tự hoặc cryptographic token qua `IInvitationIssuer`) có thời hạn sống chuẩn là 48 giờ.
- **Smart Cleanup (Dọn dẹp Thông minh):** Cơ chế phân loại người dùng khi hủy lời mời:
  * Nếu là tài khoản rác (chưa từng đăng nhập, chưa kích hoạt): Xóa vật lý bản ghi `User`, `UserRoles`, `UserStorageQuotas`.
  * Nếu là tài khoản cựu nhân sự (đã từng hoạt động trong hệ thống): Bảo toàn danh tính, chỉ gỡ vai trò và ngắt liên kết `TenantId` / `DepartmentId`.
- **Scope Guard (Ranh giới Thẩm quyền):**
  * `SystemAdmin Scope`: Toàn quyền hệ thống.
  * `TenantAdmin Scope`: Giới hạn trong cùng `TenantId` và chỉ tác động lên người dùng có vai trò cấp dưới (`DepartmentAdmin`, `Employee`).
  * `DepartmentAdmin Scope`: Giới hạn trong cùng `TenantId`, cùng `DepartmentId` và chỉ tác động lên vai trò `Employee`.

---

## 4. Architectural Workflows & State Transitions

### 4.1. Sơ đồ Vòng đời Lời mời (Invitation State Machine)

```mermaid
stateDiagram-v2
    [*] --> PENDING: Quản trị viên phát hành lời mời<br/>(Sinh Token 48h, User.IsActive = false)
    
    PENDING --> ACCEPTED: Người nhận nhấp link email & đặt mật khẩu<br/>(Token hợp lệ -> User.IsActive = true, EmailConfirmed = true)
    
    PENDING --> EXPIRED: Quá 48 giờ chưa kích hoạt<br/>(Token hết hiệu lực, User vẫn pending)
    
    EXPIRED --> PENDING: Quản trị viên bấm 'Resend Invitation'<br/>(Hủy token cũ, sinh token mới 48h, gửi lại email)
    
    PENDING --> PENDING: Quản trị viên bấm 'Resend Invitation' trước khi hết hạn<br/>(Làm mới token 48h, gửi lại email)
    
    PENDING --> CANCELLED: Quản trị viên bấm 'Cancel Invitation'<br/>(Thu hồi token + Kích hoạt Smart Cleanup)
    
    EXPIRED --> CANCELLED: Quản trị viên bấm 'Cancel Invitation'<br/>(Thu hồi token + Kích hoạt Smart Cleanup)
    
    CANCELLED --> [*]: Dọn dẹp hoàn tất (Xóa user rác hoặc gỡ liên kết)
    ACCEPTED --> [*]: Tài khoản hoạt động bình thường
```

### 4.2. Sơ đồ Luồng Xử lý Hủy Lời mời (Cancel Invitation with Smart Cleanup)

```mermaid
flowchart TD
    Start(["Quản trị viên bấm 'Hủy lời mời'"]) --> CheckAuth{"Kiểm tra quyền & Ranh giới (Scope Guard)"}
    
    CheckAuth -->|Vi phạm quyền / Khác Tenant / Vượt cấp| Deny["Trả lỗi 403 Forbidden"]
    CheckAuth -->|Hợp lệ| CheckState{"Kiểm tra User mục tiêu"}
    
    CheckState -->|Đã kích hoạt IsActive=true hoặc EmailConfirmed=true| DenyAlreadyActive["Từ chối: Tài khoản đã kích hoạt, không thể hủy lời mời"]
    CheckState -->|Đang chờ Pending| RevokeToken["1. Thu hồi / Vô hiệu hóa Token qua IInvitationIssuer"]
    
    RevokeToken --> CheckUserType{"Kiểm tra lịch sử User:<br/>user.LastLoginAt == null && !user.EmailConfirmed?"}
    
    CheckUserType -->|Đúng: Người ngoài / Mời nhầm| CleanupNew["Smart Cleanup cho User Mới:<br/>- Xóa UserRoles<br/>- Xóa UserStorageQuotas (Thu hồi dung lượng)<br/>- Xóa bản ghi User khỏi CSDL"]
    
    CheckUserType -->|Sai: Cựu nhân sự cũ| CleanupFormer["Bảo toàn Danh tính Cựu nhân sự:<br/>- Gỡ TenantId / DepartmentId = null<br/>- user.IsActive = false<br/>- Thu hồi Quota chưa dùng"]
    
    CleanupNew --> Audit["Ghi AuditLog: CANCEL_INVITATION (Kèm chi tiết Smart Cleanup)"]
    CleanupFormer --> Audit
    
    Audit --> SuccessEnd(["Trả kết quả 200 OK: Đã hủy lời mời thành công"])
```

### 4.3. Sơ đồ Luồng Xử lý Gửi lại Lời mời (Resend Invitation)

```mermaid
flowchart TD
    StartResend(["Quản trị viên bấm 'Gửi lại lời mời'"]) --> CheckScope{"Kiểm tra quyền & Ranh giới (Scope Guard)"}
    
    CheckScope -->|Vi phạm| DenyResend["Trả lỗi 403 Forbidden"]
    CheckScope -->|Hợp lệ| CheckRateLimit{"Kiểm tra Rate Limit (vd: cách lần gửi trước >= 2 phút)?"}
    
    CheckRateLimit -->|Chưa đủ thời gian chờ| DenyRate["Báo lỗi 429: Vui lòng đợi trước khi gửi lại"]
    CheckRateLimit -->|Hợp lệ| CheckPending{"User có đang ở trạng thái Pending không?"}
    
    CheckPending -->|Đã Active| DenyActive["Báo lỗi: Tài khoản đã được kích hoạt"]
    CheckPending -->|Đúng là Pending| GenToken["1. Vô hiệu hóa token cũ<br/>2. Sinh token mới 48h qua IInvitationIssuer"]
    
    GenToken --> SendMail["3. Gửi email kích hoạt qua IEmailService (Gmail)"]
    SendMail --> AuditResend["4. Ghi AuditLog: RESEND_INVITATION"]
    AuditResend --> SuccessResend(["Trả kết quả 200 OK: Đã gửi lại thư mời thành công"])
```

---

## 5. Boundaries & Exclusions (Ranh giới & Phạm vi loại trừ)

### Trong phạm vi (In-Scope)
- **Áp dụng toàn diện cho 3 cấp vai trò:**
  * `SystemAdmin`: Quản lý mọi lời mời trong toàn hệ thống (bao gồm TenantAdmin cho cả Tenant mới và Tenant khuyết).
  * `TenantAdmin`: Quản lý lời mời `DepartmentAdmin` và nhân sự trực thuộc Tenant của mình.
  * `DepartmentAdmin`: Quản lý lời mời `Employee` trực thuộc phòng ban của mình.
- **Thao tác nghiệp vụ cốt lõi:**
  * `ResendInvitation`: Thu hồi token cũ, cấp mới token 48h, gửi email kích hoạt, áp dụng rate limiting chống spam.
  * `CancelInvitation`: Thu hồi token, dọn dẹp sạch sẽ tài khoản rác (Smart Cleanup) hoặc gỡ liên kết đối với cựu nhân sự cũ, hoàn trả Quota chưa dùng.
  * `GetPendingInvitations`: Truy vấn danh sách các lời mời đang chờ xử lý theo phạm vi quyền của người gọi.
- **Bảo toàn dữ liệu & Quota:**
  * Hạn mức lưu trữ đã phân bổ tạm cho tài khoản pending sẽ được giải phóng hoàn toàn và hoàn trả về cho Quota khả dụng của Department hoặc Tenant.
  * Tuyệt đối không để lại bản ghi rác không thể xóa trong CSDL.
- **Tương thích ngược (Backward Compatibility):**
  * Duy trì các endpoint hiện hành của SystemAdmin (`/api/admin/tenants/{tenantId}/cancel-admin-invitation` và `/api/admin/tenants/{tenantId}/resend-admin-invitation`) dưới dạng adapter chuyển tiếp, không làm vỡ Frontend hiện có.

### Loại trừ (Out-of-Scope)
- **Không thay thế cơ chế Kích hoạt (`AcceptInvitation`):** Quy trình người dùng nhập mật khẩu qua email vẫn giữ nguyên như kiến trúc hiện tại.
- **Không áp dụng Cancel/Resend cho User đã kích hoạt:** Nếu `IsActive == true` và `EmailConfirmed == true`, quy trình kết thúc nhân sự phải đi qua các use-case Offboarding chuẩn (`offboard-tenant-admin`, `offboard-department-admin`, `offboard-employee`), không được dùng Cancel Invitation.
- **Không hỗ trợ đăng ký tự do (Self-Registration):** Hệ thống kiên định giữ vững nguyên tắc 100% Invitation-First.

---

## 6. Business Rules & Edge Cases (Quy tắc Nghiệp vụ & Điều kiện Biên)

1. **BR-INV-AUTH-SCOPE (Quy tắc Ranh giới Thẩm quyền & Chống IDOR):**
   - Người gọi chỉ được thao tác trên các lời mời thuộc quyền quản lý hợp lệ của mình:
     * `SystemAdmin`: Toàn quyền.
     * `TenantAdmin`: Bắt buộc `targetUser.TenantId == caller.TenantId`, và `targetUser` không được mang vai trò `SystemAdmin` hoặc `TenantAdmin` khác (trừ khi được giao thẩm quyền đặc biệt).
     * `DepartmentAdmin`: Bắt buộc `targetUser.TenantId == caller.TenantId` VÀ `targetUser.DepartmentId == caller.DepartmentId`, và `targetUser` phải mang vai trò `Employee`.
   - Vi phạm ranh giới lập tức bị từ chối với mã lỗi `403 Forbidden`.
2. **BR-INV-STATE-VALIDATION (Xác thực Trạng thái Lời mời):**
   - Chỉ được phép thực hiện `Resend` hoặc `Cancel` khi tài khoản mục tiêu đang ở trạng thái chưa kích hoạt (`!EmailConfirmed` hoặc `!IsActive`).
   - Nếu tài khoản đã hoàn tất kích hoạt, từ chối lệnh với thông báo: *"Tài khoản đã được kích hoạt, vui lòng sử dụng quy trình quản lý nhân sự/offboarding."*
3. **BR-INV-SMART-CLEANUP (Quy tắc Dọn dẹp Thông minh khi Hủy):**
   - Khi thực hiện `CancelInvitation`:
     * Nếu `user.LastLoginAt == null && !user.EmailConfirmed`: Đây là tài khoản gửi nhầm hoặc người ngoài chưa từng tham gia hệ thống $\rightarrow$ Thực hiện xóa cứng (`Hard Delete`) các bản ghi liên quan (`UserRoles`, `UserStorageQuotas`, `User`).
     * Nếu tài khoản đã có lịch sử đăng nhập trước đây (ví dụ cựu nhân sự cũ được mời lại) $\rightarrow$ Không xóa bản ghi `User`, chỉ đặt `TenantId = null`, `DepartmentId = null`, `IsActive = false`.
4. **BR-INV-QUOTA-RECOVERY (Bảo toàn & Hoàn trả Hạn mức Lưu trữ):**
   - Mọi dung lượng Quota đã tạm cấp cho tài khoản pending (`QuotaBytes`) khi bị hủy lời mời sẽ được thu hồi, giúp hạn mức phòng ban/tổ chức không bị rò rỉ (*Zero Quota Leakage*).
5. **BR-INV-RESEND-RATE-LIMIT (Chống Spam Gửi lại):**
   - Mỗi lệnh gửi lại email kích hoạt cho cùng một người dùng phải cách nhau tối thiểu 120 giây (2 phút). Nếu gọi dồn dập, trả về mã lỗi `429 Too Many Requests` hoặc thông báo lỗi thân thiện.
6. **BR-INV-TOKEN-REVOCATION (Thu hồi Token Cũ qua Auth/SSO):**
   - Khi `Resend`: Token cũ lập tức bị đánh dấu vô hiệu hóa trong bảng token, sinh mã token mới có hạn 48 giờ.
   - Khi `Cancel`: Toàn bộ token kích hoạt liên quan đến người dùng này bị đánh dấu thu hồi/vô hiệu hóa ngay lập tức.
7. **BR-INV-AUDIT-TRAIL (Ghi nhận Kiểm toán Toàn diện):**
   - Mọi thao tác Resend và Cancel đều bắt buộc ghi bản ghi `AuditLog` với đầy đủ thông tin: `CallerId`, `TargetUserId`, `Action` (`RESEND_INVITATION` / `CANCEL_INVITATION`), `Details` (ghi rõ kết quả Smart Cleanup).

---

## 7. Methodology Profile

- **Spec Depth Baseline:** `DETAILED`
- **Rationale:** Tính năng cốt lõi thuộc phân hệ quản trị danh tính và vòng đời người dùng (Identity & Access Lifecycle) trong kiến trúc Multi-Tenancy; liên quan trực tiếp đến bảo mật token kích hoạt, dọn dẹp dữ liệu và chống tấn công IDOR xuyên Tenant.
- **Risk Posture:** `MEDIUM` (Kiến trúc đã có tiền lệ triển khai thành công tại `CancelVacantTenantAdminInvitation`, rủi ro chính nằm ở việc kiểm soát chặt chẽ Scope Guard đa cấp).
- **Review Route:** `Architecture & Security Review Mandatory`
- **Unresolved-decision Owner:** Tech Lead & Security Architect (`@architecture-team`).

---

## 8. Open Questions & Disposition

| STT | Câu hỏi / Vấn đề mở | Tác động | Disposition | Rationale |
| :--- | :--- | :--- | :--- | :--- |
| **Q1** | Nên thiết kế API tập trung một Controller `InvitationsController` hay chia nhỏ vào từng Controller hiện có (`TenantsController`, `DepartmentsController`)? | Kiến trúc API & Client routing | **Approved Assumption** | Tạo `InvitationsController` dùng chung cho toàn hệ thống (`/api/invitations/{id}/resend`, `/api/invitations/{id}/cancel`), đồng thời giữ lại các endpoint cũ tại `TenantsController` làm facade để đảm bảo backward compatibility 100%. |
| **Q2** | Định danh của Lời mời nên dùng `UserId` của người được mời hay tạo bảng riêng `Invitations`? | Cấu trúc CSDL & Domain Entity | **Resolved** | Trong hệ thống hiện tại, mỗi lời mời tương ứng 1-1 với một bản ghi `User` đang pending (`EmailConfirmed = false`). Do đó sử dụng `UserId` (Target User Id) làm khóa định danh, không cần tạo thêm bảng mới, giữ CSDL tinh gọn tối đa theo KISS. |
| **Q3** | Thời hạn token 48 giờ có thể cấu hình được không hay cố định? | Linh hoạt vận hành | **Approved Assumption** | Mặc định cố định 48 giờ (2 ngày) theo tiêu chuẩn chung của hệ thống hiện tại, lưu trong cấu hình `InvitationOptions:ExpiryHours = 48`. |
| **Q4** | Khi hủy lời mời, có cần gửi email thông báo "Lời mời đã bị hủy" cho người nhận không? | Trải nghiệm người dùng | **Resolved** | Không gửi email thông báo hủy để tránh làm phiền nếu lỡ gõ sai email của người lạ. Nếu họ bấm vào link cũ trong email, hệ thống sẽ báo: *"Lời mời không hợp lệ hoặc đã bị hủy"*. |

---

## 9. Describe-back Record

- **WHAT understood:**
  Chuẩn hóa và hợp nhất toàn bộ tính năng Gửi lại lời mời (`Resend`) và Hủy lời mời (`Cancel`) tích hợp Dọn dẹp Thông minh (`Smart Cleanup`) thành một Feature dùng chung (`invitation-lifecycle`) phục vụ cả 3 cấp: SystemAdmin, TenantAdmin, và DepartmentAdmin.
- **WHY understood:**
  Xóa bỏ sự phân mảnh (hiện chỉ có SystemAdmin dùng được), hỗ trợ TenantAdmin và DepartmentAdmin xử lý khi gửi nhầm email hoặc token hết hạn, loại bỏ triệt để tài khoản rác và rò rỉ Quota trong CSDL.
- **Definition of Done understood:**
  Tài liệu CONTEXT.md làm rõ đầy đủ Intent Packet, Business Context, Domain Glossary, State Machine, Luồng xử lý chi tiết, Boundaries, Business Rules và Open Questions Disposition.
- **Boundaries and exclusions understood:**
  Chỉ áp dụng cho tài khoản chưa kích hoạt (`Pending`); không can thiệp vào tài khoản đã kích hoạt bình thường (phải dùng Offboarding); không thay thế luồng `AcceptInvitation`.
- **Assumptions and unknowns:**
  Dùng `UserId` của pending user làm định danh; token hạn chuẩn 48h; giữ tương thích ngược với các endpoint SystemAdmin hiện hành.
- **Material questions and disposition:**
  Đã giải quyết 100% các câu hỏi về định danh lời mời, cơ chế Smart Cleanup, cấu trúc API và trải nghiệm người dùng.
- **Consistency check:**
  Nhất quán tuyệt đối với triết lý kiến trúc Clean Architecture, nguyên tắc 100% Invitation-First của Cloud-DMS và các feature thuộc phân hệ `user-lifecycle`.

---

## Corrective addendum — 2026-11-21: resend version synchronization

- WHAT: a resent invitation remains activatable after legitimate security publication converges.
- WHY: the inspected account reached version 3 in DMS/Auth while its DMS Redis projection stayed at version 1; activation correctly returned 503 before password persistence.
- Definition of Done: coordinated resend persistence, focused regression coverage, preserved fail-closed activation, and separately reviewed recovery of existing projections.
- Boundary: resend handler, existing tests and corrective documentation; no cancel/offboard, schema, dependency, API, frontend or Auth-guard changes.
- Methodology: FORMAL; elevated security/cross-system consistency risk. Reviewer/decision owner supplied by user: ManhNT.
- Describe-back: preserve the version guard and repair the producer/publication path rather than bypassing security or changing password handling.
- Human decision: local implementation approved by the exact reply recorded in `.sdd/reviews/resend-invitation-version-sync-2026-11-21.md`; production repair and runtime integration remain distinct.
- Execution: `.sdd/features/user-lifecycle/invitation-lifecycle/TASKS.md`; architecture/constraints resolved in the scoped `.sdd/architecture-profile.md`.

## AI Agent Recommendation

- **Status:** PENDING HUMAN REVIEW
- **Scope:** SDD Phase 0 Discovery cho Feature `invitation-lifecycle` (`.sdd/features/user-lifecycle/invitation-lifecycle/CONTEXT.md`).
- **Recommendation:** Phê duyệt tài liệu CONTEXT.md v1.0.0 chuẩn hóa Vòng đời Lời mời Toàn diện (Unified Invitation Lifecycle), mở rộng khả năng Resend & Cancel kèm Smart Cleanup cho cả SystemAdmin, TenantAdmin và DepartmentAdmin; sẵn sàng chuyển tiếp sang Pha 1 (`SPEC.md`).
- **Evidence:**
  - Nhu cầu thực tế: Hiện tại TenantAdmin và DepartmentAdmin đều có chức năng mời (`CreateDepartmentAdmin`, `CreateEmployee`), nhưng khi gửi nhầm hoặc token hết hạn thì chưa có cơ chế Resend/Cancel chuẩn hóa.
  - Mã nguồn hiện tại: `CancelVacantTenantAdminInvitation` và `ResendVacantTenantAdminInvitation` đang bị bó hẹp trong `SystemAdmin\Commands`.
  - Triết lý hệ thống: 100% Invitation-First, Zero Self-Registration đòi hỏi vòng đời lời mời phải là một Subsystem hoàn chỉnh.
- **Risks and assumptions:**
  - Rủi ro IDOR xuyên Tenant: Được kiểm soát chặt chẽ bằng `BR-INV-AUTH-SCOPE` (Scope Guard) tại Application Handler.
  - Rủi ro phá vỡ Frontend cũ: Được bảo đảm bằng cơ chế Backward Compatibility (giữ endpoint cũ làm facade).
- **Alternatives considered:**
  - *Viết riêng lẻ từng Command ở mỗi thư mục vai trò:* Gây trùng lặp mã nguồn nghiêm trọng, khó bảo trì cơ chế Smart Cleanup và Token Revocation.
- **Required human decision:** Human reviewer phê duyệt tài liệu CONTEXT.md v1.0.0 để bước vào Pha 1 đặc tả yêu cầu chi tiết (SPEC.md).

---

## Human Final Review

- **Status:** APPROVED
- **Decision:** Phê duyệt toàn bộ CONTEXT.md v1.0.0 cho tính năng invitation-lifecycle, thống nhất chuẩn hóa vòng đời lời mời (Resend & Cancel with Smart Cleanup) cho cả 3 cấp vai trò (SystemAdmin, TenantAdmin, DepartmentAdmin).
- **Reviewer:** User (Product Owner / Tech Lead)
- **Reviewed at:** 2026-11-13T01:05:00+07:00
- **Follow-up:** Tiến hành viết SPEC.md (Pha 1 Specification).

