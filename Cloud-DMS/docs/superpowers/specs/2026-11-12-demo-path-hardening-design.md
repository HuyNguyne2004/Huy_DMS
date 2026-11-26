# Thiết kế: Gia cố chuỗi demo Cloud-DMS

Ngày: 2026-11-12
Trạng thái: chờ phê duyệt

## 1. Mục đích và lý do

Chủ sở hữu dự án sắp bảo vệ đồ án và sẽ demo Cloud-DMS trực tiếp trên máy chiếu.
Hệ thống **chưa từng được kiểm thử như một người dùng thật** — không có test end-to-end
nào tồn tại, và không ai đã đi hết chuỗi onboarding từ đầu đến cuối một lần nào.

Mục đích của công việc này không phải là tìm càng nhiều bug càng tốt. Mục đích là:
**chuỗi 7 bước sẽ demo phải chạy mượt từ đầu đến cuối, không vỡ giữa buổi bảo vệ.**

Lý do việc này cấp thiết hơn là nó nghe: khảo sát mã nguồn đã phát hiện vài cơ chế
**vỡ im lặng** — tính năng thất bại mà không có thông báo lỗi nào, nên người demo
không biết mình đã mất đường cho đến khi đứng trước hội đồng. Mục 5 liệt kê chúng.

Giai đoạn phá hoại chủ động (tìm bug, đẩy hệ thống vào trạng thái xấu) đã được chủ
dự án hoãn lại cho sau khi đường demo ổn định. **Không làm trong phạm vi này.**

## 2. Mục tiêu

1. Chạy được trọn chuỗi 7 bước demo trên database sạch, lặp lại được nhiều lần.
2. Phát hiện mọi chỗ làm chuỗi đó đứt, và xử lý theo thang rủi ro ở mục 8.
3. Có một script kiểm tra tiền đề chạy trước mỗi lần demo, báo rõ PASS/FAIL cho từng
   điều kiện sống còn (SMTP gửi được, ClamAV đã sẵn sàng, container healthy, v.v.).
4. Để lại hạ tầng test dùng lại được, để giai đoạn phá hoại sau này không phải dựng lại.

### Không phải mục tiêu

- Không tìm bug ngoài đường demo. Tính năng không nằm trong 7 bước thì không chạm.
- Không tái cấu trúc, không dọn mã, không sửa cảnh báo biên dịch.
- Không viết unit test cho logic nghiệp vụ.
- Không kiểm thử hiệu năng, tải, hay bảo mật.
- Không tự động hóa bước đăng nhập Google qua browser (xem mục 7 — Google chặn).

### Phản mục tiêu

Những điều khiến công việc này **thất bại dù chạy đúng kỹ thuật**:

- **Sửa code sản phẩm để test chạy được, làm hành vi thật đổi đi.** Nếu test cần hệ
  thống hành xử khác, test sai, không phải hệ thống sai. Ngoại lệ duy nhất: thêm
  `data-testid` (xem mục 9).
- **Một bộ test xanh nhưng chuỗi demo thật vẫn vỡ.** Test phải đi qua Kong ở cổng
  8443 như người dùng thật, không gọi tắt vào API nội bộ để cho nhanh.
- **Thêm workaround mới vào mã sản phẩm để che một lỗi.** Đã có tiền lệ: `Reset-AuthOutbox`
  ở `scripts/dev/start.ps1:414-436` xóa bản ghi mồ côi mỗi lần khởi động, che một lỗi
  gốc ở tầng ứng dụng suốt nhiều tháng. Không thêm kiểu đó nữa.

  Lưu ý phân biệt: *tránh một đường vỡ trên sân khấu và ghi nhận lại* **không phải**
  workaround — đó là lựa chọn chủ dự án đã chốt (mục 8). Workaround là viết thêm mã che
  triệu chứng rồi coi như đã xử lý. Khoảng trống được ghi rõ thì xử lý được sau; khoảng
  trống bị mã che thì không ai còn thấy.

- **Một khoảng trống bị bỏ quên thay vì được ghi lại.** Với lựa chọn ưu tiên an toàn,
  danh sách khoảng trống ở mục 10 tiêu chí 5 trở thành sản phẩm chính, không phải phụ lục.
- **Checklist tiền đề làm hỏng chính buổi demo.** Xem mục 5.6 — có một bẫy thật ở đây.

## 3. Bối cảnh hệ thống

Người thực thi cần những dữ kiện sau. Tất cả đã được xác minh bằng cách đọc mã nguồn
trên nhánh `main` ngày 2026-11-12, trừ chỗ ghi rõ là chưa xác minh.

### 3.1 Khởi động

