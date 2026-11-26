# SDD Phase 0: Context Discovery — Offboard Tenant Admin & Governance Handover (Vô hiệu hóa Quản trị viên Tổ chức & Chuyển giao Quyền Quản trị Tenant)

- **Module:** `UserLifecycle` (tương tác trực tiếp với phân hệ `SystemAdmin`)
- **Feature Slug:** `offboard-tenant-admin` (alias: `offboard-tenant`)
- **Version:** `1.0.0`
- **Scope:** Quy trình vô hiệu hóa Quản trị viên Tổ chức (`TenantAdmin`) rời vai trò/nghỉ việc dưới quyền thực thi tối cao của Quản trị viên Toàn hệ thống (`SystemAdmin`), ngắt quyền truy cập tức thì (Zero-Day Access Revocation), bảo toàn nguyên vẹn 100% cấu trúc phòng ban và hạn mức lưu trữ (`StorageQuota`) của Tenant mà không cần chuyển giao file (do TenantAdmin không trực tiếp quản lý file mà chỉ quản lý quota và phòng ban), đồng thời cung cấp 2 luồng chuyển giao quyền lực chính: (1) SystemAdmin trực tiếp tiếp quản điều hành lâm thời (Interim Takeover), và (2) Mời một Quản trị viên Tổ chức mới kế nhiệm qua email (Invite New TenantAdmin).
- **Status:** `APPROVED`
- **Spec Depth Baseline:** `DETAILED`

---

## 1. Intent Packet (Mục tiêu Cốt lõi)

- **WHAT (Hệ thống cần làm gì ở góc độ người dùng/nghiệp vụ):**
  Cung cấp cho Quản trị viên Toàn hệ thống (`SystemAdmin`) một quy trình quản trị chuẩn hóa và an toàn để thực hiện **Vô hiệu hóa Quản trị viên Tổ chức & Chuyển giao Quyền Quản trị (TenantAdmin Offboarding & Governance Handover)** khi một `TenantAdmin` nghỉ việc, bị bãi nhiệm hoặc chuyển giao quyền sở hữu tổ chức (`Tenant`):
  1. **Ngắt quyền truy cập tức thì (Zero-Day Access Revocation):**
     - Khóa trạng thái tài khoản `TenantAdmin` cũ (`IsActive = false`).
     - Tăng phiên cấp quyền (`AuthorizationVersion++`) để vô hiệu hóa ngay lập tức mọi JWT Access Token đang lưu hành của người này trong vòng 0 giây.
     - Xóa sạch toàn bộ Refresh Tokens và hủy các mã xác thực/thư mời email đang chờ xử lý của người cũ.
     - Tự động hủy (`Failed`/`Aborted`) các phiên upload dở dang và giải phóng mọi `QuotaReservation` tạm giữ của tài khoản (nếu có).
  2. **Đặc thù cốt lõi — Không chuyển giao tài liệu số (Zero File Transfer by Design):**
     - Trong kiến trúc phân quyền của Cloud-DMS, `TenantAdmin` không sở hữu Drive cá nhân và không trực tiếp upload/quản lý file tài liệu (việc quản lý tệp tin thuộc thẩm quyền của `DepartmentAdmin` và `Employee` trong các phòng ban).
     - Do đó, **tuyệt đối không thực thi logic duyệt cây thư mục hay chuyển giao file (`TransferUserAssetsAsync`)** đối với tài khoản `TenantAdmin`.
     - Toàn bộ cây thư mục, tệp tin nội bộ của các phòng ban (`Departments`), tài liệu của các `DepartmentAdmin` và `Employee` trong Tenant **được giữ nguyên vẹn 100%**, không bị xáo trộn, không bị gián đoạn hoạt động.
  3. **Bảo toàn Hạn mức Lưu trữ & Cấu trúc Tổ chức (Quota & Department Preservation):**
     - Tổng hạn mức dung lượng lưu trữ của Tenant (`Tenant.StorageQuotaBytes`) được giữ nguyên trạng, không bị thu hồi hoặc rò rỉ byte nào.
     - Toàn bộ các phòng ban (`Departments`), hạn mức đã chia cho phòng ban (`Department.StorageQuotaBytes`), và các Trưởng phòng (`DepartmentAdmin`) tiếp tục vận hành bình thường.
  4. **Hai luồng chuyển giao quyền lực quản trị (Governance Handover Scenarios):**
     - **Luồng 1 — SystemAdmin tiếp quản lâm thời (SystemAdmin Interim Takeover):**
       + Áp dụng khi TenantAdmin cũ rời đi nhưng **chưa có nhân sự mới thay thế ngay lập tức**.
       + Hệ thống chuyển Tenant sang trạng thái tiếp quản lâm thời: `SystemAdmin` nắm quyền đại diện Tenant (hoặc SystemAdmin trực tiếp điều hành cấu trúc phòng ban và quota của Tenant đó thông qua cổng System Admin).
       + Tổ chức không bị gián đoạn hay "vô chủ"; mọi yêu cầu khẩn cấp về quota hay nhân sự đều do SystemAdmin phê duyệt trực tiếp.
     - **Luồng 2 — Mời Quản trị viên Tổ chức mới qua Email (Invite New TenantAdmin):**
       + Áp dụng khi SystemAdmin đã xác định được người kế nhiệm đại diện cho tổ chức.
       + SystemAdmin nhập thông tin người mới (Email, Họ tên, SĐT).
       + Hệ thống tự động tạo tài khoản mới (hoặc tái sinh từ tài khoản đã xóa mềm nếu trùng email), gán vào đúng `TenantId` với vai trò `TenantAdmin`.
       + Sinh mã mời an toàn 64 ký tự (`EmailVerificationToken` loại `TenantAdminInvitation`, hạn 48 giờ) và gửi Gmail mời kích hoạt.
       + Khi người mới chấp nhận lời mời (`AcceptInvitation`) và thiết lập mật khẩu, họ chính thức trở thành `TenantAdmin` duy nhất điều hành tổ chức.

