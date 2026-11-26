# Hướng Dẫn Chi Tiết Tạo Mới Khóa Google OAuth 2.0 & Gmail App Password

Tài liệu này hướng dẫn chi tiết từng bước (cầm tay chỉ việc) từ đầu để tạo mới 2 bộ khóa kết nối Google cho hệ thống CloudDMS:
1. **Google OAuth 2.0 Credentials** (`Client ID` và `Client Secret`) phục vụ tính năng **Đăng nhập bằng Google**.
2. **Gmail App Password** (`SenderEmail` và `Mật khẩu ứng dụng 16 ký tự`) phục vụ tính năng **Hệ thống tự động gửi Email thông báo & Thư mời**.

---

# PHẦN 1: Tạo Mới Google OAuth 2.0 (`Client ID` & `Client Secret`)

### Bước 1.1: Đăng nhập Google Cloud Console & Tạo Project mới
1. Mở trình duyệt và truy cập: [https://console.cloud.google.com](https://console.cloud.google.com).
2. Đăng nhập bằng tài khoản Google (Gmail hoặc Google Workspace của bạn).
3. Ở thanh tiêu đề trên cùng, bấm vào thanh chọn dự án (Project dropdown) -> Bấm **NEW PROJECT** (Dự án mới).
4. Điền thông tin:
   - **Project name:** `CloudDMS-Portal` (hoặc tên tùy chọn).
   - **Organization:** Để mặc định `No organization` (hoặc tổ chức của bạn nếu có).
5. Bấm **CREATE** (Tạo) và đợi khoảng 10-15 giây để Google khởi tạo dự án.
6. Sau khi tạo xong, bấm vào thông báo chuông ở góc trên bên phải -> Chọn **SELECT PROJECT** để chuyển sang dự án vừa tạo.

---

### Bước 1.2: Cấu hình Màn hình chấp thuận (OAuth Consent Screen)
*(Đây là màn hình người dùng nhìn thấy khi bấm "Đăng nhập bằng Google")*

1. Trên thanh tìm kiếm ở đầu trang Console, gõ **`OAuth consent screen`** -> Chọn kết quả hiển thị.
   *(Hoặc vào Menu ☰ -> **APIs & Services** -> **OAuth consent screen**)*.
2. **Chọn loại người dùng (User Type):**
   - Chọn **External** (Người dùng bên ngoài — cho phép mọi tài khoản Gmail/Workspace đăng nhập).
   - *(Nếu dùng nội bộ doanh nghiệp có Google Workspace, bạn có thể chọn Internal)*.
   - Bấm **CREATE**.
3. **Điền thông tin ứng dụng (App information):**
   - **App name:** `CloudDMS Enterprise`
   - **User support email:** Chọn email của bạn.
   - **Developer contact information:** Nhập email của bạn (Google dùng để gửi cảnh báo kỹ thuật).
   - *(Các mục App logo, App domain có thể bỏ qua khi chạy dev/nội bộ)*.
   - Bấm **SAVE AND CONTINUE** (Lưu và tiếp tục).
4. **Cấu hình Phạm vi truy cập (Scopes):**
   - Bấm nút **ADD OR REMOVE SCOPES**.
   - Tích chọn 3 quyền cơ bản ở bảng đầu tiên:
     - `.../auth/userinfo.email` (Xem địa chỉ email)
     - `.../auth/userinfo.profile` (Xem thông tin cơ bản: họ tên, ảnh đại diện)
     - `openid` (Xác thực OpenID Connect)
   - Bấm **UPDATE** ở cuối bảng -> Bấm **SAVE AND CONTINUE**.
5. **Thêm Người dùng thử nghiệm (Test users - Rất quan trọng khi chưa Publish app):**
   - Khi app ở chế độ *Testing*, chỉ những email được thêm vào danh sách này mới đăng nhập được.
   - Bấm **+ ADD USERS** -> Nhập các email bạn dùng để test (ví dụ: email cá nhân, email nhân viên test).
   - Bấm **ADD** -> Bấm **SAVE AND CONTINUE**.
6. Bấm **BACK TO DASHBOARD** để hoàn tất.

---

### Bước 1.3: Tạo mới OAuth 2.0 Client ID
1. Ở thanh menu bên trái, chọn mục **Credentials** (Thông tin xác thực).
2. Ở đầu trang, bấm **+ CREATE CREDENTIALS** -> Chọn **OAuth client ID**.
3. **Application type (Loại ứng dụng):** Chọn **Web application**.
4. **Name (Tên client):** Nhập `Cloud-DMS-WebClient`.
5. **Authorized JavaScript origins (Nguồn gốc JavaScript được ủy quyền):**
   - Bấm **+ ADD URI** và thêm các nguồn gốc gọi đăng nhập:
     - Chạy dev local: `https://localhost:8443`
     - Chạy direct Vite: `http://localhost:3000`
     - *(Khi deploy lên server thật: thêm tên miền thật, ví dụ `https://clouddms.yourcompany.com:8443`)*.
6. **Authorized redirect URIs (URI chuyển hướng được ủy quyền - QUAN TRỌNG NHẤT):**
   - Bấm **+ ADD URI** và thêm chính xác đường dẫn callback của Backend:
     - Đường dẫn qua Gateway Kong: `https://localhost:8443/api/auth/google/callback`
     - Đường dẫn trực tiếp dev API: `http://localhost:5289/api/auth/google/callback`
     - *(Khi deploy lên server thật: thêm `https://clouddms.yourcompany.com:8443/api/auth/google/callback`)*.
7. Bấm **CREATE** (Tạo).

---

### Bước 1.4: Lưu trữ Client ID và Client Secret
Sau khi bấm Create, một cửa sổ popup **OAuth client created** sẽ hiện lên:
- **Your Client ID:** Dạng chuỗi dài kết thúc bằng `.apps.googleusercontent.com` (Bấm icon sao chép 📋).
- **Your Client Secret:** Dạng chuỗi mã bí mật bắt đầu bằng `GOCSPX-...` (Bấm icon sao chép 📋).

> [!WARNING]
> Lưu trữ 2 chuỗi này vào nơi an toàn. Tuyệt đối không commit trực tiếp `Client Secret` lên kho mã nguồn Git công khai.

---
---

# PHẦN 2: Tạo Mới `SenderEmail` & Mật Khẩu Ứng Dụng (Gmail App Password)

Google không cho phép phần mềm đăng nhập trực tiếp bằng mật khẩu tài khoản Gmail chính để chống lộ mật khẩu. Thay vào đó, bạn tạo 1 **Mật khẩu ứng dụng (App Password)** gồm 16 ký tự riêng biệt dành cho CloudDMS.

### Bước 2.1: Bật Xác minh 2 bước (2-Step Verification)
*(Nếu tài khoản Google của bạn đã bật xác minh 2 bước thì bỏ qua bước này, chuyển sang Bước 2.2)*.

1. Truy cập trang quản lý bảo mật Google: [https://myaccount.google.com/security](https://myaccount.google.com/security).
2. Cuộn xuống mục **Cách bạn đăng nhập vào Google** (How you sign in to Google) -> Bấm vào **Xác minh 2 bước** (2-Step Verification).
3. Bấm **Bắt đầu (Get started)**.
4. Nhập mật khẩu tài khoản Google để xác nhận danh tính.
5. Nhập số điện thoại của bạn -> Chọn nhận mã qua **Tin nhắn văn bản (SMS)** -> Bấm **Tiếp theo**.
6. Nhập mã 6 chữ số Google gửi về điện thoại của bạn -> Bấm **Tiếp theo** -> Bấm **BẬT (Turn on)**.

---

### Bước 2.2: Tạo Mật khẩu ứng dụng mới (App Password)
1. Truy cập trực tiếp vào liên kết tạo mật khẩu ứng dụng của Google:
   👉 [https://myaccount.google.com/apppasswords](https://myaccount.google.com/apppasswords)
   *(Hoặc tại thanh tìm kiếm trên trang Google Account, gõ chữ `Mật khẩu ứng dụng` rồi bấm vào kết quả)*.
2. Nếu Google yêu cầu đăng nhập lại mật khẩu, bạn nhập mật khẩu tài khoản của mình.
3. Tại ô **Tên ứng dụng (App name):**
   - Nhập tên ứng dụng đại diện, ví dụ: `CloudDMS Mailer`.
4. Bấm nút **Tạo (Create)**.
5. Màn hình xuất hiện cửa sổ **Mật khẩu ứng dụng đã tạo**:
   - Google hiển thị một chuỗi **16 ký tự màu vàng** được chia thành 4 cụm (ví dụ: `xxxx yyyy zzzz wwww`).
6. **Sao chép chuỗi 16 ký tự này:**
   - Bạn hãy copy lại chuỗi này ngay lập tức (vì Google chỉ hiển thị chuỗi này **một lần duy nhất**).
   - Bấm nút **Xong (Done)**.

---

### Bước 2.3: Tổng kết thông số điền vào hệ thống

| Thông số cấu hình | Giá trị lấy được | Ghi chú |
| :--- | :--- | :--- |
| **`EMAIL_SMTP_HOST`** | `smtp.gmail.com` | Máy chủ gửi mail của Google |
| **`EMAIL_SMTP_PORT`** | `587` | Cổng STARTTLS chuẩn |
| **`SenderEmail`** | `diachicuaban@gmail.com` | Địa chỉ Gmail bạn vừa dùng để tạo khóa |
| **`Email Password`** | `xxxxyyyyzzzzwwww` | Chuỗi 16 ký tự vừa tạo (viết liền không khoảng trắng) |

---

# PHẦN 3: Cách Đưa 2 Bộ Khóa Mới Này Vào Dự Án CloudDMS

### Cách 1: Khi chạy trên môi trường Development (Máy cá nhân)
Mở PowerShell tại thư mục dự án và chạy các lệnh sau (thay các giá trị thật của bạn vào):

```powershell
# 1. Cấu hình Google OAuth cho Auth Service
dotnet user-secrets set --project "Cloud-DMS/src/CloudDms.Auth.API" "GoogleOidc:ClientId" "59488796276-xxxxx.apps.googleusercontent.com"
dotnet user-secrets set --project "Cloud-DMS/src/CloudDms.Auth.API" "GoogleOidc:ClientSecret" "GOCSPX-xxxxx"

# 2. Cấu hình Google OAuth & Gmail App Password cho DMS Core API
dotnet user-secrets set --project "Cloud-DMS/src/CleanArchCqrs.API" "GoogleAuth:ClientId" "59488796276-xxxxx.apps.googleusercontent.com"
dotnet user-secrets set --project "Cloud-DMS/src/CleanArchCqrs.API" "GoogleAuth:ClientSecret" "GOCSPX-xxxxx"
dotnet user-secrets set --project "Cloud-DMS/src/CleanArchCqrs.API" "EmailSettings:SenderEmail" "your-email@gmail.com"
dotnet user-secrets set --project "Cloud-DMS/src/CleanArchCqrs.API" "EmailSettings:Password" "xxxxyyyyzzzzwwww"
```

---

### Cách 2: Khi deploy bằng Docker Container (Server thật)
Mở file `.env` (hoặc file biến môi trường trên server deploy) và điền vào các dòng tương ứng:

```env
# GOOGLE OAUTH 2.0
GOOGLE_CLIENT_ID=59488796276-xxxxx.apps.googleusercontent.com
GOOGLE_CLIENT_SECRET=GOCSPX-xxxxx

# GMAIL SYSTEM NOTIFICATION
EMAIL_SMTP_HOST=smtp.gmail.com
EMAIL_SMTP_PORT=587
EMAIL_SENDER=your-email@gmail.com
EMAIL_PASSWORD=xxxxyyyyzzzzwwww
EMAIL_FRONTEND_BASE_URL=https://your-domain.com:8443
```

---

## 4. Các bẫy lỗi thường gặp & Cách khắc phục

1. **Lỗi `redirect_uri_mismatch` khi bấm Đăng nhập Google:**
   - **Nguyên nhân:** URL gọi về không khớp 100% với URL bạn khai báo trong *Authorized redirect URIs*.
   - **Khắc phục:** Kiểm tra kỹ xem đã có đủ `https://localhost:8443/api/auth/google/callback` (có cả cổng `8443`, chữ `https` và đường dẫn `/api/auth/google/callback`).

2. **Lỗi `Access blocked: This app has not been verified` (Lỗi 403):**
   - **Nguyên nhân:** Dự án trên Google Cloud đang ở trạng thái *Testing* nhưng email người đăng nhập chưa được thêm vào mục *Test users*.
   - **Khắc phục:** Vào lại trang *OAuth consent screen* -> Mục *Test users* -> Thêm email đó vào danh sách.

3. **Lỗi gửi email `535-5.7.8 Username and Password not accepted`:**
   - **Nguyên nhân:** Nhập nhầm mật khẩu Gmail cá nhân thay vì Mật khẩu ứng dụng 16 ký tự, hoặc nhập thừa dấu cách.
   - **Khắc phục:** Xóa mật khẩu cũ trong cấu hình và dán lại chuỗi 16 ký tự viết liền không dấu cách.
