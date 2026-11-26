# KẾ HOẠCH KIỂM THỬ TỔNG THỂ & MA TRẬN PHÂN CÔNG RELEASE PRODUCTION
## HỆ THỐNG QUẢN LÝ TÀI LIỆU ĐA TỔ CHỨC (CLOUD-DMS)

- **Mục tiêu:** Kiểm thử toàn diện chức năng, bảo mật, hiệu năng và xử lý đồng thời trước khi đưa hệ thống vào vận hành chính thức (Go-Live).
- **Phạm vi hệ thống:** 
  - Backend: .NET 8 Web API, EF Core 8, MySQL, CQRS (MediatR), Multi-Cloud (Google Drive, OneDrive, S3, Local), ClamAV Antivirus.
  - Frontend: React 19, TypeScript, Vite, TailwindCSS.
- **Mô hình bảo mật:** Multi-Tenant cô lập nghiêm ngặt, RBAC 4 cấp, Hạn mức Quota 4 tầng, Chu trình xóa an toàn 2 giai đoạn (Soft delete -> Permanent delete).

---

## PHẦN 1: MA TRẬN TỔNG QUAN PHÂN QUYỀN 4 CẤP (RBAC & ACCESS CONTROL)

| Phân hệ / Nghiệp vụ | System Admin | Tenant Admin | Department Admin | Employee (User) |
| :--- | :---: | :---: | :---: | :---: |
| **Quản trị Storage Pool (G-Drive, OneDrive, S3, Local)** | Toàn quyền cấu hình, test, gán quota | Không xem được cấu hình gốc | Không xem được cấu hình gốc | Không |
| **Quản trị Tenant (Doanh nghiệp)** | Tạo, khóa, cấp Quota Tenant | Chỉ quản lý Tenant của mình | Không | Không |
| **Quản trị Phòng ban (Department)** | Xem toàn hệ thống | Tạo phòng, cấp Quota, bổ nhiệm/offboard Lead | Thiết lập tên, mã phòng từ Quota ví tạm | Xem phòng ban của mình |
| **Quản trị Tài khoản (Users / Staff)** | Toàn hệ thống (CRUD, Reset Pass, Roles) | Tạo Department Admin, nhân viên tổ chức | Tạo Employee trong phòng ban, mời qua email | Quản lý thông tin cá nhân |
| **Hạn mức Quota (4 Tầng)** | Cấp Quota từ Pool -> Tenant, bật/tắt Feature | Cấp Quota Tenant -> Department, duyệt tăng quota phòng | Cấp Quota PB -> Nhân viên, duyệt tăng quota nhân viên | Xem dung lượng cá nhân, gửi yêu cầu tăng Quota |
| **Quản lý Tệp tin (Files / Folders)** | Giám sát toàn hệ thống (Audit) | Toàn bộ tệp tin trong Tenant | Toàn bộ tệp tin thuộc Phòng ban | Tệp tin cá nhân (My Drive) & Tệp được chia sẻ |
| **Chia sẻ tệp tin (Sharing & Permissions)** | Tra cứu & Audit | Tra cứu & Audit trong Tenant | Tra cứu trong phòng ban | Chủ sở hữu có quyền Share (View/Edit) & Thu hồi |
| **Thùng rác & Xóa an toàn (Trash & Lifecycle)** | Xem & Xóa vĩnh viễn hệ thống | Xóa mềm/Khôi phục/Xóa vĩnh viễn toàn Tenant | Xóa mềm/Khôi phục/Xóa vĩnh viễn trong PB | Xóa mềm/Khôi phục/Xóa vĩnh viễn file do mình sở hữu |

---

## PHẦN 2: CHI TIẾT TỪNG LUỒNG CHỨC NĂNG THEO ROLE & KỊCH BẢN KIỂM THỬ (TEST CASES)

### 1. Phân hệ Xác thực & Dùng chung (Authentication & Shared Flow)
*Đối tượng áp dụng: Tất cả người dùng*

#### 1.1 Đăng nhập & Quản lý Phiên (Local Auth & Token Lifecycle)
- **Luồng chuẩn (Happy Path):**
  - Nhập Email & Password đúng -> Trả về `accessToken` (JWT thời hạn ngắn) và Set-Cookie `cloud_dms_refresh_token` (HttpOnly, Secure, SameSite=Lax). FE lưu token và tự động điều hướng đúng Portal theo Role.
  - Khi `accessToken` hết hạn, API trả về 401 -> Axios Interceptor gọi `POST /api/auth/refresh` bằng Cookie hoặc Body để lấy AccessToken mới trong suốt với người dùng.
  - Đăng xuất (`POST /api/auth/logout`) -> Vô hiệu hóa Refresh Token trong DB, xóa cookie phía client.