- **WHY (Tại sao cần tính năng này):**
  - **Lấp đầy khoảng trống quyền lực (Eliminate Governance Vacuum):** Khi người đại diện tổ chức nghỉ việc mà không có cơ chế chuyển giao rõ ràng, Tenant sẽ rơi vào trạng thái "mồ côi admin", không ai có thể tạo phòng ban mới, bổ nhiệm Trưởng phòng hay điều phối dung lượng.
  - **Bảo mật và Ngăn chặn Lạm quyền (Zero-Day Access Revocation):** Ngăn chặn triệt để nguy cơ TenantAdmin cũ đã nghỉ việc vẫn dùng token cũ để xem thông tin nhân sự, phòng ban, cấu hình quota hoặc can thiệp trái phép vào tổ chức.
  - **Thiết kế đúng bản chất kiến trúc (Fix the Spec, not the Code):** Nhận diện chính xác rằng TenantAdmin không quản lý file cá nhân để tránh việc triển khai sai lệch (không cố ép hệ thống phải tìm file hay tạo thư mục bàn giao giả), giúp luồng xử lý nhẹ nhàng, tức thì và không có rủi ro lỗi runtime.
  - **Tính liên tục trong kinh doanh (Business Continuity):** Đảm bảo hàng trăm nhân viên và các phòng ban trong doanh nghiệp vẫn làm việc bình thường trong suốt quá trình chuyển giao quản trị.
  - **Tuân thủ Kiểm toán & Minh bạch Trách nhiệm (Audit Trail & Compliance):** Ghi nhận nhật ký kiểm toán toàn diện (`AuditLog`) cho từng hành vi: Ai là SystemAdmin thực hiện, TenantAdmin cũ bị khóa lúc nào, ai là người tiếp quản lâm thời hoặc ai là TenantAdmin mới được mời.

- **Definition of Done (DoD của Pha 0):**
  - [x] Xác định rõ ràng ranh giới nghiệp vụ: Phân biệt rõ giữa offboard người dùng có file (Employee/DeptAdmin) và offboard quản trị viên thuần quota/phòng ban (TenantAdmin).
  - [x] Thiết lập sơ đồ luồng quy trình (State Machine & Mermaid Sequence) cho cả 2 kịch bản: Interim Takeover và Invite New Lead.
  - [x] Xây dựng Domain Glossary chuẩn hóa cho phân cấp System -> Tenant.
  - [x] Định nghĩa chi tiết các Business Rules (BR-01 đến BR-08) và giải quyết 100% câu hỏi mở (Open Questions).
  - [x] Lưu trữ khối AI Recommendation và Human Final Review ở trạng thái `PENDING` theo đúng `ai-review-protocol.md`.

- **Decision Owner:** Product Owner & Tech Lead (`@architecture-team`).

---

## 2. Business Context & User Pain Points