`scripts\dev\start.ps1` lo toàn bộ. Yêu cầu Docker Desktop, .NET SDK 8+, npm,
Docker Compose >= 2.24.4 (vì dùng thẻ `!override`).

Điều kiện chạy lần đầu:
- `scripts\New-DevSecrets.ps1` sinh dev secrets vào `deploy\.local\dev\.env` (bắt buộc,
  `start.ps1` sẽ dừng nếu thiếu).
- User-secret `Dev:SysAdminPassword` cho tài khoản seed.
- User-secret `GoogleOidc:ClientId` và `GoogleOidc:ClientSecret` cho dự án
  `CloudDms.Auth.API` — bắt buộc, vì được đọc qua `Required(...)` ở
  `CloudDms.Auth.Infrastructure/DependencyInjection.cs:57`. Thiếu thì **Auth API không
  khởi động được**, không phải chỉ mất tính năng Google.
- Lần đầu tải model embedding ~470MB.

### 3.1b Trạng thái nhánh và workspace — đọc trước khi làm gì

Workspace **không** ở trạng thái sạch tại thời điểm viết tài liệu này. Đã xác minh
bằng `git` ngày 2026-11-12:

- **Backend** đang ở nhánh `fix/orphaned-outbox-message-503`, và nhánh này **không tách
  từ `main`** như bản thảo đầu của tài liệu này nói. Nó nằm trên `feat/search-read`,
  nên `git diff main..HEAD` ra **49 file**, không phải 6 file của bản sửa lỗi 503.
  Hai commit lệch so với `main`: `46e5af4` (merge appsettings) và `ccec49b` (add agents skill).
- **Working tree của backend còn xung đột merge chưa giải quyết** từ một lần thử merge
  `feat/delegated-authorization`: trạng thái `UU` trên `IApplicationDbContext.cs`,
  `ApplicationServiceExtensions.cs`, `AppDbContext.cs`, kèm nhiều file bị đánh dấu xóa
  (`DelegationAssignment`, `QuotaBudgetService`, và một số unit test). **Ở trạng thái
  này solution không build được.** Phải dọn trước khi bắt đầu.
- **Bản sửa lỗi 503 (mục 5.3) chưa được commit.** Các file đã sửa còn nằm ở working tree.
- **Frontend là repo riêng** (`Cloud-DMS-FE`, thư mục ngang hàng) và đang ở nhánh
  `thanh_authentication`, **không phải `main`**.

Hệ quả: mọi việc trong tài liệu này — dò lỗi, sửa gốc, thêm `data-testid`, viết test —
đều gắn với một cặp commit backend + frontend cụ thể. Chọn sai cặp thì test và bản sửa
được viết trên mã **không phải mã lên sân khấu**, đúng vào phản mục tiêu ở mục 2.
Cặp nhánh nào là "bản sẽ demo" cần chủ dự án quyết — xem mục 11.

### 3.2 Cổng và điểm vào

| Thành phần | Địa chỉ | Ghi chú |
|---|---|---|
| **Kong gateway** | `https://localhost:8443` | **Người dùng thật vào đây.** Test phải dùng cổng này. |
| Vite dev server | `http://localhost:3000` | Chỉ để dev, không phải đường người dùng |
| Auth API | `https://localhost:7443` | Chặn truy cập trực tiếp (yêu cầu client cert) |
| DMS API | `https://localhost:7444` | Chặn truy cập trực tiếp (yêu cầu client cert) |
| dms-mysql | `127.0.0.1:3307` | |
| auth-mysql | `127.0.0.1:3308` | DB `cloud_dms_auth` |
| app Redis | `127.0.0.1:6379` | container `clouddms-redis` |
| security Redis | xem `deploy/compose.dev.yml` | container `cloud-dms-dev-redis-1` |
| ClamAV | `127.0.0.1:3310` | |
| embedding | `127.0.0.1:8001` | |
| preview | `127.0.0.1:8002` | |
| Qdrant | `127.0.0.1:6333` | |

Hai compose project riêng: `cloud-dms-dev` (Kong, 2 MySQL, security Redis) và
`cloud-dms` (ClamAV, embedding, preview, Qdrant, app Redis).

Chứng chỉ là self-signed. Playwright phải bật `ignoreHTTPSErrors`.

### 3.3 Dữ liệu seed — hai database, hai seeder

Đây là chỗ dễ hiểu sai nhất, và bản thảo đầu của tài liệu này đã sai. Có **hai**
database với **hai** seeder độc lập, và chúng seed lượng dữ liệu rất khác nhau.

