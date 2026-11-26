# SDD Phase 0: Context Discovery — Assign Vacant Tenant Admin (Mời Quản trị viên Doanh nghiệp Mới cho Tổ chức Khuyết Admin)

- **Module:** `UserLifecycle` (tương tác trực tiếp với phân hệ `SystemAdmin`)
- **Feature Slug:** `assign-vacant-tenant-admin`
- **Version:** `1.1.0`
- **Scope:** Quy trình bổ nhiệm Quản trị viên Tổ chức (`TenantAdmin`) cho Doanh nghiệp (`Tenant`) đang trong tình trạng khuyết Quản trị viên hoặc đang được Quản trị viên Toàn hệ thống (`SystemAdmin`) tiếp quản lâm thời (`IsInterimManaged = true`) thông qua **duy nhất 1 luồng chuẩn hóa: Mời Quản trị viên Mới qua Email (External Invitation via Gmail)**. Khi người mới hoàn tất kích hoạt tài khoản và đặt mật khẩu, hệ thống tự động kết thúc giai đoạn tiếp quản lâm thời, bàn giao toàn diện quyền điều hành tổ chức (quản lý phòng ban và quota) cho Quản trị viên mới, đồng thời bảo toàn 100% dữ liệu tệp tin và hạn mức theo nguyên tắc **Zero File Transfer by Design** và **Zero Quota Leakage**.
- **Status:** `APPROVED`
- **Spec Depth Baseline:** `DETAILED`

---

## 1. Intent Packet (Mục tiêu Cốt lõi)

### WHAT (Hệ thống cần làm gì ở góc độ người dùng / nghiệp vụ)
Cung cấp giải pháp tinh gọn, chuẩn mực duy nhất cho Quản trị viên Toàn hệ thống (`SystemAdmin`) để khép kín chu trình quản trị vòng đời TenantAdmin sau khi Kịch bản 1 (SystemAdmin tiếp quản lâm thời khi TenantAdmin cũ nghỉ việc) của tính năng `offboard-tenant-admin` đã diễn ra:
1. **Mời Quản trị viên Doanh nghiệp Mới qua Email (Single-Scenario Invitation):**
   - SystemAdmin nhập thông tin người mới được chọn làm Quản trị viên Tổ chức: **Họ & Tên đệm**, **Tên**, **Email kích hoạt**, và **Số điện thoại** (tùy chọn).
   - Hệ thống kiểm tra tính hợp lệ của Email:
     * Nếu Email đang thuộc về một tài khoản đang hoạt động bình thường (`IsActive = true`): Báo lỗi từ chối, không cho phép trùng lặp tài khoản active.
     * Nếu Email chưa từng tồn tại trong hệ thống: Khởi tạo bản ghi `User` mới với `TenantId = tenant.Id`, gán vai trò duy nhất `TenantAdmin`, trạng thái chờ kích hoạt (`IsActive = false`, `EmailConfirmed = false`).
     * Nếu Email trùng với tài khoản đã từng tồn tại nhưng đang tự do/đã vô hiệu hóa (`TenantId == null` hoặc cựu nhân sự cũ): Hệ thống tái kích hoạt bản ghi này một cách an toàn, giữ nguyên email gốc theo nguyên tắc bảo tồn danh tính (`Account Identity Preservation`), gán `TenantId = tenant.Id`, cấp vai trò `TenantAdmin`.
   - Hệ thống sinh mã kích hoạt an toàn ngẫu nhiên 64 ký tự (`EmailVerificationToken` loại `TenantAdminInvitation`, có thời hạn hiệu lực 48 giờ).
   - Hệ thống gửi thư điện tử kích hoạt qua Gmail (`IEmailService.SendTenantAdminInvitationAsync`) kèm đường dẫn kích hoạt an toàn tới hòm thư của Quản trị viên mới.
2. **Kích hoạt Tài khoản & Hoàn tất Bàn giao Điều hành:**
   - Trong thời gian 48 giờ chờ kích hoạt, Tenant vẫn giữ trạng thái tiếp quản lâm thời (`IsInterimManaged = true`) để SystemAdmin có thể tạm quyền điều phối khẩn cấp nếu phát sinh yêu cầu.
   - Khi Quản trị viên mới nhấp vào liên kết kích hoạt trong email và thiết lập mật khẩu cá nhân thành công (`AcceptInvitation`):
     * Tài khoản người mới được kích hoạt chính thức: `IsActive = true`, `EmailConfirmed = true`.
     * Tự động giải phóng trạng thái tiếp quản lâm thời của Tenant: `Tenant.IsInterimManaged = false`, `Tenant.VacantAdminUserId = null`, `Tenant.InterimManagedByUserId = null`, `Tenant.InterimStartedAt = null`.
     * Quản trị viên mới chính thức nắm toàn quyền điều hành Tenant (tạo phòng ban, bổ nhiệm trưởng phòng, phân bổ quota cho các phòng ban).