| Vấn đề / Nỗi đau (User Pain) | Kỳ vọng giải quyết (Desired Behavior) |
| :--- | :--- |
| **Không có cơ chế offboard cấp Tenant:** Hệ thống đã có quy trình cho Trưởng phòng (`offboard-department-admin`) và Nhân viên (`offboard-employee`), nhưng khi Quản trị viên Tổ chức (`TenantAdmin`) nghỉ việc thì SystemAdmin không có công cụ chuyên biệt để bàn giao quyền lực. | **Cung cấp luồng Offboard TenantAdmin chuẩn mực:** SystemAdmin có giao diện và endpoint chuyên dụng để vô hiệu hóa TenantAdmin cũ và chuyển giao quyền điều hành Tenant chỉ trong 1 thao tác. |
| **Hiểu nhầm về dữ liệu file của Tenant:** Một số suy nghĩ nhầm lẫn rằng phải chuyển file của TenantAdmin, dẫn đến việc tìm kiếm thư mục/tệp tin cá nhân không tồn tại, gây lỗi hệ thống hoặc tạo ra các thư mục rác. | **Xác lập nguyên tắc Zero File Transfer:** Khẳng định rõ TenantAdmin chỉ quản trị hạn mức (Quota) và phòng ban (Department), không sở hữu file cá nhân. Quá trình offboard tập trung vào chuyển giao vai trò quản trị (Governance Transfer) và bảo toàn 100% tài nguyên của Tenant. |
| **Doanh nghiệp bị gián đoạn khi chưa tìm được người thay thế:** Nếu TenantAdmin cũ nghỉ việc đột xuất mà công ty chưa tuyển được người mới, Tenant sẽ bị "treo", không ai duyệt hạn mức hay xử lý nhân sự. | **Luồng Tiếp quản Lâm thời (SystemAdmin Interim Takeover):** Cho phép SystemAdmin tạm giữ quyền quản trị Tenant, trực tiếp hỗ trợ tổ chức điều phối quota và cấu trúc phòng ban cho đến khi có đại diện mới. |
| **Quy trình bàn giao thủ công dễ lộ mật khẩu:** SystemAdmin phải tạo tài khoản mới rồi nhắn mật khẩu thô qua kênh chat, vi phạm chính sách bảo mật Zero Secret. | **Quy trình Mời kế nhiệm 100% Invitation-First:** SystemAdmin chỉ cần nhập email của người mới; hệ thống tự sinh token an toàn 48h gửi Gmail mời kích hoạt để người mới tự đặt mật khẩu riêng. |
| **Nguy cơ rò rỉ thông tin qua Access Token cũ:** TenantAdmin cũ đã bị cho nghỉ việc nhưng JWT Access Token còn hạn 15-60 phút vẫn có thể truy cập cổng quản trị. | **Ngắt quyền tức thì (Zero-Day Revocation):** Tăng `AuthorizationVersion` trong cùng giao dịch CSDL, ép hệ thống từ chối mọi yêu cầu từ token cũ trong vòng 0 giây. |
| **Tái sử dụng tài khoản nhân sự cũ:** Khi một TenantAdmin nghỉ việc, nếu xóa hoặc đổi tên email cũ sang dạng rác (`__deleted`), hệ thống sẽ mất thông tin và không thể tìm lại được người này để điều chuyển sang đơn vị khác. | **Bảo tồn danh tính người dùng (Account Identity Preservation):** Giữ nguyên vẹn 100% email thật và thông tin cá nhân của người cũ trong bảng `Users`, chỉ gỡ liên kết Tenant (`TenantId = null`), cho phép SystemAdmin tra cứu và tái bổ nhiệm họ sang Tenant khác một cách nhanh chóng, chính xác. |

---

## 3. Domain Glossary (Thuật ngữ Nghiệp vụ)

- **SystemAdmin (Quản trị viên Toàn hệ thống):** Cấp quyền cao nhất trong hệ sinh thái Cloud-DMS, sở hữu thẩm quyền can thiệp xuyên Tenant (`Cross-Tenant Authority`), chịu trách nhiệm quản trị danh tính và kết nối hạ tầng lưu trữ.
- **Tenant (Tổ chức / Doanh nghiệp):** Một khách hàng doanh nghiệp độc lập thuê sử dụng nền tảng DMS, sở hữu quỹ dung lượng lưu trữ (`StorageQuotaBytes`) và cấu trúc các phòng ban trực thuộc.
- **TenantAdmin (Quản trị viên Tổ chức):** Đại diện quản trị cao nhất của một Tenant, chịu trách nhiệm quản lý cấu trúc phòng ban, bổ nhiệm Trưởng phòng (`DepartmentAdmin`) và điều phối hạn mức dung lượng từ quỹ Tenant xuống các phòng ban. TenantAdmin **không** sở hữu kho file cá nhân.
- **Offboarded TenantAdmin (Quản trị viên bị vô hiệu hóa):** Tài khoản `TenantAdmin` bị chấm dứt quyền hạn, khóa trạng thái (`IsActive = false`), tăng `AuthorizationVersion` và thu hồi toàn bộ phiên đăng nhập.
- **Interim Takeover (Tiếp quản Lâm thời):** Trạng thái quản trị trong đó SystemAdmin đóng vai trò quản trị viên tạm quyền cho Tenant khi TenantAdmin cũ đã bị offboard nhưng chưa có người mới kế nhiệm.
- **Successor TenantAdmin (Quản trị viên Kế nhiệm):** Người dùng mới được mời qua Email để tiếp quản vai trò `TenantAdmin` điều hành Tenant.
- **Zero-Day Access Revocation:** Cơ chế an ninh kết hợp giữa nâng `AuthorizationVersion`, hủy Refresh Tokens và đóng các phiên làm việc đang chạy nhằm triệt tiêu phiên truy cập cũ ngay lập tức.
- **Zero File Transfer by Design:** Nguyên tắc kiến trúc quy định rằng do TenantAdmin không có quyền tạo hoặc quản lý file cá nhân nên quy trình offboard không thực hiện bất kỳ thao tác di chuyển, đổi chủ sở hữu hay tạo thư mục bàn giao file nào.
- **Tenant Quota & Structure Preservation:** Nguyên tắc bảo toàn toàn vẹn: Tổng quota của Tenant, quota đã phân bổ cho các phòng ban, và dữ liệu tệp tin của các thành viên trong Tenant được bảo lưu nguyên vẹn 100%.