**Auth DB** (`cloud_dms_auth`, cổng 3308) — `AuthDevSeeder.cs`:
- Chỉ **một** identity: `sysadmin@local.com` (chuẩn hóa `SYSADMIN@LOCAL.COM`)
- Mật khẩu từ user-secret `Dev:SysAdminPassword`
- UserId cố định `a1b2c3d4-0000-0000-0000-000000000001`

**DMS DB** (`CloudDms`, cổng 3307) — `DbInitializer.cs`, chạy
`SeedTenantsAndUsersAsync` **khi và chỉ khi** `Database:SeedDemoData` là `true`:
- Một `StorageProvider` loại `Local` (`DbInitializer.cs:340-351`)
- Tenant mã **`ACME`** (`DbInitializer.cs:356-362`)
- Các department
- `QuotaAllocation` **100 GB** gắn vào provider mặc định (`DbInitializer.cs:451-464`)
- **4 tài khoản theo vai** (`DbInitializer.cs:475`)

**Trạng thái hiện tại: `appsettings.Development.json:14` có `"SeedDemoData": true`.**
Nghĩa là "database sạch" hiện **không** rỗng — nó đã có sẵn tenant ACME, một cây
department, một storage provider và 100 GB quota.

Hai hệ quả mà người thực thi phải xử lý:

1. **"Database sạch" có hai nghĩa.** Reset về trạng thái sau khi seed (có ACME), hay
   reset về rỗng hoàn toàn (tắt `SeedDemoData`)? Bước 2 của demo là *tạo tenant mới* —
   nếu ACME đã tồn tại thì màn hình danh sách tenant không rỗng, và demo trông khác đi.
2. **Nếu tắt `SeedDemoData` thì không có `StorageProvider` nào.** Nhánh `else` chỉ seed
   permission và role. Nhưng `QuotaAllocation` bắt buộc có `StorageProviderId`, nên
   bước 3 (cấp quota cho department) và bước 5 (upload) **không có provider để dùng**.

Hệ quả thứ hai cho thấy chuỗi 7 bước ở mục 4 **có thể thiếu một bước 0**: sysadmin tạo
storage provider và cấp quota cho tenant. Bảng 7 bước không có bước này, nhưng bước 3
lại giả định tenant đã có quota để chia. Cần chủ dự án xác nhận — xem mục 11.

### 3.4 API đăng nhập

Đã xác minh qua `scripts/Test-DevGateway.ps1`:

1. `GET {Kong}/api/auth/csrf` → JSON có `requestToken`
2. `POST {Kong}/api/auth/login` với header `X-CSRF-TOKEN` và `Origin`, body
   `{email, password}` → JSON có `accessToken`
3. `GET {Kong}/api/me` với `Authorization: Bearer {accessToken}` → có `roles`

### 3.5 Lời mời

Ba loại, theo `CloudDms.Auth.Domain/Entities/Invitation.cs`:
`TenantAdminInvitation` | `DepartmentAdminInvitation` | `EmployeeInvitation`.

Link kích hoạt được tạo **chỉ ở trong** `EmailService` (dòng 32, 105, 179 của
`CleanArchCqrs.Infrastructure/Services/EmailService.cs`):

```
{EmailSettings:FrontendBaseUrl}/accept-invitation?token={token}&email={email}
```

`FrontendBaseUrl` mặc định là `https://localhost:8443` — đúng, trỏ vào Kong.

**Token gốc không được lưu ở đâu cả.** Bảng `Invitation` chỉ có `TokenHash`. Nghĩa là
nếu email không tới được người nhận, token mất vĩnh viễn và không có cách phục hồi
từ database.

Chấp nhận lời mời: `AcceptInvitationCommand(string Token, string NewPassword)` qua
`CloudDms.Auth.API/Controllers/InvitationsController.cs`.

Lưu ý: email được gửi bởi **DMS API**, không phải Auth API — `EmailSettings` nằm trong
`CleanArchCqrs.API/appsettings.json`.

### 3.6 Google OAuth

Trong repo có **hai** bản triển khai. Người thực thi cần phân biệt, vì nhầm sẽ mất thời gian:

**Bản đang dùng** — `CloudDms.Auth.API`, khóa cấu hình `GoogleOidc:*`:
- `RedirectUri` = `https://localhost:8443/api/auth/google/callback`
- `FrontendCallback` = `https://localhost:8443/auth/google/callback`
- Frontend gọi `{BASE_URL}/auth/google/start?mode=...`
  (`Cloud-DMS-FE/src/features/auth/api/authApi.ts:16`)