- **Các trường hợp lỗi & Ngoại lệ (Edge / Failure Cases):**
  - *Sai mật khẩu liên tiếp (>5 lần):* Kiểm tra Rate Limiting (`auth` limiter) có trả về HTTP 429 Too Many Requests hay không.
  - *Tài khoản bị vô hiệu hóa (`IsActive = false`):* Bị chặn đăng nhập ngay từ bước xác thực, trả về thông báo phù hợp.
  - *Refresh Token giả mạo hoặc hết hạn:* Trả về 401 Unauthorized, client bắt buộc logout và chuyển về màn hình đăng nhập.
  - *Đăng nhập bằng ký tự đặc biệt, SQL Injection, XSS:* Input sanitization ngăn chặn triệt để.

#### 1.2 Đăng nhập Google OAuth2
- **Luồng chuẩn:**
  - Nhấp "Đăng nhập với Google" -> Điều hướng đến OAuth Consent của Google.
  - Sau khi xác nhận tại Google, callback về `/auth/google/callback` -> Backend cấp một-lần `ticket` (hạn 60 giây). FE đổi ticket qua `POST /api/auth/google/exchange` để nhận JWT.
- **Trường hợp lỗi:**
  - Email Google chưa được mời hoặc chưa đăng ký trong bất kỳ Tenant nào -> Báo lỗi "Tài khoản chưa được kích hoạt trên hệ thống".
  - Hủy cấp quyền trên màn hình Google -> Redirect an toàn về Login kèm query error, không crash giao diện.
  - Dùng lại ticket cũ đã trao đổi một lần -> HTTP 400 "Phiên đăng nhập đã hết hạn hoặc không hợp lệ".

#### 1.3 Kích hoạt tài khoản qua thư mời (Invitation Flow)
- **Luồng chuẩn:**
  - User nhận link `https://domain/accept-invitation?token=xxx&email=yyy`.
  - FE gọi `GET /api/auth/validate-invitation` để hiển thị tên tổ chức, phòng ban.
  - User nhập mật khẩu mới & xác nhận -> Gửi `POST /api/auth/accept-invitation` -> Kích hoạt tài khoản và đăng nhập.
- **Trường hợp lỗi:**
  - Token sai, token hết hạn (sau 24h hoặc 48h tùy cấu hình), hoặc email bị chỉnh sửa trên URL -> Báo lỗi hợp lệ, chặn nhập mật khẩu.
  - Token đã được sử dụng một lần -> Chặn kích hoạt lần 2.

---

### 2. Role 1: System Admin (Quản trị viên Hệ thống)

#### 2.1 Quản lý Storage Provider (Kho lưu trữ Cloud & Multi-Cloud Pool)
- **Luồng chuẩn:**
  - Kết nối Google Drive: Tải file Service Account JSON hoặc nhập Client ID/Secret.
  - Kết nối OneDrive: Bấm đăng nhập OAuth Microsoft popup -> Backend đổi `code` lấy `refresh_token` qua `POST /api/admin/storage-providers/onedrive/exchange-code` -> Tự động test dung lượng.
  - Bấm "Test Connection" (`POST /api/admin/storage-providers/test`) để kiểm tra quyền đọc/ghi trước khi bấm Lưu.
  - Theo dõi dung lượng tổng (Total Quota), đã cấp (Allocated), và còn khả dụng (Available).
- **Trường hợp kiểm thử đặc thù & Lỗi:**
  - *Token Google/OneDrive bị hết hạn hoặc thu hồi:* Hệ thống phải hiển thị trạng thái `Disconnected` / `Error` và ghi log cảnh báo thay vì làm treo luồng upload của người dùng.
  - *Xóa Storage Provider đang được gán cho Tenant:* Hệ thống bắt buộc từ chối xóa và hiển thị cảnh báo "Kho lưu trữ đang được sử dụng bởi X Tenant".
  - *Cấp quota vượt quá dung lượng vật lý thực tế:* Chặn nếu tổng quota phân bổ lớn hơn tổng dung lượng provider hỗ trợ.

#### 2.2 Quản trị Tenant & Phân bổ Quota Tầng 1 -> Tầng 2
- **Luồng chuẩn:**
  - Tạo mới Doanh nghiệp (Tenant), gán Storage Provider chỉ định và cấp Quota ban đầu (ví dụ: 100 GB).
  - Bật/Tắt tính năng yêu cầu tăng Quota (`PUT /api/admin/tenants/{tenantId}/quota-request-feature`).
  - Xem Dashboard Metrics toàn hệ thống (`GET /api/admin/quota-requests/metrics`).
- **Trường hợp kiểm thử đặc thù & Lỗi:**
  - *Giảm Quota của Tenant xuống thấp hơn dung lượng Tenant đang sử dụng thực tế:* Hệ thống phải từ chối hoặc cảnh báo nghiêm ngặt (không được làm âm dung lượng khả dụng).
  - *Bảo mật IDOR (C-1 Review):* Đảm bảo chỉ đúng SystemAdmin mới gọi được các API này; TenantAdmin không thể tự nâng Quota của mình bằng cách gọi thẳng API `api/admin/tenants/{tenantId}/quota`.