---

## 4. Architectural Workflows & State Transitions

### 4.1. Sơ đồ Tổng thể Hai Luồng Chuyển Giao Quyền Quản trị Tenant

```mermaid
flowchart TD
    Start(["SystemAdmin khởi chạy Offboard TenantAdmin"]) --> SelectTenant["Chọn Tenant và xác định TenantAdmin hiện tại"]
    SelectTenant --> ChooseScenario{"Lựa chọn Kịch bản Chuyển giao"}

    %% Kịch bản 1: Tiếp quản lâm thời
    ChooseScenario -->|Kịch bản 1: Chưa có người thay thế| Scenario1["KỊCH BẢN 1: TIẾP QUẢN LÂM THỜI<br/>(SystemAdmin Interim Takeover)"]
    Scenario1 --> Revoke1["1. Ngắt quyền TenantAdmin cũ tức thì<br/>- IsActive = false<br/>- AuthVersion++<br/>- Xóa RefreshTokens & Hủy Invitations pending<br/>- Gỡ vai trò TenantAdmin"]
    Revoke1 --> MarkInterim["2. Đánh dấu Tenant: Tiếp quản Lâm thời<br/>- Ghi nhận trạng thái do SystemAdmin tạm quyền<br/>- Bảo toàn 100% Quota & Cấu trúc Department"]
    MarkInterim --> Audit1["3. Ghi AuditLog chi tiết<br/>SystemAdmin tiếp quản điều hành Tenant"]
    Audit1 --> End1(["Hoàn tất: SystemAdmin điều hành cho đến khi có Lead mới"])

    %% Kịch bản 2: Mời TenantAdmin mới
    ChooseScenario -->|Kịch bản 2: Đã có nhân sự kế nhiệm| Scenario2["KỊCH BẢN 2: MỜI TENANT ADMIN MỚI<br/>(Invite New TenantAdmin)"]
    Scenario2 --> Revoke2["1. Ngắt quyền TenantAdmin cũ tức thì<br/>- IsActive = false<br/>- AuthVersion++<br/>- Xóa RefreshTokens<br/>- Gỡ vai trò TenantAdmin"]
    Revoke2 --> CheckEmail["2. Kiểm tra Email người mới<br/>- Nếu trùng tài khoản Active: Báo lỗi<br/>- Nếu trùng tài khoản Soft-Deleted: Tái sinh email cũ"]
    CheckEmail --> CreateNewUser["3. Tạo tài khoản TenantAdmin mới<br/>- TenantId = tenant.Id<br/>- Gán Role TenantAdmin<br/>- IsActive = false (Chờ kích hoạt)"]
    CreateNewUser --> SendMail["4. Sinh Token mời (48h) & Gửi Gmail<br/>SendTenantAdminInvitationAsync"]
    SendMail --> Audit2["5. Ghi AuditLog chi tiết bàn giao"]
    Audit2 --> End2(["Hoàn tất: Chờ người mới kích hoạt qua AcceptInvitation"])
```

### 4.2. So sánh Đặc thù 3 Cấp độ Offboarding trong Cloud-DMS