3. **Bảo toàn Tuyệt đối Dữ liệu & Hạn mức (Zero File Transfer & Zero Quota Leakage):**
   - `TenantAdmin` không sở hữu kho Drive cá nhân và không tải lên tệp tin trực tiếp, do đó **tuyệt đối không thực thi logic di chuyển, đổi chủ sở hữu hay sao chép tệp tin/thư mục**.
   - Toàn bộ cây thư mục, tệp tin và Quota của các phòng ban bên dưới (`Departments`) được **bảo toàn nguyên vẹn 100%**, các phòng ban hoạt động bình thường liên tục không bị gián đoạn.
   - Tổng hạn mức dung lượng lưu trữ của Tenant (`Tenant.StorageQuotaBytes`) và dung lượng đã sử dụng (`Tenant.StorageUsedBytes`) được giữ nguyên trạng, không suy hao hoặc rò rỉ dung lượng.
4. **Kiểm toán An ninh & Minh bạch Hành vi (Audit Trail):**
   - Ghi nhận bản ghi `AuditLog` chi tiết cho cả 2 thời điểm: (1) Thời điểm SystemAdmin phát hành lời mời cho Quản trị viên mới, và (2) Thời điểm Quản trị viên mới chấp nhận lời mời và hoàn tất tiếp quản Tenant.

### WHY (Tại sao cần tính năng này)
- **Tập trung vào 1 kịch bản chuẩn mực duy nhất (KISS - Keep It Simple, Stupid):** Thay vì phân tán xử lý nhiều nhánh phức tạp (như thăng chức nội bộ hay gán tài khoản tự do trực tiếp), quy trình mời qua Email là con đường an toàn, minh bạch và chuẩn mực nhất cho vị trí lãnh đạo cấp cao của Doanh nghiệp.
- **Tuân thủ chính sách Không mật khẩu thô (Zero Secret Policy):** SystemAdmin không bao giờ biết hay tạo mật khẩu cho TenantAdmin mới. Người được mời sẽ tự đặt mật khẩu riêng tư của mình thông qua liên kết kích hoạt an toàn 48 giờ.
- **Khép kín vòng đời quản trị tổ chức (Complete Governance Lifecycle):** Chấm dứt triệt để giai đoạn tiếp quản lâm thời của SystemAdmin, bàn giao quyền điều hành vi mô lại cho doanh nghiệp.
- **Tính liên tục trong kinh doanh (Business Continuity):** Đảm bảo hàng trăm nhân viên và các phòng ban trực thuộc Tenant vẫn tiếp tục làm việc bình thường trong suốt quá trình chuyển giao.

### Definition of Done (DoD của Pha 0)
- [x] Xác định rõ luồng nghiệp vụ duy nhất: Mời Quản trị viên mới qua Email (48h Token via Gmail).
- [x] Làm rõ quy tắc chuyển trạng thái của Tenant từ `IsInterimManaged = true` sang `false` khi người mới kích hoạt thành công.
- [x] Xác lập nguyên tắc **Zero File Transfer by Design** và **Zero Quota Leakage**.
- [x] Xác định ranh giới nghiệp vụ (In-Scope / Out-of-Scope) và các quy tắc kiểm tra ràng buộc (BR-01 đến BR-08).
- [x] Hoàn thiện Domain Glossary và bảng câu hỏi mở.
- [x] Khối AI Agent Recommendation và Human Final Review ở trạng thái `PENDING`.

### Decision Owner
- Product Owner & Tech Lead (`@architecture-team`).

---

## 2. Business Context & User Pain Points

