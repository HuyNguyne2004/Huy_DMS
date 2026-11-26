# Thiết kế ngắn: Test như người dùng thật bằng alias Gmail

Ngày: 2026-11-16
Trạng thái: chờ phê duyệt
Quan hệ: phụ lục thực thi cho `2026-11-12-demo-path-hardening-design.md` (mục 4, 6 và
quyết định "Lời mời dùng alias Gmail của một hộp thư duy nhất" ở mục 11).

## 1. Mục đích và lý do

Chủ dự án muốn tự đi hết hệ thống như một người dùng thật — nhận lời mời qua email,
bấm link, đặt mật khẩu, đăng nhập, rồi dùng tính năng theo từng vai — nhưng **đã hết
địa chỉ email thật** để tạo thêm tài khoản test.

Lý do đây là chặn thật, không phải bất tiện: tài khoản trong Cloud-DMS **chỉ dùng được
sau khi chấp nhận lời mời qua email**. Không có đường tắt nào còn hiệu lực:

- `CleanArchCqrs.API/Controllers/AuthController.cs:46` (`POST /api/auth/login`) là
  endpoint dev cũ, **frontend không còn gọi**. Form đăng nhập thật đi qua
  `src/api/authClient.ts` → `CloudDms.Auth.API`, xác thực `AuthIdentity.PasswordHash`.
- `CloudDms.Auth.API/Controllers/InternalIdentitiesController.cs` có
  `internal/identities/reset-password`, nhưng khóa sau policy chứng chỉ dịch vụ (mTLS),
  không gọi tay được.
- `tests/CloudDms.SecurityTests/Seed-TestUsers.sql` chỉ ghi `Users.PasswordHash` ở DB
  DMS — không tạo `AuthIdentity`, nên không đăng nhập được sau khi port SSO.

Nên email là cửa duy nhất, và cách mở cửa đó quyết định được hay không được test.

## 2. Mục tiêu

1. Tạo được tài khoản dùng thật cho cả bốn vai (SystemAdmin, TenantAdmin,
   DepartmentAdmin, Nhân viên) mà **không cần thêm một địa chỉ email mới nào**.
2. Hành trình nhận lời mời được test **thật**: mail thật qua SMTP thật, link thật
   trong hộp thư thật, bấm vào và đặt mật khẩu.
3. Đăng nhập lại được bằng các tài khoản đó để test tính năng theo vai, nhiều vai
   cùng lúc.

### Không phải mục tiêu

- Không test vòng đời token lời mời (hết hạn, dùng lại, thu hồi) — chủ dự án đã hoãn.
- Không sửa mã sản phẩm. Cách này chạy trên mã hiện trạng.
- Không dựng hạ tầng mail cục bộ (Mailpit) trong phạm vi này.
- Không test đăng nhập Google cho các tài khoản alias — xem mục 5.

### Phản mục tiêu

- **Sửa mã sản phẩm để test chạy được.** Nếu phải sửa thì cách test sai, không phải
  hệ thống sai. Đây cũng là phản mục tiêu của thiết kế 2026-11-12.
- **Một quy trình chỉ chạy được một lần.** Phải lặp lại được sau mỗi lần reset DB,
  vì chủ dự án sẽ chạy nhiều lượt trước khi bảo vệ.

## 3. Ràng buộc

- Chỉ có **một** hộp thư Gmail dùng được, và **một** tài khoản Google thật để đăng nhập SSO.
- `EmailSettings:SenderEmail` và `EmailSettings:Password` đã có trong user-secrets của
  `cloud-dms-api`. SMTP là Gmail thật, cần App Password còn hiệu lực.
- Link kích hoạt trỏ tới `EmailSettings:FrontendBaseUrl` (`https://localhost:8443`),
  nên mail phải được mở trên chính máy chạy hệ thống.
- `EmailService.cs:429` **im lặng bỏ qua việc gửi** nếu cấu hình rỗng — chỉ ghi log
  `Email simulation mode`. Đây là kiểu vỡ im lặng số 5.1 của thiết kế 2026-11-12.

## 4. Các cách đã xét

| Cách | Nội dung | Vì sao không chọn |
|---|---|---|
| A. Mailpit trong Docker | Thêm service `axllent/mailpit`, trỏ SMTP về nó, xem mail ở `localhost:8025` | Phải sửa `EmailService.SendEmailInternalAsync` (dòng 446 hardcode `SecureSocketOptions.StartTls` và luôn gọi `AuthenticateAsync`). Chủ dự án không muốn chạm mã backend giai đoạn này. Vẫn là hướng tốt cho về sau. |
| C. Ghi mail ra file | Thêm một `IEmailService` chỉ bật ở Development, xuất `.html` ra đĩa | Phải viết và đăng ký class mới (nhiều mã hơn A), không có cảm giác hộp thư thật, và ghi link kích hoạt ra đĩa làm mềm quyết định BUG-29 (không để token lọt ra log). |