| Tiêu chí | Cấp 3: Offboard Employee | Cấp 2: Offboard DepartmentAdmin | Cấp 1: Offboard TenantAdmin (Tính năng này) |
| :--- | :--- | :--- | :--- |
| **Actor thực hiện** | `TenantAdmin` hoặc `DepartmentAdmin` | `TenantAdmin` | `SystemAdmin` (Thẩm quyền tối cao) |
| **Đối tượng bị Offboard** | `Employee` (Nhân viên) | `DepartmentAdmin` (Trưởng phòng) | `TenantAdmin` (Quản trị viên Tổ chức) |
| **Có sở hữu file cá nhân?** | **CÓ** (Kho cá nhân `PersonalDrive`) | **CÓ** (Kho cá nhân & Kho chuyên môn) | **KHÔNG** (Chỉ quản lý Quota & Department) |
| **Xử lý Tệp tin số** | Bàn giao sang đồng nghiệp hoặc Kho chung phòng ban | Bàn giao vào Thư mục `[Bàn giao]` trong Kho chung phòng ban | **KHÔNG CẦN CHUYỂN FILE** (Zero File Transfer) |
| **Xử lý Quota** | Thu hồi Quota cá nhân về Quỹ phòng ban | Thu hồi Quota cá nhân về Quỹ phòng ban | **BẢO TOÀN NGUYÊN VẸN** Quỹ Tenant & Quỹ Phòng ban |
| **Kịch bản Kế nhiệm** | Chọn đồng nghiệp cùng phòng | Mời mới / Cầm giữ / Thăng chức nhân viên | 1. SystemAdmin tiếp quản lâm thời<br/>2. Mời TenantAdmin mới qua Email |
| **Ranh giới cô lập** | Bắt buộc cùng `DepartmentId` & `TenantId` | Bắt buộc cùng `TenantId` | Thẩm quyền xuyên Tenant (`Cross-Tenant Authority`) |

---

## 5. Boundaries & Exclusions (Ranh giới & Phạm vi loại trừ)

### Trong phạm vi (In-Scope)
- **Xác thực thẩm quyền SystemAdmin:** Chỉ tài khoản có vai trò `SystemAdmin` mới được phép thực hiện lệnh offboard TenantAdmin.
- **Ngắt quyền truy cập tức thì (Zero-Day Access Revocation):**
  - Khóa tài khoản TenantAdmin cũ (`IsActive = false`).
  - Tăng `AuthorizationVersion` để triệt tiêu hiệu lực của mọi JWT Token đang lưu hành với độ trễ 0 giây.
  - Xóa sạch Refresh Tokens và hủy toàn bộ mã mời chưa kích hoạt của người cũ.
  - Hủy các phiên upload dở dang và giải phóng `QuotaReservation` giữ chỗ (nếu có).
  - Thu hồi vai trò `TenantAdmin` của người cũ để họ không còn quyền điều hành ngay cả khi tài khoản được mở lại sau này mà chưa gán lại role.
- **Luồng 1 — SystemAdmin tiếp quản lâm thời (Interim Takeover):**
  - Chuyển Tenant sang trạng thái tiếp quản lâm thời: lưu vết `Tenant.IsInterimManaged = true`, `Tenant.VacantAdminUserId = oldAdmin.Id`, `Tenant.InterimManagedByUserId = systemAdmin.Id` (cơ chế lưu vết thực thể tương đồng 100% với `Department.VacantLeadUserId` trong [assign-vacant-department-lead](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.sdd/features/user-lifecycle/assign-vacant-department-lead/CONTEXT.md)).
  - Cho phép SystemAdmin trực tiếp thực hiện các nghiệp vụ quản trị tổ chức (tạo phòng ban, bổ nhiệm trưởng phòng, phân bổ quota) thông qua quyền hạn của mình.
- **Luồng 2 — Mời TenantAdmin mới (Invite New TenantAdmin):**
  - Tạo tài khoản người mới ở trạng thái chờ kích hoạt (`IsActive = false`, `EmailConfirmed = false`).
  - Gán đúng `TenantId` và vai trò `TenantAdmin`.
  - Hỗ trợ tái bổ nhiệm tài khoản có sẵn trong CSDL nếu email người mới trùng với tài khoản đang không thuộc Tenant nào (`TenantId == null` hoặc `IsActive == false`), bảo tồn toàn vẹn thông tin danh tính gốc.
  - Khởi tạo ví quota cá nhân mặc định (`UserStorageQuota = 0`) đồng bộ với nghiệp vụ tạo TenantAdmin ban đầu.
  - Sinh mã mời 64 ký tự hạn 48 giờ (`EmailVerificationToken`) và gửi Gmail qua `IEmailService.SendTenantAdminInvitationAsync`.
- **Bảo toàn dữ liệu Tenant:**
  - Giữ nguyên toàn bộ cấu trúc phòng ban (`Departments`), nhân sự trong các phòng ban (`DepartmentAdmin`, `Employee`).
  - Giữ nguyên toàn bộ kho file và dữ liệu số của các phòng ban và nhân viên.
  - Giữ nguyên tổng hạn mức Quota của Tenant và Quota đã phân bổ cho các phòng ban.