| Vấn đề / Nỗi đau (User Pain) | Kỳ vọng giải quyết (Desired Behavior) |
| :--- | :--- |
| **Tenant bị "mắc kẹt" trong chế độ tiếp quản lâm thời:** Sau khi offboard TenantAdmin cũ ở Pha 1, Tenant hiển thị trạng thái `IsInterimManaged = true`. SystemAdmin chưa có nút bấm và quy trình để mời người mới tiếp quản doanh nghiệp. | **Cung cấp nút bấm và Modal Mời Quản trị viên mới:** Tại màn hình chi tiết Tenant, SystemAdmin có nút bấm chuyên dụng để nhập thông tin và phát hành lời mời TenantAdmin mới chỉ trong vài giây. |
| **Bàn giao mật khẩu thủ công vi phạm bảo mật:** SystemAdmin phải tự tạo tài khoản rồi gửi thông tin đăng nhập qua Zalo/Email nội bộ, dễ lộ mật khẩu và vi phạm chính sách Zero Secret. | **Quy trình Mời kế nhiệm 100% Invitation-First:** Hệ thống tự động sinh token an toàn 64 ký tự (hạn 48h) và gửi Gmail mời kích hoạt để Quản trị viên mới tự thiết lập mật khẩu riêng. |
| **Lo ngại rò rỉ dung lượng hoặc mất dữ liệu các phòng ban:** E ngại việc thay đổi người đại diện tổ chức sẽ làm ảnh hưởng đến tệp tin của các phòng ban bên dưới hoặc làm sai lệch quota. | **Nguyên tắc Zero File Transfer & Zero Quota Leakage:** Không có tệp tin nào bị di chuyển; toàn bộ tài liệu và Quota các phòng ban được giữ nguyên vẹn 100%. |
| **Khoảng trống điều hành trong lúc chờ người mới kích hoạt:** Nếu gửi lời mời mà người mới chưa kích hoạt ngay thì ai sẽ điều phối các yêu cầu khẩn cấp của Tenant? | **Bảo lưu quyền Tiếp quản Lâm thời đến khi Kích hoạt:** Trong 48h chờ kích hoạt, SystemAdmin vẫn giữ quyền tạm điều phối thông qua cổng System Admin Portal cho đến khi người mới bấm kích hoạt. |

---

## 3. Domain Glossary (Thuật ngữ Nghiệp vụ)

- **SystemAdmin (Quản trị viên Toàn hệ thống):** Cấp quyền cao nhất trong hệ sinh thái Cloud-DMS, sở hữu thẩm quyền độc quyền gửi lời mời bổ nhiệm Quản trị viên cho Tenant đang khuyết Admin.
- **Vacant Tenant (Tổ chức Khuyết Admin):** Doanh nghiệp đang không có Quản trị viên chính thức hoạt động (`IsInterimManaged == true`).
- **Interim Takeover (Tiếp quản Lâm thời):** Trạng thái tạm thời do SystemAdmin đứng tên đại diện tổ chức và nắm quyền xử lý các yêu cầu khẩn cấp của Tenant.
- **Invited TenantAdmin (Quản trị viên được Mời):** Người dùng nhận được thư mời điện tử qua Gmail, tài khoản ở trạng thái chờ kích hoạt (`IsActive = false`, `EmailConfirmed = false`).
- **TenantAdminInvitation Token:** Mã xác thực an toàn ngẫu nhiên 64 ký tự lưu trong bảng `EmailVerificationTokens`, có thời hạn hiệu lực 48 giờ.
- **Zero-Day Access Activation:** Khi người mới kích hoạt và đặt mật khẩu thành công, tài khoản ngay lập tức có hiệu lực và Tenant thoát chế độ tiếp quản lâm thời với độ trễ 0 giây.
- **Zero File Transfer by Design:** Nguyên tắc kiến trúc khẳng định TenantAdmin không sở hữu file cá nhân nên quá trình bổ nhiệm không thực hiện bất kỳ thao tác chuyển giao hay sao chép tệp tin nào.
- **Zero Quota Leakage:** Nguyên tắc bảo toàn toàn vẹn: Tổng hạn mức lưu trữ của Tenant và hạn mức của các phòng ban không bị suy hao hoặc rò rỉ qua các lần thay đổi người quản trị.

---

## 4. Architectural Workflows & State Transitions

### 4.1. Sơ đồ Luồng Quy trình Mời Quản trị viên Doanh nghiệp Mới Duy nhất