**Đã chọn: B — alias dấu cộng của Gmail.** Lý do: không sửa một dòng mã nào, mà hành
trình vẫn thật 100% kể cả SMTP, và dùng được ngay. Nó cũng là cách thiết kế 2026-11-12
đã chốt cho buổi demo, nên test và demo đi cùng một đường.

## 5. Những gì đã xác minh trong mã nguồn

Kiểm ngày 2026-11-16, đây là phần đóng rủi ro mở của thiết kế 2026-11-12 mục 11:

- `CloudDms.Auth.Application/Common/Models/EmailNormalizer.cs`: `Normalize` =
  `Trim().ToUpperInvariant()`. **Không cắt `+tag`.** Ba alias không đụng nhau.
- `Migrations/20261007171014_InitialAuthIdentity.cs:22`: `NormalizedEmail` dùng
  collation `utf8mb4_bin` — phân biệt chữ hoa thường, khớp với việc chuẩn hóa về hoa.
- `Features/Login/LoginCommandHandler.cs:17`: tra cứu `NormalizedEmail == email`, nên
  đăng nhập bằng alias + mật khẩu tự đặt là được.
- `Features/Invitations/AcceptInvitationCommandHandler.cs` nhận `(Token, NewPassword)`
  và trả `SessionTokens`; `AcceptInvitationPage.tsx:126` dùng kết quả đó để vào app
  ngay. **Bấm link xong là đã đăng nhập**, không cần bước đăng nhập riêng.
- Validator chỉ dùng FluentValidation `.EmailAddress()` (`CreateEmployeeCommandValidator.cs:14`,
  `CreateDepartmentAdminCommandValidator.cs:14`, `CreateUserCommandValidator.cs:11`).
  **Không có** ràng buộc email theo domain của tenant. Alias `@gmail.com` được nhận.
- `GoogleAuth:AllowedDomains` (`gmail.com`, `fpt.edu.vn`) chỉ áp cho đăng nhập Google,
  không áp cho lời mời.

**Giới hạn đã biết:** `Features/Google/CompleteGoogleLoginCommandHandler.cs:68` đòi
`identity.NormalizedEmail` khớp đúng email Google trả về. Google trả địa chỉ gốc, nên
**nút đăng nhập Google luôn fail với tài khoản alias**, kể cả nhánh liên kết Google ở
`AcceptInvitationPage.tsx:342`. Cách xử lý: để dành tài khoản Google thật duy nhất cho
**một** user (đề xuất: nhân viên ở bước 5) và chỉ test SSO trên user đó. Khớp với
quyết định của thiết kế 2026-11-12: Google là phần trình bày thêm, không phải mắt xích.

## 6. Ánh xạ địa chỉ

Gọi hộp thư thật là `<ban>@gmail.com`. Mỗi lượt test mang một số vòng `N` để mail của
lượt cũ không lẫn vào lượt mới (quan trọng: link cũ đã vô hiệu, bấm nhầm sẽ mất thời
gian dò một lỗi không tồn tại).

| Vai | Địa chỉ | Sinh ra từ |
|---|---|---|
| SystemAdmin | `kayt***@gmail.com` (xem cảnh báo dưới) | `AuthDevSeeder` đã seed, mật khẩu ở user-secret `Dev:SysAdminPassword`. Không cần mail. |
| TenantAdmin | `<ban>+taN@gmail.com` | SystemAdmin mời ở bước 2 |
| DepartmentAdmin | `<ban>+daN@gmail.com` | TenantAdmin gán ở bước 4 |
| Nhân viên 1 | `<ban>+nvN1@gmail.com` | DepartmentAdmin mời ở bước 4 |
| Nhân viên 2 | `<ban>+nvN2@gmail.com` | cần cho bước 5 (chia sẻ cho đồng nghiệp) |
| Nhân viên SSO | tài khoản Google thật | chỉ để test nút đăng nhập Google |

**Cảnh báo về tài khoản SystemAdmin.** `AuthDevSeeder` idempotent theo `UserId` cố định
`a1b2c3d4-0000-0000-0000-000000000001`, không theo email. Trong DB hiện tại, hàng mang
UserId đó có email `kayt***@gmail.com` chứ **không phải** `sysadmin@local.com` — nên
seeder sẽ không bao giờ tạo `sysadmin@local.com` nữa trừ khi xóa hàng đó. Tài khoản
`admin@clouddms.com` trong `Seed-TestUsers.sql` **không đăng nhập được** vì script đó chỉ
INSERT vào `Tenants`, `Departments`, `Roles`, `Users`, `UserRoles` — không tạo `Identities`.