#### 2.3 Quản lý Người dùng toàn hệ thống & Audit Logs
- **Luồng chuẩn:**
  - Xem danh sách người dùng toàn hệ thống có phân trang, bộ lọc Tenant, Role, Status.
  - Tạo tài khoản gán quyền (SystemAdmin, TenantAdmin, DepartmentAdmin, Employee).
  - Khóa tài khoản (`IsActive = false`), đổi mật khẩu, mở khóa.
  - Xem Audit Logs toàn hệ thống để truy vết mọi hành vi thêm, sửa, xóa, cấp quota.
- **Trường hợp kiểm thử đặc thù:**
  - *Tự khóa hoặc tự hạ quyền tài khoản của chính mình:* Chặn SystemAdmin cuối cùng tự khóa chính mình để tránh lockout hệ thống.
  - *Tạo trùng Email:* Báo lỗi 400 "Email đã tồn tại trên hệ thống".

---

### 3. Role 2: Tenant Admin (Quản trị viên Doanh nghiệp)

#### 3.1 Quản trị Phòng ban (Department) & Phân bổ Quota Tầng 2 -> Tầng 3
- **Luồng chuẩn:**
  - Xem danh sách phòng ban, số lượng nhân sự, trưởng phòng, dung lượng đã cấp và dung lượng đang dùng.
  - Điều chỉnh Quota cho phòng ban (`PUT /api/tenant/{tenantId}/departments/{departmentId}/quota`).
- **Trường hợp kiểm thử đặc thù & Lỗi:**
  - *Tổng Quota cấp cho tất cả các phòng ban vượt quá Quota của Tenant:* Báo lỗi 400 ngay lập tức "Tổng hạn mức các phòng ban vượt quá hạn mức cho phép của tổ chức".
  - *Thu hồi Quota của phòng ban xuống thấp hơn mức phòng ban đang dùng thực tế:* Báo lỗi "Hạn mức mới không được nhỏ hơn dung lượng hiện tại phòng ban đang lưu trữ".

#### 3.2 Bổ nhiệm & Quản lý Trưởng phòng (Department Admin)
- **Luồng chuẩn:**
  - Tạo Department Admin mới (`POST /api/tenant/{id}/department-admins`): Nhập email, họ tên, hạn mức cá nhân & hạn mức phòng ban ví tạm. Hệ thống gửi mail kích hoạt kèm token.
  - Trưởng phòng sau khi kích hoạt sẽ tự thực hiện thiết lập tên phòng, mã phòng (`SetupDepartment`).
- **Nghiệp vụ đặc thù cực kỳ quan trọng: Offboard & Bổ nhiệm khuyết Lead:**
  - *Kịch bản 1: Offboard Trưởng phòng (`POST /api/tenant/{id}/department-admins/offboard`)*:
    - Trưởng phòng nghỉ việc -> TenantAdmin chỉ định người tiếp nhận (TargetUserId) hoặc tạo Email Trưởng phòng mới.
    - Hệ thống chuyển giao toàn bộ File, Thư mục, quyền sở hữu và Quota sang người mới trong một Database Transaction duy nhất.
    - Tài khoản cũ bị khóa ngay lập tức.
  - *Kịch bản 2: Bổ nhiệm Trưởng phòng cho phòng ban khuyết Lead (`POST /api/tenant/{id}/departments/{deptId}/assign-lead`)*:
    - Thăng chức một nhân viên nội bộ trong phòng lên làm Lead, hoặc mời Email bên ngoài.
    - Chuyển giao Kho Tạm giữ nguyên trạng toàn bộ dữ liệu của phòng ban đó mà không làm thất thoát dữ liệu.
- **Trường hợp kiểm thử lỗi:**
  - Offboard chọn người tiếp nhận thuộc Tenant khác -> Bị chặn 403/400 (Anti-IDOR).
  - Bổ nhiệm Lead mới khi phòng ban đã có Trưởng phòng đang hoạt động mà chưa offboard -> Báo lỗi xung đột trạng thái.

#### 3.3 Duyệt yêu cầu tăng Quota từ Trưởng phòng
- **Luồng chuẩn:**
  - Nhận yêu cầu tăng Quota từ Trưởng phòng gửi lên.
  - Bấm "Duyệt" (chấp nhận toàn bộ số GB hoặc chỉ duyệt một phần số GB) hoặc "Từ chối" (bắt buộc nhập lý do từ chối).
  - Sau khi duyệt, Quota của Tenant bị trừ vào kho trống và cộng vào Quota của phòng ban đó.

---