```mermaid
flowchart TD
    Start(["SystemAdmin mở Quản lý Tenant khuyết Admin"]) --> CheckVacant{"Kiểm tra: Tenant có khuyết Admin?<br/>(IsInterimManaged == true)"}
    CheckVacant -->|Đúng| OpenModal["Mở Modal 'Mời Quản trị viên Doanh nghiệp Mới'"]
    CheckVacant -->|Sai| RejectNotice["Từ chối: Tenant đã có Admin đang hoạt động"]

    OpenModal --> InputForm["SystemAdmin nhập:<br/>- Họ & Tên đệm, Tên<br/>- Email kích hoạt<br/>- Số điện thoại (tùy chọn)<br/>- Ghi chú điều hành"]
    
    InputForm --> SubmitInvite["Bấm 'Gửi Lời Mời Kế Nhiệm'"]
    SubmitInvite --> ValidateEmail{"Kiểm tra Email"}
    ValidateEmail -->|Trùng với User Active| ShowErr["Báo lỗi: Email này đang thuộc về một tài khoản đang hoạt động"]
    
    ValidateEmail -->|Chưa có hoặc Unassigned| ProvisionUser["1. Khởi tạo User (hoặc tái sinh):<br/>- TenantId = tenant.Id<br/>- Gán Role: TenantAdmin<br/>- IsActive = false (Chờ kích hoạt)<br/>- EmailConfirmed = false"]
    
    ProvisionUser --> GenerateToken["2. Sinh Token kích hoạt an toàn 64 ký tự (hạn 48 giờ)<br/>Lưu vào bảng EmailVerificationTokens"]
    GenerateToken --> SendEmail["3. Gửi Gmail mời kích hoạt<br/>IEmailService.SendTenantAdminInvitationAsync"]
    SendEmail --> AuditInvite["4. Ghi AuditLog phát hành lời mời"]
    
    AuditInvite --> AwaitingState["Tenant hiển thị: 'Đang chờ Quản trị viên mới kích hoạt email'<br/>(SystemAdmin vẫn tạm quyền hỗ trợ trong 48h)"]
    
    AwaitingState --> UserAccept["Người mới click liên kết trong Gmail & thiết lập mật khẩu<br/>(AcceptInvitation)"]
    
    UserAccept --> CompleteHandover["Hoàn tất Tiếp quản & Bàn giao:<br/>- User.IsActive = true, EmailConfirmed = true<br/>- Tenant.IsInterimManaged = false<br/>- Tenant.VacantAdminUserId = null<br/>- Tenant.InterimManagedByUserId = null<br/>- Tenant.InterimStartedAt = null"]
    
    CompleteHandover --> AuditComplete["Ghi AuditLog: TenantAdmin mới nhận toàn quyền"]
    AuditComplete --> SuccessEnd(["Hoàn tất: Tổ chức chính thức có Quản trị viên mới"])
```

### 4.2. Chuyển đổi Trạng thái của Thực thể Tenant

```mermaid
stateDiagram-v2
    [*] --> InterimManaged: SystemAdmin Offboard TenantAdmin cũ<br/>IsInterimManaged = true, VacantAdminUserId = oldAdmin.Id
    
    InterimManaged --> AwaitingActivation: SystemAdmin gửi Lời mời Quản trị viên mới qua Email<br/>Sinh Token 48h, User ở trạng thái Pending
    
    AwaitingActivation --> NormalOperation: Người mới nhấp link Gmail & thiết lập mật khẩu thành công<br/>IsInterimManaged = false, VacantAdminUserId = null
    
    AwaitingActivation --> InterimManaged: Lời mời hết hạn sau 48h hoặc SystemAdmin hủy lời mời
    
    NormalOperation --> [*]
```

---

## 5. Boundaries & Exclusions (Ranh giới & Phạm vi loại trừ)

### Trong phạm vi (In-Scope)
- **Thẩm quyền độc quyền:** Chỉ tài khoản mang vai trò `SystemAdmin` mới có quyền gửi lời mời bổ nhiệm TenantAdmin.
- **Điều kiện tiên quyết:** Tenant mục tiêu phải đang ở trạng thái khuyết Admin (`IsInterimManaged == true` hoặc hiện tại không có tài khoản `TenantAdmin` nào đang active).
- **Luồng nghiệp vụ duy nhất (Mời qua Email):**
  - Nhập thông tin người mới: Họ & Tên đệm, Tên, Email kích hoạt, Số điện thoại (tùy chọn).
  - Kiểm tra email hợp lệ, ngăn chặn trùng tài khoản active, cho phép tái sinh an toàn tài khoản unassigned/cũ theo nguyên tắc bảo tồn danh tính.
  - Tạo tài khoản ở trạng thái chờ kích hoạt (`IsActive = false`), gán `TenantId = tenant.Id` và vai trò `TenantAdmin`.
  - Sinh mã token mời an toàn 64 ký tự (hạn 48 giờ) và gửi Gmail qua `IEmailService.SendTenantAdminInvitationAsync`.
  - Endpoint tiếp nhận kích hoạt (`AcceptInvitation`): xác thực token, lưu mật khẩu băm BCrypt, đặt `IsActive = true`, giải phóng cờ `IsInterimManaged = false` của Tenant.