- Dùng PKCE (S256), `state`, `nonce`, scope `openid email`
- `GoogleOidcClient.cs:13` bắt buộc `RedirectUri` phải là `https`
- Cấu hình nhất quán, tất cả trên 8443. **Không có lỗi cổng ở đây.**

**Bản cũ còn sót** — `CleanArchCqrs.API`, khóa `GoogleAuth:*`, `RedirectUri` trỏ
`http://localhost:5289` (hoặc `:5216` trong file Development). Frontend **không** gọi
tới. Vô hại, nhưng gây nhầm lẫn khi đọc. Không dọn trong phạm vi này.

### 3.7 Frontend

React 19 + Vite 8 + Tailwind 4, TypeScript. Script: `npm run dev` (cổng 3000),
`npm run lint` (chỉ `tsc --noEmit`).

**Không có hạ tầng test nào.** Không Playwright, không Cypress, không Vitest. Thư mục
`tests/` chỉ chứa script `.mjs` kiểm tra contract chạy bằng node thuần.

**Không có `data-testid` nào trong toàn bộ `src/`** (đã grep, 0 kết quả). Đây là ràng
buộc lớn với việc chọn selector — xem mục 9.

## 4. Chuỗi demo 7 bước

Chủ dự án đã xác nhận: **cả 7 bước đều cần, không bỏ bước nào.**

Điều quan trọng về chuỗi này là mỗi bước tiêu thụ trạng thái do bước trước tạo ra.
Nên nó phải được chạy **đúng một mạch, đúng thứ tự, trên database sạch** — vì đó chính
là điều sẽ xảy ra trên sân khấu. Kiểm 7 tính năng rời rạc không chứng minh được gì.

| # | Bước | Vai | Cần kiểm điều gì |
|---|---|---|---|
| 1 | Đăng nhập `sysadmin@local.com`, xem dashboard tổng | SystemAdmin | Đăng nhập được qua Kong; dashboard tải xong không lỗi console; `roles` chứa `SystemAdmin` |
| 2 | Tạo tenant (doanh nghiệp), mời tenant admin qua email | SystemAdmin | Tenant hiện trong danh sách; **email thật tới được inbox**; link trong email đúng dạng và bấm được |
| 3 | Tenant admin nhận lời mời, đặt mật khẩu, đăng nhập, tạo department, cấp quota cho department | TenantAdmin | Chấp nhận lời mời thành công; đăng nhập bằng mật khẩu vừa đặt; department hiện ra; quota ghi nhận đúng số |
| 4 | Gán department admin, dept admin đăng nhập, mời employee | TenantAdmin → DepartmentAdmin | Lời mời loại `DepartmentAdminInvitation` rồi `EmployeeInvitation` đều tới; phân quyền đúng vai |
| 5 | Employee đăng nhập, upload file, ClamAV quét, share cho đồng nghiệp | User | Upload xong; **trạng thái quét chuyển sang đã quét** (xem 5.2); người được share thấy file |
| 6 | Employee hết quota, gửi yêu cầu tăng, admin duyệt | User → admin | Yêu cầu hiện ở phía admin; duyệt xong quota tăng thật; employee upload được tiếp |
| 7 | Upload file lớn (có resume), tìm kiếm, offboarding | nhiều vai | Upload lớn chạy và resume được; tìm kiếm trả kết quả (cần embedding + Qdrant); offboarding chuyển giao đúng |

Bước 7 là bước rủi ro nhất: nó phụ thuộc nhiều dịch vụ ngoài (embedding, Qdrant,
ClamAV) và là phần ít được chạy nhất. Người thực thi nên làm bước 7 **trước** các
bước khác khi dò lỗi, dù khi demo nó chạy cuối.

## 5. Các kiểu vỡ im lặng đã phát hiện

Đây là phần quan trọng nhất của tài liệu. Mỗi mục dưới đây là một cách hệ thống
thất bại **mà không báo lỗi**, nên người demo sẽ không biết trước.

### 5.1 Email không được gửi, không có thông báo lỗi nào

`EmailService.cs:429-433`: nếu `EmailSettings:SenderEmail` rỗng, hoặc `Password` rỗng,
hoặc `Password` chứa chuỗi `"your-app-password"`, thì hàm ghi **một dòng log mức
Warning** rồi `return` — không gửi, không ném lỗi, phía gọi tin là đã gửi xong.

Trong `CleanArchCqrs.API/appsettings.json` cả `SenderEmail` và `Password` đang **rỗng**.
Chưa xác minh được chúng có trong user-secrets hay không (việc liệt kê user-secrets
bị từ chối quyền, đúng — chúng chứa thông tin bí mật).