### 4. Role 3: Department Admin (Trưởng phòng)

#### 4.1 Khởi tạo Phòng ban ban đầu (Department Setup)
- **Luồng chuẩn:**
  - Đăng nhập lần đầu sau khi được TenantAdmin cấp tài khoản.
  - Giao diện yêu cầu hoàn tất thiết lập phòng ban (`GET /api/department/setup-info`).
  - Nhập Tên phòng ban, Mã phòng ban (Code), phân bổ Quota cá nhân cho mình từ ví tạm (`POST /api/department/setup`).
  - Hệ thống tự động tạo cấu trúc thư mục gốc cho phòng ban.
- **Trường hợp lỗi:**
  - Trùng mã phòng ban (Code) trong cùng một Tenant -> Báo lỗi trùng lặp.
  - Quota cá nhân trưởng phòng yêu cầu vượt quá tổng Quota được TenantAdmin cấp cho phòng.

#### 4.2 Quản trị Nhân viên & Cấp Quota Tầng 3 -> Tầng 4
- **Luồng chuẩn:**
  - Thêm nhân viên vào phòng (`POST /api/department/{id}/employees`): Điền thông tin, gán hạn mức cá nhân (StorageQuotaBytes). Hệ thống gửi email kích hoạt.
  - Xem bảng danh sách nhân viên kèm tiến độ sử dụng Quota (Used / Allocated / Percentage).
  - Điều chỉnh tăng/giảm Quota cá nhân cho nhân viên (`PUT /api/department/{id}/quota/users/{userId}`).
- **Trường hợp kiểm thử đặc thù & Lỗi:**
  - *Cấp Quota cho nhân viên làm tổng Quota nhân viên vượt quá Quota của Phòng:* Chặn 400 ngay tại handler.
  - *Giảm Quota của nhân viên xuống thấp hơn dung lượng nhân viên đó đang chứa file:* Chặn giao dịch.
  - *Truy cập nhân viên của phòng ban khác:* Trả về 403 Forbidden hoặc 404 Fail-closed.

#### 4.3 Duyệt / Từ chối yêu cầu tăng Quota của Nhân viên
- **Luồng chuẩn:**
  - Xem danh sách yêu cầu chờ duyệt (`GET /api/quota/requests/pending-for-me`).
  - Duyệt đủ hoặc duyệt một phần (`POST /api/quota/requests/{id}/decide`).
  - Từ chối kèm lý do (`POST /api/quota/requests/{id}/reject`).
  - Hệ thống tự động cập nhật Quota nhân viên và ghi lịch sử QuotaHistory.
- **Trường hợp lỗi:**
  - Duyệt tăng dung lượng nhưng Quota khả dụng của phòng ban hiện tại không còn đủ -> Báo lỗi "Dung lượng phòng ban không đủ, vui lòng gửi yêu cầu lên Tenant Admin".

---

### 5. Role 4: Employee / Standard User (Nhân viên / Người dùng)

#### 5.1 Quản lý Tệp tin Cá nhân (My Drive) & Thư mục
- **Luồng chuẩn:**
  - Tạo thư mục con (`POST /api/files/folders`), đổi tên, di chuyển file vào thư mục.
  - Tải lên tệp tin thông thường (`POST /api/files/upload`): Cho phép chọn tối đa 20 file/lần, tổng dung lượng request <= 100MB.
  - Tải lên tệp tin lớn dạng Multipart Upload (`POST /api/files/upload-sessions` -> Presign parts -> Complete).
  - Hệ thống kiểm tra: Dung lượng file <= Dung lượng còn lại của User & Department & Tenant.
  - Quét virus ClamAV tự động trên luồng Stream trước khi ghi lên Cloud.
  - Tính toán SHA-256 Hash để kiểm tra toàn vẹn.
- **Trường hợp kiểm thử lỗi & Ngoại lệ:**
  - *Upload file khi Quota cá nhân còn 5MB nhưng file nặng 10MB:* Trả về lỗi 400 `UploadQuotaExceededException`.
  - *Upload file nhiễm virus (dùng file mẫu EICAR test string):* ClamAV phát hiện mã độc -> Hủy stream, xóa cache tạm, trả về cảnh báo "Tệp tin chứa mã độc, đã bị chặn".
  - *Gửi request upload > 100MB không qua Multipart:* Nginx / Kestrel chặn HTTP 413 Payload Too Large.
  - *Upload file rỗng (0-byte):* Bỏ qua hoặc báo lỗi phù hợp.