- **Bảo toàn dữ liệu & Quota:**
  - 100% tệp tin, thư mục và hạn mức của các phòng ban bên dưới được giữ nguyên vẹn.
  - Tổng hạn mức Quota của Tenant được giữ nguyên trạng.
- **Kiểm toán an ninh (Audit Trail):**
  - Ghi nhận `AuditLog` chi tiết cho cả 2 thời điểm: phát hành lời mời và hoàn tất kích hoạt.

### Loại trừ (Out-of-Scope)
- **Không hỗ trợ Thăng chức nội bộ hay Tái bổ nhiệm trực tiếp không qua Email:** Bỏ toàn bộ các nhánh phức tạp này theo quyết định của Product Owner để giữ quy trình tinh gọn, nhất quán và bảo mật tuyệt đối.
- **Không chuyển giao hay di chuyển file:** Tuyệt đối không can thiệp vào các tệp tin trong `FileEntries` vì TenantAdmin không sở hữu file cá nhân.
- **Không thay đổi Quota của Tenant:** Không tăng hoặc giảm `Tenant.StorageQuotaBytes` trong luồng mời này (việc điều chỉnh quota thực hiện qua modal Quota riêng biệt).
- **Không xóa vật lý dữ liệu (Database Hard-Delete):** Bảo toàn toàn vẹn lịch sử CSDL.

---

## 6. Business Rules & Edge Cases (Quy tắc Nghiệp vụ & Điều kiện Biên)

1. **BR-AUTH-SYSTEMADMIN (Thẩm quyền Tối cao):**
   - Chỉ tài khoản mang vai trò `SystemAdmin` mới có quyền gọi Command mời TenantAdmin mới. Mọi vai trò khác (`TenantAdmin`, `DepartmentAdmin`, `Employee`) đều bị từ chối với mã lỗi `403 Forbidden`.
2. **BR-TENANT-VACANT-REQUIRED (Điều kiện Tenant Khuyết Admin):**
   - Tenant mục tiêu bắt buộc phải đang ở trạng thái khuyết Admin (`IsInterimManaged == true` hoặc hiện không có tài khoản `TenantAdmin` nào đang hoạt động `IsActive = true`).
   - Nếu Tenant đã có một TenantAdmin đang hoạt động bình thường, hệ thống từ chối lệnh với thông báo lỗi rõ ràng.
3. **BR-EMAIL-VALIDATION (Xác thực Email Người Mới):**
   - Email không được trùng với bất kỳ tài khoản nào đang hoạt động bình thường (`IsActive = true`) trong hệ thống.
   - Nếu email trùng với tài khoản đã tồn tại trong CSDL nhưng đang tự do/đã vô hiệu hóa (`TenantId == null` hoặc cựu nhân sự), hệ thống tự động tái sử dụng bản ghi `User` này, giữ nguyên email gốc theo nguyên tắc bảo tồn danh tính (`Account Identity Preservation`), gán `TenantId = tenant.Id` và role `TenantAdmin`.
4. **BR-INVITATION-TOKEN (Mã Mời An toàn 48 Giờ):**
   - Mã mời kích hoạt là chuỗi ngẫu nhiên an toàn 64 ký tự, có thời hạn hiệu lực chính xác 48 giờ.
   - Nếu dịch vụ gửi Gmail gặp sự cố mạng tạm thời, giao dịch CSDL vẫn thành công và hệ thống cho phép SystemAdmin bấm "Gửi lại lời mời" (`ResendInvitation`).
5. **BR-INTERIM-HOLD-DURING-WAIT (Duy trì Tạm quyền trong Thời gian Chờ):**
   - Trong suốt thời gian 48 giờ chờ người mới kích hoạt, Tenant vẫn duy trì trạng thái `IsInterimManaged = true`. SystemAdmin vẫn có toàn quyền truy cập để hỗ trợ khẩn cấp thông qua cổng System Admin Portal.