Hậu quả nếu chưa cấu hình: bước 2 của demo trông như thành công, nhưng không ai nhận
được email, token mất vĩnh viễn, và **chuỗi demo đứng tại bước 3**.

Chủ dự án đã quyết định **dùng Gmail thật khi demo**. Nên điều kiện này trở thành
điều kiện sống còn, không phải tùy chọn: kiểm tra SMTP gửi được thật là hạng mục số
một của checklist tiền đề.

### 5.2 ClamAV cần 1-2 phút khởi động

`start.ps1:487` ghi rõ: *"ClamAV cần 1-2 phút sau khi bật mới quét được file upload."*
Container báo healthy trước khi nạp xong cơ sở dữ liệu virus.

Hậu quả: upload ở bước 5 trong vòng 2 phút đầu sau khi khởi động sẽ không quét được.
Chưa xác minh hệ thống xử lý ca này thế nào — có chặn upload, có để file ở trạng thái
chờ, hay có báo lỗi. **Người thực thi phải xác minh bằng cách chạy thật**, vì nếu nó
vỡ im lặng thì đây là cái bẫy số hai.

### 5.3 Bản ghi mồ côi trong OutboxMessages gây HTTP 503 vĩnh viễn

Đã sửa trên nhánh `fix/orphaned-outbox-message-503` (chưa merge vào `main`).

Nguyên nhân: `AuthRecoveryProjectionBuilder.BuildAsync()` ném
`SecurityUnavailableException` khi gặp bản ghi `IdentityProvisioned` có `UserId` không
còn trong bảng `Identities`. `AuthSecurityRecoveryWorker` bắt mọi exception và im lặng
(`AuthSecurityRecoveryWorker.cs:17`), nên trạng thái bảo mật trên Redis kẹt ở `closed`
và **mọi yêu cầu đăng nhập trả 503**, không có dấu hiệu gì ở giao diện.

Quan trọng cho người thực thi: `start.ps1:414-436` có hàm `Reset-AuthOutbox` xóa các
bản ghi mồ côi **mỗi lần khởi động**. Nghĩa là lỗi này bị che khi dùng `start.ps1`,
nhưng sẽ xuất hiện lại nếu bản ghi mồ côi sinh ra **trong lúc** demo (ví dụ sau khi
offboarding ở bước 7 xóa một identity).

Hệ quả cần kiểm: **bước 7 (offboarding) có sinh ra bản ghi mồ côi không?** Nếu có,
và nếu nhánh sửa chưa được merge, thì đăng nhập sẽ vỡ ngay sau bước offboarding —
đúng lúc cuối buổi demo. Đây là liên hệ nguy hiểm nhất tôi thấy, và nó chưa được
xác minh.

### 5.4 Redis AOF xung đột quyền làm connection reset

Chủ dự án báo đã gặp: container `cloud-dms-dev-redis-1` xung đột quyền ACL trong tệp
AOF cũ, gây connection reset. Chưa tìm được nguyên nhân trong mã nguồn — có thể thuộc
cấu hình volume trong `deploy/compose.dev.yml` hoặc `deploy/redis/redis.conf`.

Cần kiểm: khởi động lại nhiều lần với volume cũ còn nguyên có tái tạo được lỗi không.
Nếu có, checklist tiền đề phải phát hiện được, và cần biết liệu xóa volume có phải
cách xử lý duy nhất.

### 5.5 Google Cloud Console nằm ngoài repo

`https://localhost:8443/api/auth/google/callback` phải được khai báo trong Google
Cloud Console, mục Authorized redirect URIs của OAuth client. **Không thể xác minh
điều này từ trong mã nguồn.**

Nếu chưa khai báo, bước đăng nhập Google vỡ trên máy chiếu và không có cách sửa nhanh
— phải vào Google Cloud Console sửa rồi chờ lan truyền. Checklist tiền đề phải kiểm
bằng cách thật sự gọi `/api/auth/google/start` và xác nhận Google trả về trang đăng
nhập thay vì trang lỗi `redirect_uri_mismatch`.

### 5.6 Bẫy: chính checklist có thể làm vỡ demo

`scripts/Test-DevGateway.ps1` ca số 9 gửi **31 lần** `POST /api/auth/login` để kiểm
rate limit, và giới hạn là **30 request/phút**.

Nghĩa là: chạy script này ngay trước khi demo sẽ làm cạn bucket rate-limit, và
**đăng nhập trả 429 trong vòng một phút sau đó.** Script tự cảnh báo về thứ tự ca ở
dòng 270-272, nhưng không cảnh báo về hệ quả với việc demo.

Checklist tiền đề **không được** gồm ca kiểm rate limit, hoặc nếu có thì phải chạy
ở cuối kèm cảnh báo rõ ràng là phải chờ đủ 61 giây trước khi demo.