**Alias đã dùng rồi, không tái sử dụng:** `+tp`, `+nv`, `+e2e120745`, `+e2e120724`.
Riêng `+nv` đang là lời mời chưa chấp nhận, mời lại đúng alias đó sẽ đụng.

Tìm mail trong Gmail bằng `to:<ban>+taN` — chính xác hơn tìm theo tiêu đề.

Giữ nhiều vai cùng lúc: mỗi vai một profile browser riêng (thường / ẩn danh / profile
thứ ba). Session nằm trong cookie, nên mỗi profile là một người dùng độc lập.

## 6b. Kết quả kiểm chứng ngày 2026-11-16

Chạy thật trên nhánh `fix/security-recovery-outbox-reset`, commit `7276059`:

| Hạng mục | Kết quả | Bằng chứng |
|---|---|---|
| Backend biên dịch | ĐẠT | `dotnet msbuild <csproj> -t:CoreCompile` trên 4 project chính đều exit 0, chỉ có warning (CS9113, CS0618). `dotnet build` cả solution fail nhưng toàn bộ 12 lỗi là MSB3021/MSB3027 khóa file do API đang chạy, không có lỗi CS nào. |
| App Password Gmail | ĐẠT | Phiên SMTP thật tới `smtp.gmail.com:587`, STARTTLS (TLS 1.3), `AUTH → 235 2.7.0 Accepted`. |
| Gmail nhận alias `+` | ĐẠT | `RCPT TO:<...+cdmscheck@gmail.com> → 250 2.1.5 OK`. Phiên dừng trước `DATA`, không thư nào được gửi. |
| Môi trường sẵn sàng | ĐẠT | `scripts/dev/Test-DevReady.ps1` xanh toàn bộ: 4 container, migration DMS 40/40 và Auth 8/8, mTLS khớp vân tay, Auth 7443 / DMS 7444 / FE 3000 / Kong 8443, `security:meta = ready`. |
| Outbox không tồn đọng | ĐẠT | `OutboxMessages`: 154 bản ghi, **0** bản chưa publish. |
| Alias đi hết hành trình | ĐẠT (thực nghiệm) | Trong `Identities` đã có `ANH***+TP@GMAIL.COM` với `Ready=1`, có `PasswordHash`, `InvitationAcceptedAt` và `CredentialVerifiedAt` đều khác NULL — tức một tài khoản alias **đã từng** nhận lời mời, đặt mật khẩu và đăng nhập thành công. Alias giữ nguyên dấu `+`, lưu hoa ở Auth và thường ở DMS. |

**Chưa kiểm chứng:** chưa gửi một email nào qua chính `EmailService` của ứng dụng trong
lần kiểm này. Đã chứng minh tầng SMTP (thông tin đăng nhập + Gmail nhận alias) và chứng
minh hành trình alias từng chạy xong, nhưng đường gửi của ứng dụng hôm nay chưa chạy lại.
Việc gửi thật vẫn là hạng mục số 1 của checklist tiền đề.

**Bất thường nhỏ, không chặn:** Auth có 13 `Identities` còn DMS có 16 `Users`; riêng
`KAY***+E2E120724@GMAIL.COM` có ở Auth nhưng không có user tương ứng ở DMS — rác còn lại
từ một lượt E2E. Ngược chiều với loại mồ côi nguy hiểm ở mục 5.3 của thiết kế 2026-11-12.

## 7. Phần để lại cho người thực thi

- **Gửi thật một email** qua ứng dụng và xác nhận nó tới, trước khi bắt đầu chuỗi. Đây là
  hạng mục duy nhất của checklist tiền đề còn chưa đóng.
- **Thứ tự dò lỗi.** Khi dò, chạy bước 7 trước (nhiều phụ thuộc ngoài nhất), rồi bước 2
  (email — điểm vỡ im lặng nguy hiểm nhất), đúng như thiết kế 2026-11-12 mục 9.
- **Ghi lại độ trễ Gmail** của từng lượt. Nếu mail mất 40 giây mới tới thì người demo
  cần biết trước.
- **Chọn N cho lượt đầu** và ghi vào đâu đó, vì sau vài lượt sẽ không nhớ đang ở vòng nào.

## 8. Thế nào là xong

1. Bốn vai đều có tài khoản đăng nhập được, không dùng thêm địa chỉ email mới nào.
2. Ít nhất một lời mời đã được nhận qua hộp thư thật, bấm link thật, đặt mật khẩu thật.
3. Đăng nhập lại được bằng alias + mật khẩu vừa đặt, ở một profile browser riêng.
4. Mọi chỗ làm đứt chuỗi được ghi lại, không bị sửa lén bằng workaround trong mã sản phẩm.