#### 5.2 Tải xuống & Xem trước tệp tin (Download & Preview)
- **Luồng chuẩn:**
  - Tải xuống (`GET /api/files/{id}/download`): Backend cấp Presigned URL và chuyển hướng 302 trực tiếp sang Object Storage (Google Drive / S3 / OneDrive) để tối ưu băng thông backend.
  - Xem trước (`POST /api/files/{id}/preview` & `GET /api/files/{id}/preview`): Hỗ trợ xem trực tiếp tài liệu PDF, hình ảnh, video, tệp văn bản.
  - Đọc nội dung văn bản (`GET /api/files/{id}/text`): Phục vụ tìm kiếm toàn văn và trích xuất.
- **Trường hợp kiểm thử lỗi:**
  - User A cố tình tải file của User B (khác phòng ban và không được chia sẻ) bằng cách truyền `id` trên URL -> Hệ thống áp dụng cơ chế Fail-closed, trả về: `"Tệp tin không tồn tại hoặc đã bị xóa."` (Chống IDOR/BOLA triệt để).
  - Tải file đang nằm trong thùng rác mà chưa khôi phục -> Chặn truy cập.

#### 5.3 Chia sẻ tệp tin (File Sharing & Access Control)
- **Luồng chuẩn:**
  - Chủ sở hữu tệp (`OwnerId`) mở modal Share (`POST /api/files/{id}/share`), nhập email đồng nghiệp trong cùng Tenant, chọn quyền `Viewer` hoặc `Editor`, có thể đặt ngày hết hạn (`ExpiresAt`).
  - Người nhận mở tab "Shared with me" (`GET /api/files/shared`) thấy tệp xuất hiện.
  - Thu hồi quyền chia sẻ (`DELETE /api/files/{id}/share/{recipientId}`): Người nhận lập tức mất quyền truy cập.
- **Trường hợp kiểm thử lỗi:**
  - Người chỉ có quyền `Viewer` cố tình gọi API chia sẻ cho người thứ ba -> Bị chặn 403 "Chỉ chủ sở hữu tệp tin mới có quyền chia sẻ".
  - Chia sẻ cho người thuộc Tenant khác -> Bị chặn (chỉ cho phép chia sẻ nội bộ).
  - Tệp chia sẻ đã quá hạn `ExpiresAt` -> Người nhận không xem hoặc tải được nữa.

#### 5.4 Chu trình xóa 2 giai đoạn (Two-Stage Deletion Lifecycle)
- **Luồng chuẩn:**
  - **Giai đoạn 1 (Xóa mềm):** Bấm Xóa file -> Gọi `DELETE /api/files/{id}` -> File chuyển sang Thùng rác (`IsDeleted = true`). File vẫn còn trên Cloud, **Quota CHƯA được giải phóng** (đúng theo spec).
  - **Giai đoạn 2A (Khôi phục):** Vào Thùng rác bấm "Khôi phục" (`POST /api/files/{id}/restore`) -> File quay lại My Drive nguyên vẹn.
  - **Giai đoạn 2B (Xóa vĩnh viễn):** Vào Thùng rác bấm "Xóa vĩnh viễn" (`DELETE /api/files/{id}/permanent`) -> Backend xóa vật lý trên Cloud Storage và **hoàn trả Quota cho cả 4 tầng (User, Department, Tenant, Provider)** trong giao dịch an toàn.
- **Trường hợp kiểm thử lỗi:**
  - Nhân viên xóa vĩnh viễn file không phải do mình tải lên -> Bị chặn (chỉ owner hoặc cấp quản lý mới được xóa).
  - Bấm xóa vĩnh viễn nhiều lần liên tiếp -> Header `Idempotency-Key` bảo đảm chỉ thực hiện trừ Quota và hủy file 1 lần duy nhất.

#### 5.5 Quy trình Yêu cầu Tăng Quota (Quota Request Workflow)
- **Luồng chuẩn:**
  - Dung lượng sắp đầy -> Bấm "Yêu cầu tăng Quota" (`POST /api/quota/requests`).
  - Nhập số GB muốn tăng, lý do chi tiết.
  - Yêu cầu ở trạng thái `Pending`.
  - Có thể tự hủy yêu cầu khi chưa ai duyệt (`POST /api/quota/requests/{id}/cancel`).
  - Xem lịch sử biến động Quota cá nhân (`GET /api/quota/requests/history`).
- **Trường hợp kiểm thử lỗi:**
  - Gửi tiếp yêu cầu mới khi đã có một yêu cầu đang ở trạng thái `Pending` -> Báo lỗi "Bạn đang có yêu cầu chờ xử lý, không thể tạo thêm".
  - Tenant chưa được SystemAdmin bật tính năng Quota Request -> Trả về lỗi 400 tính năng chưa kích hoạt.
  - SystemAdmin tự tạo yêu cầu quota cho mình -> Bị chặn (SystemAdmin là cấp cao nhất, không ai duyệt).

---

## PHẦN 3: GIẢ LẬP NHIỀU LUỒNG DÙNG ĐỒNG THỜI (CONCURRENCY & RACE CONDITION SCENARIOS)