## 6. Checklist tiền đề

Một script chạy trước mỗi lần demo, in PASS/FAIL cho từng dòng, thoát mã khác 0 nếu
có FAIL. `scripts/Test-DevGateway.ps1` là nền tảng tốt để mở rộng — nó đã có khung
in bảng kết quả, xử lý chứng chỉ self-signed, và phân biệt lỗi TLS với lỗi HTTP.

Các hạng mục cần có, ưu tiên theo mức độ gây vỡ demo:

1. **SMTP gửi được thật** — không ở simulation mode. Cách kiểm đáng tin duy nhất là
   gửi một email thật tới địa chỉ của chủ dự án và xác nhận nó tới. Kiểm cấu hình
   không rỗng là điều kiện cần nhưng chưa đủ.
2. **Google `/api/auth/google/start` trả về trang đăng nhập Google**, không phải
   `redirect_uri_mismatch`.
3. **Đăng nhập sysadmin qua Kong thành công**, `roles` chứa `SystemAdmin`.
4. **Toàn bộ container healthy** — cả hai compose project.
5. **ClamAV đã qua thời gian khởi động** và quét được một file thử.
6. **embedding và Qdrant trả lời** — bước 7 cần.
7. **Không có bản ghi mồ côi trong `OutboxMessages`** (`UserId` không thuộc `Identities`).
8. **Trạng thái bảo mật trên Redis là `ready`**, không phải `closed`.

Không đưa ca kiểm rate limit vào — xem 5.6.

## 7. Ranh giới tự động và thủ công

Hai tầng, mục đích khác nhau. Đây là quyết định của tôi, chủ dự án không phản đối.

### Tầng 1 — Tổng duyệt demo (bán tự động)

Playwright mở browser **có giao diện** để chủ dự án xem được, chạy đúng 7 bước theo
thứ tự trên database sạch. Tại mỗi bước cần link mời, script **dừng lại** và chờ chủ
dự án lấy link từ Gmail thật rồi dán vào. Sau đó chạy tiếp tự động.

Đây mô phỏng chính xác những gì xảy ra trên sân khấu, kể cả độ trễ của Gmail — một
thông tin có giá trị riêng: nếu email mất 40 giây mới tới, người demo cần biết trước
để nói gì trong lúc chờ.

Bước đăng nhập Google cũng dừng lại để chủ dự án bấm tay bằng tài khoản thật.

### Tầng 2 — Bộ test tự động chạy lại được

Phần sau đăng nhập, không phụ thuộc email hay Google. Dùng API đăng nhập ở mục 3.4
để lấy session nhanh, rồi Playwright kiểm các luồng giao diện. Đây là phần sẽ được
dùng lại ở giai đoạn phá hoại sau này.

### Vì sao không tự động hóa đăng nhập Google

Google chủ động chặn browser tự động. Dù có credential thật, Playwright sẽ bị chặn
ở bước đăng nhập Google — đó là hành vi của Google, không phải lỗi của hệ thống này.
Chủ dự án đã xác nhận người dùng thật sẽ thường chọn Google vì tiện, nên đường này
quan trọng về mặt nghiệp vụ, nhưng nó phải được kiểm bằng tay.

## 8. Ràng buộc và quyết định đã chốt

### Chủ dự án quyết

- Cả 7 bước demo đều cần, không bỏ bước nào.
- Khi demo dùng **Gmail thật** để gửi lời mời. App password chưa có, chủ dự án sẽ tạo.
- Ưu tiên tuyệt đối là đường demo không vỡ. Giai đoạn phá hoại để sau.
- **Trên sân khấu chạy live cả 7 bước từ database sạch.** Không dựng sẵn một phần.
  Nghĩa là công cụ cần là "reset sạch", không cần snapshot/restore tới bước giữa. Và
  nghĩa là thời gian một lượt (mục 10 tiêu chí 4) là dữ kiện quyết định, không phải
  thông tin tham khảo — nếu nó dài hơn slot bảo vệ thì phải báo chủ dự án ngay.
- **Máy demo là chính máy dev này, hội trường có internet ổn định.** Nên không cần
  đường lùi cho trường hợp mất mạng, và tiền đề chạy lần đầu (mục 3.1) đã sẵn sàng.