6. **BR-ACTIVATION-AND-INTERIM-RELEASE (Kích hoạt & Kết thúc Lâm thời):**
   - Khi người mới kích hoạt thành công qua `AcceptInvitation` và đặt mật khẩu:
     * `User.IsActive = true`, `User.EmailConfirmed = true`.
     * `Tenant.IsInterimManaged = false`, `Tenant.VacantAdminUserId = null`, `Tenant.InterimManagedByUserId = null`, `Tenant.InterimStartedAt = null`.
7. **BR-ZERO-FILE-TRANSFER (Bảo toàn Tuyệt đối Tệp tin):**
   - Hệ thống không gọi bất kỳ phương thức bàn giao hay di chuyển file nào. Toàn bộ cây thư mục và tệp tin của các phòng ban bên dưới được giữ nguyên trạng 100%.
8. **BR-ZERO-QUOTA-LEAKAGE (Bảo toàn Hạn mức Quota):**
   - `Tenant.StorageQuotaBytes` và `Tenant.StorageUsedBytes` không thay đổi. 100% dung lượng được bảo toàn.

---

## 7. Methodology Profile

- **Spec Depth Baseline:** `DETAILED`
- **Rationale:** Tính năng bổ nhiệm người đứng đầu tổ chức doanh nghiệp trong mô hình Multi-Tenancy; liên quan đến bảo mật phát hành thư mời email, quản lý phiên đăng nhập và bảo đảm an toàn dữ liệu.
- **Risk Posture:** `MEDIUM` (Đã được giảm thiểu đáng kể nhờ loại bỏ các kịch bản thăng chức phức tạp, chỉ giữ lại 1 luồng mời qua Email chuẩn hóa).
- **Review Route:** `Architecture & Security Review Mandatory`
- **Unresolved-decision Owner:** Tech Lead & Security Team (`@architecture-team`).

---

## 8. Open Questions & Disposition

| STT | Câu hỏi / Vấn đề mở | Assumption / Disposition | Trạng thái |
| :--- | :--- | :--- | :--- |
| 1 | Trong 48 giờ chờ người mới kích hoạt, giao diện của Tenant hiển thị thế nào? | Hiển thị Badge thông tin màu xanh dương: "Đang chờ Quản trị viên mới kích hoạt email ({Email}) - Hết hạn trong {Thời gian còn lại}". Kèm nút "Gửi lại email" nếu cần. | `RESOLVED` |
| 2 | Nếu lời mời hết hạn sau 48 giờ mà người mới chưa kích hoạt thì sao? | Token mời hết hạn. Tenant vẫn giữ trạng thái `IsInterimManaged = true`. SystemAdmin có thể bấm nút "Gửi lại lời mời" (gia hạn thêm 48h) hoặc bấm "Hủy lời mời" để nhập thông tin mời một người khác. | `RESOLVED` |
| 3 | Khi người mới kích hoạt xong, họ đăng nhập vào hệ thống bằng gì? | Người mới truy cập bằng chính Email đã được mời và Mật khẩu do họ tự thiết lập ở trang kích hoạt (`AcceptInvitation`). Sau khi đăng nhập, hệ thống cấp JWT Token với vai trò `TenantAdmin` và họ được điều hướng thẳng vào Tenant Portal của doanh nghiệp mình. | `RESOLVED` |
| 4 | Vị trí đặt nút bấm thao tác trên giao diện System Admin ở đâu? | Tại màn hình Chi tiết Doanh nghiệp (`TenantDetailsModal`), khi Tenant có trạng thái `isInterimManaged = true`, hiển thị nút hành động chính: **"Mời Quản trị viên mới qua Email"** (mở Modal nhập Họ tên, Email, SĐT người mới). | `RESOLVED` |

---

## 9. Describe-back Record

- **WHAT understood (Agent diễn giải lại):**
  Theo yêu cầu làm rõ của Product Owner, tính năng `assign-vacant-tenant-admin` được tinh giản tối đa thành **duy nhất 1 luồng nghiệp vụ**: Mời một Quản trị viên Doanh nghiệp Mới từ bên ngoài qua Email (External Invitation via Gmail). Không hỗ trợ thăng chức nội bộ hay tái bổ nhiệm trực tiếp. SystemAdmin nhập thông tin người mới, hệ thống sinh token an toàn 64 ký tự (hạn 48h) và gửi Gmail mời kích hoạt. Khi người mới hoàn tất đặt mật khẩu, tài khoản được kích hoạt, Tenant tự động thoát chế độ tiếp quản lâm thời (`IsInterimManaged = false`). Toàn bộ tệp tin và quota các phòng ban được bảo toàn nguyên vẹn 100% (**Zero File Transfer & Zero Quota Leakage**).