- **Kiểm toán an ninh (Audit Trail):**
  - Ghi bản ghi `AuditLog` chi tiết cho hành vi offboard, ghi rõ SystemAdmin thực hiện, TenantAdmin cũ, kịch bản lựa chọn (Takeover vs Invite), và thông tin người kế nhiệm (nếu có).

### Loại trừ (Out-of-Scope)
- **Di chuyển hoặc sao chép file/folder:** Tuyệt đối không can thiệp vào bảng `FileEntries` hoặc `Folders` vì TenantAdmin không sở hữu tài nguyên file riêng.
- **Xóa hoặc khóa Tenant:** Không khóa `Tenant.IsActive = false` (trừ khi có tính năng giải thể Tenant riêng biệt). Tenant vẫn tiếp tục hoạt động bình thường để các phòng ban bên dưới làm việc.
- **Xóa vật lý bản ghi trong CSDL (Database Hard-Delete):** Áp dụng Soft-Delete cho tài khoản để bảo toàn tính toàn vẹn khóa ngoại của lịch sử kiểm toán.
- **Xóa nhà cung cấp lưu trữ (Storage Provider):** Không unbind hoặc thay đổi kết nối Storage Provider của Tenant trong luồng offboard này.

---

## 6. Business Rules & Edge Cases (Quy tắc Nghiệp vụ & Điều kiện Biên)

1. **BR-AUTH-SUPERADMIN (Thẩm quyền Độc quyền):**
   - Chỉ người dùng mang vai trò `SystemAdmin` mới có quyền gọi Command này. Mọi vai trò khác (`TenantAdmin`, `DepartmentAdmin`, `Employee`) đều bị từ chối với mã lỗi `403 Forbidden`.
2. **BR-TENANT-ADMIN-MATCH (Kiểm tra Tính Hợp lệ của TenantAdmin):**
   - Tài khoản bị offboard bắt buộc phải thuộc đúng `TenantId` chỉ định và đang nắm giữ vai trò `TenantAdmin`.
   - Nếu tài khoản đã bị vô hiệu hóa từ trước (`IsActive = false`), hệ thống vẫn cho phép tiếp tục luồng chuyển giao quyền lực để bổ nhiệm người mới hoặc tiếp quản lâm thời.
3. **BR-ZERO-DAY-REVOCATION (Ngắt quyền Tức thì):**
   - Phải thực thi tăng `AuthorizationVersion++` và xóa sạch `RefreshTokens` trong cùng transaction CSDL với thao tác khóa tài khoản để bảo đảm độ trễ vô hiệu hóa là 0 giây.
4. **BR-ZERO-FILE-TRANSFER (Bảo toàn File & Không Chuyển giao):**
   - Hệ thống không gọi bất kỳ phương thức bàn giao file nào. Toàn bộ cây thư mục và file thuộc quyền sở hữu của các phòng ban và nhân viên trong Tenant được bảo lưu nguyên trạng.
5. **BR-QUOTA-CONSERVATION (Bảo toàn Hạn mức Tuyệt đối):**
   - `Tenant.StorageQuotaBytes` và `Tenant.StorageUsedBytes` không thay đổi sau khi hoàn tất offboard.
   - Không byte dung lượng nào bị rò rỉ hoặc mất đi.
6. **BR-INVITE-NEW-ADMIN (Xử lý Mời Người mới):**
   - Nếu chọn Kịch bản 2 (Mời người mới):
     + Email người mới không được trùng với bất kỳ tài khoản nào đang hoạt động (`IsActive = true`).
     + Nếu email trùng với tài khoản đã tồn tại trong CSDL nhưng đang tự do (`TenantId == null` hoặc `IsActive == false`), hệ thống tự động tái sử dụng bản ghi `User` này (giữ nguyên email gốc, họ tên, SĐT) và gán `TenantId = tenant.Id` cùng role `TenantAdmin`, không làm biến dạng dữ liệu.
     + Mã mời kích hoạt có thời hạn 48 giờ. Nếu dịch vụ gửi email gặp sự cố mạng tạm thời, giao dịch CSDL vẫn thành công và cho phép SystemAdmin gửi lại mã mời sau (`ResendInvitation`).
7. **BR-NO-SELF-OFFBOARD (Chống Tự Offboard Phi lý):**
   - SystemAdmin không thể tự offboard chính mình thông qua lệnh này (vì SystemAdmin không thuộc Tenant nào, `TenantId = null`).