Đây là các kịch bản quan trọng nhất cần kiểm thử kỹ lưỡng trước khi Go-Live để tránh crash hệ thống, rò rỉ dung lượng hoặc sai lệch dữ liệu:

### Kịch bản C1: Đua dung lượng Quota (Double Spending / Race Condition Upload)
- **Mô tả tình huống:**
  - Hạn mức Quota còn lại của User chỉ còn **15 MB**.
  - User mở 2 tab trình duyệt hoặc 2 thiết bị khác nhau, bấm Upload đồng thời 2 file, mỗi file nặng **10 MB** (tổng 20 MB).
- **Kỳ vọng hệ thống:**
  - Giao dịch phải dùng cơ chế Khóa lạc quan (Optimistic Concurrency với `RowVersion` / Concurrency Token) hoặc Khóa bi quan / Isolation Level thích hợp.
  - **Kết quả đúng:** File 1 tải lên thành công (tiêu hao 10 MB, còn 5 MB); File 2 lập tức bị từ chối với lỗi `UploadQuotaExceededException` (5 MB không đủ cho 10 MB).
  - **Lỗi nghiêm trọng nếu xảy ra:** Cả 2 file đều upload thành công -> Quota bị âm (-5 MB), vi phạm tính toàn vẹn 4 tầng.

### Kịch bản C2: Xung đột Duyệt Quota & Thu hồi Quota Phòng ban
- **Mô tả tình huống:**
  - Phòng ban A có Quota trống khả dụng là **10 GB**.
  - Nhân viên X gửi yêu cầu xin thêm **10 GB**.
  - Cùng 1 giây:
    - Luồng 1: Trưởng phòng bấm "Duyệt cấp 10 GB cho nhân viên X".
    - Luồng 2: Tenant Admin ở màn hình ngoài bấm "Thu hồi 5 GB của phòng ban A".
- **Kỳ vọng hệ thống:**
  - Cơ chế Database Transaction đảm bảo tính tuần tự (Serializability).
  - Một trong hai giao dịch phải thành công trước; giao dịch sau khi phát hiện dung lượng không còn đủ sẽ báo lỗi xung đột hoặc rollback an toàn, không để Quota phòng ban bị âm.

### Kịch bản C3: Tranh chấp Xóa vĩnh viễn và Tải xuống đồng thời
- **Mô tả tình huống:**
  - User 1 đang gửi request Download file lớn (mất 5-10 giây để kéo stream hoặc redirect URL).
  - User 2 (hoặc chính User 1 trên tab khác) bấm Xóa vĩnh viễn (`PermanentDelete`) file đó.
- **Kỳ vọng hệ thống:**
  - Nếu đã sinh Presigned URL: Client tiếp tục tải từ Cloud Storage đến khi hết hạn URL; DB đã xóa metadata file.
  - Nếu download qua backend proxy: Phải xử lý `ObjectNotFoundException` mượt mà, không quăng unhandled 500 error ra log.

### Kịch bản C4: Đồng thời Thu hồi quyền chia sẻ & Truy cập tệp tin
- **Mô tả tình huống:**
  - Người chia sẻ (Owner) bấm "Thu hồi chia sẻ" (`RevokeShare`).
  - Đồng thời người nhận đang bấm "Xem trước" (`Preview`) hoặc "Tải xuống" (`Download`).
- **Kỳ vọng hệ thống:**
  - Request nào đến sau thời điểm bản ghi ACL bị xóa phải lập tức bị chặn với mã 403 Forbidden hoặc 404 Fail-closed. Không để lọt dữ liệu qua cache.

### Kịch bản C5: Trưởng phòng đang Upload thì bị Tenant Admin Offboard
- **Mô tả tình huống:**
  - Trưởng phòng đang tải lên file lớn dạng Multipart (đang upload part 3/10).
  - Tenant Admin thực hiện Offboard Trưởng phòng này và bàn giao phòng ban cho người khác.
- **Kỳ vọng hệ thống:**
  - Token của Trưởng phòng cũ phải bị vô hiệu hóa khi gọi bước `complete` Multipart.
  - Quá trình bàn giao dữ liệu không bị deadlock database với tiến trình upload.

### Kịch bản C6: Bắn hàng loạt Request trùng lặp (Idempotency Replay Test)
- **Mô tả tình huống:**
  - Do mạng lag hoặc người dùng click đúp, client bắn 5 request `DELETE /api/files/{id}/permanent` cùng lúc kèm cùng 1 `Idempotency-Key`.
- **Kỳ vọng hệ thống:**
  - Chỉ 1 request đầu tiên thực thi logic tiêu hủy file và hoàn trả quota.
  - 4 request sau nhận kết quả cached hoặc phản hồi thành công tương đương mà **không hoàn trả quota nhiều lần** (không tạo lỗi cộng dồn quota ảo).