- **Thang rủi ro khi tìm thấy lỗi: ưu tiên an toàn.** Không sửa sâu trước ngày bảo vệ.
  Cụ thể:

  | Loại lỗi | Xử lý |
  |---|---|
  | Sửa được ở tầng cấu hình, script, hoặc frontend, rủi ro thấp | Sửa |
  | Cần sửa trong tầng domain hoặc application của Auth/DMS | **Không sửa.** Điều chỉnh kịch bản để không đụng đường vỡ, ghi vào danh sách khoảng trống |
  | Không sửa được và không tránh được | Báo chủ dự án ngay, không tự quyết |

  Hệ quả trực tiếp: liên hệ ở mục 5.3 (offboarding → bản ghi mồ côi → 503) nếu có thật
  thì **không sửa** — thay vào đó đặt offboarding làm việc cuối cùng của buổi demo, sau
  khi mọi bước cần đăng nhập đã xong, để nếu nó làm vỡ đăng nhập thì không còn gì phía sau.

### Tôi quyết (chủ dự án bác được)

- **Playwright**, cài làm devDependency trong `Cloud-DMS-FE`. Lý do: repo đó chưa có
  hạ tầng test nào, và Playwright là lựa chọn mặc định hợp lý cho React + TypeScript.
- **Browser có giao diện** khi tổng duyệt, để chủ dự án xem được chuyện gì đang xảy ra.
- **Database sạch mỗi lượt tổng duyệt.** Chuỗi demo phụ thuộc thứ tự, nên chạy trên
  database đã bị can thiệp không chứng minh được gì.
- **Mở rộng `scripts/Test-DevGateway.ps1`** thay vì viết script kiểm tra tiền đề mới.
- **Chạy qua Kong ở 8443**, không gọi tắt vào API nội bộ, kể cả khi chậm hơn.

### Ràng buộc kỹ thuật

- Chứng chỉ self-signed: cần `ignoreHTTPSErrors` ở Playwright.
- Windows PowerShell 5.1 biến stderr của lệnh ngoài thành lỗi dừng script; dùng
  `$LASTEXITCODE` để kiểm kết quả. `start.ps1` đã có hàm `Invoke-Native` xử lý việc này.
- Rate limit 30 request/phút trên `/api/auth/login` — bộ test đăng nhập nhiều lần
  phải tính đến, hoặc dùng lại session thay vì đăng nhập lại.
- Không có `data-testid` nào trong frontend.

## 9. Phần để lại cho người thực thi

Những điều tôi không quyết, vì cần thấy hệ thống chạy thật mới quyết đúng:

**Chiến lược selector.** Frontend không có `data-testid`. Đề xuất: bắt đầu bằng
`getByRole` và `getByText` của Playwright, và **chỉ** thêm `data-testid` vào những
chỗ mơ hồ đến mức không chọn được bằng text/role. Mỗi `data-testid` thêm vào là một
lần chạm mã sản phẩm, nên phải tiết kiệm và ghi lại lý do. Giao diện bằng tiếng Việt
với nhiều nút tương tự nhau, nên dự kiến sẽ cần một số.

**Cách reset database sạch.** Chưa rõ cách nào vừa nhanh vừa đúng. Có thể
`docker compose down -v` cho project `cloud-dms-dev` rồi chạy lại `start.ps1` (sạch
nhất nhưng chậm, và phải tải lại gì không thì chưa biết), hoặc truncate có chọn lọc
rồi để seeder chạy lại. Người thực thi chọn sau khi đo thời gian cả hai cách — thời
gian một lượt tổng duyệt quyết định tổng duyệt được bao nhiêu lần trước buổi bảo vệ.

**Cách script dừng chờ Gmail.** Có thể dùng `page.pause()` của Playwright, hoặc đọc
stdin, hoặc một trang chờ. Chọn cách nào ít gây nhầm nhất khi chủ dự án đang xem.

**`NewPassword` ở bước chấp nhận lời mời có còn bắt buộc không.** Trên `main`,
`AcceptInvitationCommand(string Token, string NewPassword)` có `NewPassword` không
nullable. Nhưng có một commit `"fix: bo bat buoc NewPassword khi accept-invitation"`
trên nhánh `feature/request-storage-quota`. Người thực thi xác minh trạng thái trên
nhánh mình test, vì nó đổi các bước 3, 4, 5.

**Nhánh nào để test.** Đề xuất `main` đã merge `fix/orphaned-outbox-message-503`, vì
mục 5.3 cho thấy lỗi đó có thể vỡ ngay sau bước 7. Nhưng việc merge là quyết định của
chủ dự án, không phải của người thực thi.

**Thứ tự dò lỗi.** Đề xuất làm bước 7 trước (rủi ro cao nhất, phụ thuộc nhiều dịch vụ
ngoài nhất, ít được chạy nhất), rồi bước 2 (email — điểm vỡ im lặng nguy hiểm nhất),
rồi phần còn lại theo thứ tự.