8. **BR-SINGLE-ACTIVE-LEAD (Duy nhất Một Đại diện Chính thức):**
   - Mỗi Tenant chỉ có duy nhất một Quản trị viên Tổ chức chính thức hoạt động tại một thời điểm. Sau khi offboard người cũ:
     + Ở Kịch bản 1: Không có TenantAdmin nào active; quyền quản trị do SystemAdmin tiếp quản lâm thời.
     + Ở Kịch bản 2: Người cũ bị inactive; người mới ở trạng thái chờ kích hoạt; khi người mới kích hoạt sẽ trở thành TenantAdmin duy nhất hoạt động.

---

## 7. Methodology Profile

- **Spec Depth Baseline:** `DETAILED`
- **Rationale:** Tính năng can thiệp trực tiếp vào quyền lực quản trị cao nhất của một tổ chức trong mô hình Multi-Tenancy; tác động đến an ninh hệ thống (Zero-Day Revocation), tính liên tục của doanh nghiệp và quy trình mời phân quyền cấp cao.
- **Risk Posture:** `HIGH`
- **Review Route:** `Architecture & Security Review Mandatory`
- **Unresolved-decision Owner:** Tech Lead & Security Team (`@architecture-team`).

---

## 8. Open Questions & Disposition

| STT | Câu hỏi / Vấn đề mở | Assumption / Disposition | Trạng thái |
| :--- | :--- | :--- | :--- |
| 1 | Khi TenantAdmin bị offboard thì các Trưởng phòng (`DepartmentAdmin`) và Nhân viên bên dưới có bị ảnh hưởng gì về quyền truy cập hay file không? | **Hoàn toàn không bị ảnh hưởng.** Mọi hoạt động tải lên, chia sẻ, xem tài liệu của các phòng ban vẫn diễn ra bình thường 100% vì dữ liệu file gắn với Department và User cá nhân, không phụ thuộc vào tài khoản TenantAdmin. | `RESOLVED` |
| 2 | Khi SystemAdmin chọn Kịch bản 1 (Tiếp quản Lâm thời), hệ thống có cần tạo một bản ghi `UserRole` TenantAdmin cho SystemAdmin không? | **Không nên gán role TenantAdmin cho SystemAdmin.** SystemAdmin đã có thẩm quyền tối cao (`SuperAdmin`). Hệ thống chỉ cần lưu vết trạng thái tiếp quản vào thông tin quản trị của Tenant và AuditLog, cho phép SystemAdmin thao tác trên tài nguyên của Tenant đó mà không làm xáo trộn bảng `UserRoles`. | `RESOLVED` |
| 3 | Nếu người được mời làm TenantAdmin mới không kích hoạt trong vòng 48 giờ thì Tenant sẽ ra sao? | Token mời sẽ hết hạn nhưng tài khoản vẫn tồn tại ở trạng thái chờ kích hoạt. SystemAdmin có thể bấm "Gửi lại lời mời" (`ResendInvitation`) hoặc hủy lời mời để chuyển sang người khác hoặc tiếp quản lâm thời. Trong thời gian chờ, tổ chức vẫn vận hành bình thường. | `RESOLVED` |
| 4 | Có trường hợp Tenant có nhiều hơn 1 tài khoản mang role `TenantAdmin` không? | Theo thiết kế chuẩn của hệ thống, mỗi Tenant có 1 TenantAdmin chính. Tuy nhiên, lệnh offboard sẽ chỉ định rõ `TenantAdminId` cần vô hiệu hóa, và có tùy chọn kiểm tra để vô hiệu hóa toàn bộ các tài khoản TenantAdmin cũ nếu có trường hợp ngoại lệ. | `RESOLVED` |
| 5 | Giao diện phía SystemAdmin sẽ đặt nút chức năng này ở đâu? | Tại màn hình Quản lý Tenant (`TenantManagementView` / `TenantDetailsModal`), trong phần Quản lý Người đại diện Tổ chức, bổ sung nút thao tác nguy hiểm an toàn: `Offboard Quản trị viên` (hiển thị modal xác nhận kèm 2 lựa chọn: Tiếp quản lâm thời hoặc Mời người mới). | `RESOLVED` |

---

## 9. Describe-back Record

- **WHAT understood (Agent diễn giải lại):**
  Tính năng `offboard-tenant-admin` là mảnh ghép cấp cao nhất (Cấp 1 — System Level) trong khung quản trị vòng đời người dùng `UserLifecycle`, do `SystemAdmin` thực thi để chấm dứt vai trò của Quản trị viên Tổ chức (`TenantAdmin`). Điểm mấu chốt là **tuyệt đối không chuyển giao file** vì TenantAdmin chỉ quản trị Quota và Phòng ban, không sở hữu file cá nhân. Toàn bộ file, folder của các phòng ban và quota của Tenant được giữ nguyên vẹn 100%. Sau khi ngắt quyền tức thì (`AuthorizationVersion++`, khóa tài khoản, xóa refresh token), SystemAdmin có 2 luồng lựa chọn: (1) Trực tiếp tiếp quản lâm thời để điều hành Tenant, hoặc (2) Mời một TenantAdmin mới qua Email với token 48h.