### Kịch bản C7: Tải cao điểm diện rộng (High Load / Stress Test với k6)
- **Mục tiêu:** Kiểm tra độ chịu tải của API Gateway, Connection Pool MySQL và File Storage.
- **Thông số test (dựa trên k6 script có sẵn):**
  - Mức 1: 100 concurrent users trong 30s (Baseline bình thường).
  - Mức 2: 1,000 concurrent users trong 1 phút (Giờ cao điểm làm việc).
  - Mức 3: 10,000 requests đột biến trong 2 phút (Spike / Stress limit).
- **Chỉ số nghiệm thu (SLO/SLA):**
  - 95% request phản hồi < 2000ms (`p(95) < 2s`).
  - Tỷ lệ lỗi HTTP 5xx < 1% (`rate < 0.01`).
  - Tỷ lệ lỗi Rate Limiting HTTP 429 xuất hiện đúng ngưỡng bảo vệ backend.

---

## PHẦN 4: MA TRẬN PHÂN CÔNG CÔNG VIỆC KIỂM THỬ & SỬA LỖI (WORK BREAKDOWN STRUCTURE)

Để hoàn thành việc test và fix nhanh chóng, khuyến nghị chia team làm 4 nhóm chức năng (Functional Squads) và 1 nhóm Hiệu năng/Hạ tầng:

```mermaid
graph TD
    A[Trưởng dự án / QA Lead] --> B[Tester 1: Auth & System Admin]
    A --> C[Tester 2: Tenant & Department Admin]
    A --> D[Tester 3: Quản lý Files, Virus & Sharing]
    A --> E[Tester 4: Quota 4 Tầng & Phê duyệt]
    A --> F[DevOps / Performance: Load & Stress Test]
```

### Bảng phân công chi tiết:

| Nhóm / Người phụ trách | Module & Luồng chức năng | Đầu việc kiểm thử cụ thể | Mức độ ưu tiên | Trạng thái |
| :--- | :--- | :--- | :---: | :---: |
| **Tester 1 + Dev Backend 1** | **Xác thực, Phân quyền & System Admin** | - Login Email/Password, Refresh token, Auto-refresh interceptor.<br>- Google OAuth2 login & exchange ticket.<br>- Quản lý Storage Provider (Google Drive, OneDrive OAuth).<br>- CRUD User toàn hệ thống, gán quyền, đổi mật khẩu.<br>- Thử nghiệm Rate Limiting và Anti-Brute force. | **P0 (Blocker)** | Cần test ngay |
| **Tester 2 + Dev Fullstack 1** | **Tenant Admin & Department Admin** | - Luồng phân bổ Quota từ Tenant -> Phòng ban.<br>- Tạo Trưởng phòng, nhân viên, gửi mail kích hoạt.<br>- **Kiểm tra nghiêm ngặt kịch bản Offboard Trưởng phòng** (bàn giao file, quota).<br>- Bổ nhiệm Trưởng phòng khuyết Lead.<br>- Setup phòng ban lần đầu từ ví tạm. | **P0 (Blocker)** | Cần test ngay |
| **Tester 3 + Dev Backend 2** | **Quản lý Files & Lưu trữ Đám mây** | - Upload đơn/đa file (<=20 files, <=100MB).<br>- Multipart Upload session với file dung lượng lớn.<br>- Quét virus ClamAV (test file sạch vs file EICAR malware).<br>- Tải xuống trực tiếp qua Presigned URL.<br>- Xem trước file (PDF, hình ảnh, văn bản).<br>- Chia sẻ file, phân quyền Viewer/Editor, thu hồi quyền.<br>- Vòng đời xóa 2 giai đoạn (Xóa mềm -> Thùng rác -> Xóa vĩnh viễn). | **P0 (Blocker)** | Cần test ngay |
| **Tester 4 + Dev Frontend 1** | **Quản trị Quota 4 Tầng & Quy trình Duyệt** | - Kiểm tra tính toàn vẹn Quota 4 tầng (Pool -> Tenant -> Dept -> User).<br>- Tạo yêu cầu tăng Quota, kiểm tra chặn trùng lặp.<br>- Trưởng phòng / TenantAdmin duyệt đủ / duyệt một phần / từ chối.<br>- Hủy yêu cầu quota.<br>- Xem bảng biểu lịch sử biến động Quota (QuotaHistory). | **P1 (Critical)** | Cần test ngay |
| **DevOps / QA Lead** | **Kiểm thử Đồng thời & Chịu tải (Concurrency & Load)** | - Chạy kịch bản k6 (`benchmark_k6.js`) với 100, 1.000 và 10.000 VUs.<br>- Giả lập đua quota (Double-spending upload).<br>- Giả lập xung đột Duyệt Quota vs Thu hồi Quota.<br>- Kiểm tra Idempotency-Key chống click tặc / replay request.<br>- Giám sát RAM, CPU, MySQL Connection Pool, Redis/Memory Cache khi tải cao. | **P0 (Blocker)** | Cần test ngay |