- **WHY understood:**
  Tập trung vào sự đơn giản (KISS), bảo mật tối đa (Zero Secret - người dùng tự đặt mật khẩu riêng), chuẩn hóa quy trình bổ nhiệm lãnh đạo doanh nghiệp và giảm thiểu tối đa rủi ro logic rẽ nhánh.
- **Definition of Done understood:**
  Tài liệu CONTEXT.md phản ánh chính xác luồng mời qua Email duy nhất, định rõ chuyển trạng thái của Tenant, cơ chế bảo toàn dữ liệu và các quy tắc nghiệp vụ rõ ràng.
- **Boundaries and exclusions understood:**
  In-scope: Mời người mới qua Email, token 48h, gửi Gmail, kích hoạt tài khoản và kết thúc lâm thời. Out-of-scope: Không hỗ trợ thăng chức nội bộ, không tái bổ nhiệm trực tiếp, không chuyển file.
- **Assumptions and unknowns:**
  Đã xác nhận TenantAdmin không có Drive cá nhân; email token dùng cơ chế an toàn 48h có sẵn; SystemAdmin tiếp tục tạm quyền trong lúc chờ kích hoạt.
- **Material questions and disposition:**
  Đã giải quyết 100% câu hỏi về trạng thái hiển thị trong 48h chờ kích hoạt, xử lý khi hết hạn token và trải nghiệm người dùng trên UI.
- **Consistency check:**
  Hoàn toàn nhất quán với `offboard-tenant-admin/CONTEXT.md` và tuân thủ chặt chẽ chỉ đạo của User.

---

## AI Agent Recommendation

- **Status:** PENDING HUMAN REVIEW
- **Scope:** SDD Phase 0 Discovery cho Feature `assign-vacant-tenant-admin` (`.sdd/features/user-lifecycle/assign-vacant-tenant-admin/CONTEXT.md`).
- **Recommendation:** Phê duyệt tài liệu CONTEXT.md phiên bản v1.1.0 đã tinh giản theo đúng chỉ đạo: chỉ hỗ trợ duy nhất 1 kịch bản mời Quản trị viên mới qua Email (48h Token via Gmail) kèm nguyên tắc Zero File Transfer & Zero Quota Leakage, sẵn sàng chuyển sang Pha 1 (`SPEC.md`).
- **Evidence:** 
  - Yêu cầu người dùng: "tôi chỉ muốn nó có 1 trường hợp thôi đó là mời 1 người mới lên làm tenant admin thôi không cần đến 3 kịch bản đâu".
  - Mô hình mời qua Email tuân thủ nghiêm ngặt chính sách Zero Secret (người mới tự thiết lập mật khẩu cá nhân).
  - Khung kiến trúc nhất quán với `offboard-tenant-admin`.
- **Risks and assumptions:** 
  - Rủi ro duy nhất là người mới không kích hoạt trong vòng 48 giờ. Đã xử lý bằng cách cho phép SystemAdmin bấm "Gửi lại lời mời" (gia hạn) hoặc hủy để mời người khác.
- **Alternatives considered:**
  - *Duy trì 3 kịch bản:* Bị bác bỏ theo yêu cầu trực tiếp của Product Owner để giữ hệ thống đơn giản và chuẩn mực.
- **Required human decision:** Human reviewer phê duyệt nội dung CONTEXT.md v1.1.0 với luồng duy nhất mời Quản trị viên mới qua Email.

---

## Human Final Review

- **Status:** APPROVED
- **Decision:** Phê duyệt toàn bộ CONTEXT.md v1.1.0 cho tính năng Assign Vacant Tenant Admin, thống nhất chỉ sử dụng duy nhất 1 kịch bản: Mời Quản trị viên Doanh nghiệp Mới qua Email (48h Token via Gmail) và áp dụng nguyên tắc Zero File Transfer.
- **Reviewer:** User (Product Owner / Tech Lead)
- **Reviewed at:** 2026-11-08T00:29:09+07:00
- **Follow-up:** Tiến hành viết SPEC.md (Pha 1 Specification).