- **WHY understood:**
  Giải quyết trọn vẹn khoảng trống quản trị khi người đứng đầu doanh nghiệp nghỉ việc, ngăn ngừa rò rỉ quyền hạn qua token cũ, đảm bảo hoạt động kinh doanh của doanh nghiệp không bị ngưng trệ và tuân thủ đúng bản chất kiến trúc dữ liệu của Cloud-DMS.
- **Definition of Done understood:**
  Tài liệu CONTEXT.md làm rõ triệt để bản chất không chuyển file, định hình 2 luồng chuyển giao, ma trận thẩm quyền, các quy tắc an ninh Zero-Day Revocation, xử lý email trùng lặp và ghi nhật ký kiểm toán.
- **Boundaries and exclusions understood:**
  In-scope: Khóa tài khoản, revoke token, 2 luồng chuyển giao quyền lực, bảo toàn quota/department, audit log. Out-of-scope: Không di chuyển file, không khóa hay xóa Tenant, không xóa vật lý bản ghi CSDL.
- **Assumptions and unknowns:**
  Đã xác nhận TenantAdmin không có Drive cá nhân trong mã nguồn hiện tại; Quota lưu ở cấp Tenant và Department; tài khoản SystemAdmin có quyền quản trị xuyên Tenant.
- **Material questions and disposition:**
  Đã làm rõ 100% câu hỏi về quyền hạn của SystemAdmin khi tiếp quản, tính toàn vẹn của dữ liệu phòng ban bên dưới, và cơ chế xử lý email mời kế nhiệm.
- **Consistency check:**
  Hoàn toàn nhất quán với khung kiến trúc `universal-user-offboarding/CONTEXT.md`, mã nguồn hiện có của `CreateUserCommandHandler` và `OffboardDepartmentAdminCommandHandler`.

---

## AI Agent Recommendation

- **Status:** PENDING HUMAN REVIEW
- **Scope:** SDD Phase 0 Discovery cho Feature `offboard-tenant-admin` (`.sdd/features/user-lifecycle/offboard-tenant-admin/CONTEXT.md`).
- **Recommendation:** Phê duyệt tài liệu CONTEXT.md để chốt bài toán nghiệp vụ, đặc biệt là nguyên tắc Zero File Transfer và 2 luồng chuyển giao (SystemAdmin Tiếp quản Lâm thời vs Mời TenantAdmin Mới), chuẩn bị tiến hành Pha 1 (`SPEC.md`).
- **Evidence:** 
  - Khung kiến trúc tổng thể `universal-user-offboarding/CONTEXT.md` (Cấp 1: System-Level Offboarding).
  - Phân tích mã nguồn `CreateUserCommandHandler.cs` chứng minh `TenantAdmin` chỉ có `UserStorageQuota = 0` và không có Drive cá nhân hay file riêng.
  - Phân tích `Tenant.cs` và `Department.cs` chứng minh Quota và File được quản lý độc lập ở tầng tổ chức và phòng ban.
- **Risks and assumptions:** 
  - Rủi ro về trải nghiệm người dùng nếu SystemAdmin chưa hiểu rõ sự khác biệt giữa offboard người dùng thông thường (có chuyển file) và offboard TenantAdmin (chỉ chuyển quyền quản trị). Cần thể hiện rõ ràng trên giao diện Modal xác nhận.
- **Alternatives considered:**
  - *Phương án thay thế:* Cố tình tạo một thư mục bàn giao rỗng và gọi `IDataHandoverEngine.TransferUserAssetsAsync`.
  - *Lý do bác bỏ:* Vi phạm nguyên tắc "Fix the Spec, not the Code", gây lãng phí tài nguyên, tạo rác trong CSDL và tiềm ẩn lỗi khi duyệt cây thư mục không tồn tại.
- **Required human decision:** Human reviewer phê duyệt nội dung CONTEXT.md với 2 luồng nghiệp vụ và nguyên tắc Zero File Transfer.

---

## Human Final Review

- **Status:** APPROVED
- **Decision:** Phê duyệt toàn bộ CONTEXT.md cho tính năng Offboard TenantAdmin, chấp thuận 2 luồng quản trị (Interim Takeover & Invite New TenantAdmin) và nguyên tắc Zero File Transfer.
- **Reviewer:** User (Product Owner / Tech Lead)
- **Reviewed at:** 2026-11-07T00:15:38+07:00
- **Follow-up:** Tiến hành viết SPEC.md (Pha 1 Specification)