---

## PHẦN 5: BẢNG PHÂN LOẠI MỨC ĐỘ LỖI & QUY TRÌNH XỬ LÝ (BUG SEVERITY & SLA)

Khi phát hiện lỗi trong quá trình test, mọi người gắn tag theo quy ước sau:

| Cấp độ | Định nghĩa | Ví dụ thực tế | Thời gian khắc phục (SLA) |
| :---: | :--- | :--- | :---: |
| **P0 - Blocker** | Lỗi làm chết hệ thống, rò rỉ dữ liệu chéo Tenant (IDOR), virus lọt qua, sai lệch hạn mức Quota hoặc crash server không thể thao tác tiếp. | - User Tenant A xem được file Tenant B.<br>- Upload file vượt hạn mức làm âm Quota.<br>- ClamAV không quét được file mã độc.<br>- Không thể đăng nhập hoặc làm mới token. | **Fix ngay trong 2 - 4 giờ** (Dừng deploy) |
| **P1 - Critical** | Chức năng chính bị lỗi không có giải pháp thay thế tạm thời. | - Trưởng phòng duyệt Quota nhưng DB không cập nhật.<br>- Không thể offboard Trưởng phòng.<br>- Không tạo được tài khoản nhân viên mới. | **Fix trong vòng 8 - 12 giờ** |
| **P2 - Major** | Chức năng bị lỗi nhưng người dùng có thể dùng cách khác tạm thời, hoặc lỗi giao diện gây hiểu lầm. | - Bộ lọc tìm kiếm file không ăn theo ngày tạo.<br>- Modal preview file load chậm hoặc lỗi định dạng hiếm.<br>- Báo lỗi chưa Việt hóa đúng. | **Fix trong vòng 24 - 48 giờ** |
| **P3 - Minor** | Lỗi thẩm mỹ, căn chỉnh CSS, lỗi chính tả thông báo. | - Lệch lề icon trong table.<br>- Sai màu badge trạng thái. | **Fix trước ngày Go-Live** |

---

## PHẦN 6: CHECKLIST NGHIỆM THU TRƯỚC GIỜ G (GO-LIVE READINESS CHECKLIST)

Trước khi bật công tắc đưa hệ thống vào hoạt động thật, Trưởng dự án và Tech Lead bắt buộc phải tick đủ 10 tiêu chí sau:

- [ ] **1. Môi trường & Bí mật:** Không còn bất kỳ secret key, password, connection string nào hardcode trong source code; toàn bộ đọc từ biến môi trường production (`.env.production` an toàn).
- [ ] **2. Bảo vệ Cô lập Tenant (Zero IDOR):** 100% endpoint thao tác dữ liệu đều trích xuất `TenantId` từ JWT Token; không có endpoint nào nhận `tenantId` tự do từ client mà không kiểm tra quyền sở hữu.
- [ ] **3. Antivirus ClamAV Active:** Dịch vụ ClamAV daemon đang chạy ổn định; chính sách Fail-Closed hoạt động đúng (nếu ClamAV chết thì chặn upload file trên môi trường production).
- [ ] **4. Quota Integrity:** Thử nghiệm kịch bản xóa vĩnh viễn và upload đồng thời không làm thất thoát hoặc sai lệch 1 byte dung lượng nào trong bảng Quota.
- [ ] **5. Cloud Storage Credentials:** Các kết nối Google Drive, OneDrive, S3 đều đã test thành công trên môi trường thật với tài khoản doanh nghiệp chính thức.
- [ ] **6. Hạn mức & Giới hạn tải (Rate Limiting):** Cấu hình Rate Limiting cho login, search và upload hoạt động chuẩn, bảo vệ backend chống tấn công DDoS nhẹ và Brute-force.
- [ ] **7. Idempotency Guard:** Toàn bộ các thao tác Xóa, Khôi phục, Chia sẻ, Cấp quota đều tôn trọng header `Idempotency-Key`.
- [ ] **8. Sao lưu Cơ sở dữ liệu (Database Backup):** Đã thiết lập cơ chế tự động backup MySQL định kỳ (hàng ngày hoặc snapshot liên tục) và đã diễn tập kịch bản khôi phục (Restore drill) thành công.
- [ ] **9. Giám sát & Ghi log (Monitoring & Logging):** Hệ thống ghi nhận đầy đủ Exception log, Audit log của người dùng, sẵn sàng công cụ tra cứu khi phát sinh sự cố.
- [ ] **10. Ký duyệt nghiệm thu (Sign-off):** Tất cả các lỗi P0 và P1 đã được đóng (Closed); đội ngũ QA và các bên liên quan ký duyệt sẵn sàng Go-Live.