## 10. Thế nào là xong

1. Chuỗi 7 bước chạy hết, hai lượt liên tiếp trên database sạch, không cần can thiệp
   ngoài các điểm dừng đã định trước cho Gmail và Google.
2. Script kiểm tra tiền đề in toàn PASS trên máy sẽ dùng để demo.
3. Mọi chỗ làm đứt chuỗi đều đã được xử lý theo thang rủi ro ở mục 8 — sửa nếu rủi ro
   thấp, tránh và ghi nhận nếu phải sửa sâu. Không có workaround mới nào được thêm vào
   mã sản phẩm.
4. Thời gian một lượt chuỗi demo được đo và ghi lại, gồm cả độ trễ của Gmail — để chủ
   dự án biết buổi demo sẽ mất bao lâu.
5. Danh sách những gì **chưa** kiểm được và vì sao, viết rõ ràng. Một khoảng trống đã
   biết thì xử lý được; một khoảng trống tưởng là đã kiểm thì không.

## 11. Những điều tôi tự quyết, và điều còn chờ

Một lượt kiểm tra tài liệu này bởi một người thực thi độc lập đã phát hiện 9 chỗ cần
làm rõ. Bốn câu đã được chủ dự án trả lời và ghi vào mục 8. Bốn câu dưới đây tôi tự
quyết, vì một người thực thi hợp lý cũng quyết được mà không đổi bản chất công việc —
nhưng chúng đều **rẻ để đổi**, nên nếu chủ dự án thấy sai thì nói.

**Giữ `SeedDemoData: true`, demo tạo tenant mới bên cạnh ACME.**
Lý do: tắt nó đi thì không còn `StorageProvider` nào, và bước 3, 5, 6 đều cần provider
để gắn `QuotaAllocation` (mục 3.3). Tắt nó sẽ buộc phải thêm một bước 0 mà chủ dự án
không yêu cầu. Hệ quả cần biết trước: **màn hình danh sách tenant sẽ có ACME và các
tài khoản demo khác hiện ra trên máy chiếu.** Nếu điều đó không chấp nhận được về mặt
trình bày thì phải thêm bước 0 và đây là quyết định sai.

**Tầng 2 chỉ làm phần hạ tầng, không phủ hết luồng.**
Cụ thể: cài Playwright, cấu hình, một helper đăng nhập qua API ở mục 3.4, và một hai
test mẫu để chứng minh hạ tầng chạy. Không viết bộ test phủ các luồng sau đăng nhập.
Lý do: chủ dự án đã chọn ưu tiên an toàn cho đường demo, nên thời gian nên dồn vào
tổng duyệt chuỗi 7 bước. Mục tiêu 4 ở mục 2 vẫn đạt — giai đoạn phá hoại sau này có
hạ tầng để dùng, không phải dựng lại.

**Lời mời dùng alias Gmail của một hộp thư duy nhất.**
Dạng `tên+tenantadmin@gmail.com`, `tên+deptadmin@gmail.com`, `tên+employee@gmail.com`.
Lý do: trên sân khấu chỉ cần mở một tab Gmail thay vì ba, và Gmail giao mọi alias
`+` về cùng inbox. Rủi ro đã biết: nếu hệ thống chuẩn hóa email mà loại bỏ phần `+`
thì ba địa chỉ sẽ đụng nhau — **người thực thi phải kiểm điều này trước**, vì nếu đụng
thì phải chuyển sang ba hộp thư riêng.

**Đăng nhập Google là phần trình bày thêm, không phải mắt xích của chuỗi.**
Lý do: bảng 7 bước ở mục 4 không có bước nào dùng Google, và mọi tài khoản được mời
đều đặt mật khẩu ở bước 3, 4, 5. Nên Google sẽ được demo như một cách đăng nhập thay
thế sau khi chuỗi đã xong, không chen vào giữa. Vẫn giữ nó ở hạng mục số 2 của
checklist tiền đề, vì nếu `redirect_uri` chưa khai báo thì phần trình bày đó vỡ.

### Còn chờ chủ dự án

**Ngày bảo vệ.** Đây là dữ kiện duy nhất tôi không suy ra được và nó chi phối gần như
mọi đánh đổi còn lại: còn bao nhiêu thời gian quyết định tổng duyệt được mấy lượt, chọn
cách reset database nhanh hay sạch, và dò được bao nhiêu bước trước khi phải dừng.

**Cặp nhánh backend + frontend nào là bản sẽ demo**, và ai dọn xung đột merge đang dở
ở mục 3.1b. Backend hiện không build được, nên đây là việc phải xử lý trước tiên.
