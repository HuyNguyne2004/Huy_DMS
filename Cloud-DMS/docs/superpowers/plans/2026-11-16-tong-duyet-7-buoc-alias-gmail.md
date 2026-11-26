# Kế hoạch tổng duyệt 7 bước bằng alias Gmail

> **Người thực thi là người, không phải agent.** Chủ dự án tự bấm qua giao diện. Mỗi bước
> có: hành động → kết quả mong đợi → lệnh kiểm chứng → bẫy đã biết. Dùng ô `- [ ]` để đánh dấu.

**Mục tiêu:** Đi trọn chuỗi 7 bước demo như một người dùng thật, tạo đủ tài khoản cho 4 vai
bằng alias Gmail của một hộp thư duy nhất, và ghi lại mọi chỗ đứt gãy.

**Cách tiếp cận:** Vào hệ thống qua Kong ở `https://localhost:8443` đúng như người dùng
thật. Mỗi vai một profile trình duyệt riêng. Sau mỗi bước, chạy một script chỉ-đọc in ra
trạng thái thật trong hai database, để phát hiện kiểu vỡ im lặng thay vì tin vào giao diện.

**Môi trường:** .NET 8 (SDK 9.0.309), MySQL 8 ×2, Redis, Kong, Qdrant, ClamAV, embedding
service, Vite dev server. Nhánh `fix/security-recovery-outbox-reset`, commit `7276059`.

**Thiết kế:** [`docs/superpowers/specs/2026-11-16-test-nguoi-dung-that-alias-gmail-design.md`](../specs/2026-11-16-test-nguoi-dung-that-alias-gmail-design.md)
và [`docs/superpowers/specs/2026-11-12-demo-path-hardening-design.md`](../specs/2026-11-12-demo-path-hardening-design.md)

## Ràng buộc toàn cục

Áp cho mọi nhiệm vụ bên dưới.

- **Điểm vào luôn là `https://localhost:8443`**, không phải `http://localhost:3000`. Cổng
  3000 là Vite dev server, đi thẳng vào frontend và **bỏ qua Kong** — test ở đó không
  chứng minh được gì cho buổi demo. Kong dùng chứng chỉ tự ký nên trình duyệt sẽ cảnh báo:
  bấm *Nâng cao* → *Tiếp tục truy cập*.
- **Vòng test hiện tại là `r1`.** Alias dùng dạng `<hộp-thư>+r1ta@gmail.com`,
  `+r1da@`, `+r1nv1@`, `+r1nv2@`. Vòng sau đổi sang `r2`, không bao giờ dùng lại alias cũ.
- **Alias đã bị chiếm, tuyệt đối không dùng:** `+tp`, `+nv`, `+e2e120745`, `+e2e120724`.
- **Mọi lời mời sống 48 giờ** (`TimeSpan.FromHours(48)`, thống nhất ở tất cả call site của
  `IInvitationIssuer.IssueAsync`). Chạy hết chuỗi trong một buổi thì không chạm tới giới hạn này.
- **Mỗi vai một profile trình duyệt riêng** (cửa sổ thường, ẩn danh, profile thứ ba).
  Phiên nằm trong cookie trên cùng một origin, nên hai vai trong cùng profile sẽ đá nhau.
- **Không sửa mã sản phẩm** trong suốt lượt chạy. Gặp lỗi thì ghi vào nhật ký, không vá.
- **Không build lại backend khi API đang chạy.** Tiến trình `CleanArchCqrs.API` và
  `CloudDms.Auth.API` giữ khóa DLL; `dotnet build` sẽ fail với MSB3021/MSB3027. Muốn build
  thì tắt hai tiến trình đó trước.
- **Tài khoản SystemAdmin là `kayt***@gmail.com`**, mật khẩu ở user-secret
  `Dev:SysAdminPassword` của project `cloud-dms-auth`. Không phải `sysadmin@local.com`, và
  không phải `admin@clouddms.com` (tài khoản này không có `AuthIdentity` nên không đăng nhập được).

## Trọng tâm soát lỗi

Năm tình huống mà chuỗi 7 bước không chạm tới nhưng sẽ cắn người dùng thật. Mỗi dòng đã
được gắn vào nhiệm vụ sở hữu nó.

1. **Mail rơi vào Spam.** Thư tự gửi cho chính mình qua SMTP ngoài rất dễ bị đánh dấu. Kiểm
   ở Nhiệm vụ 2 bằng cách tìm trong *Tất cả thư* chứ không chỉ Hộp thư đến.
2. **Mời lại alias đang có lời mời treo.** `+r1ta` nếu đã tồn tại sẽ đụng ràng buộc email
   duy nhất. Kiểm ở Nhiệm vụ 0 bước 4, trước khi mời bất cứ ai.
3. **Upload khi ClamAV chưa ấm.** Container cần 1–2 phút sau khởi động; upload sớm làm
   trạng thái quét kẹt mà không có lỗi. Kiểm ở Nhiệm vụ 5.
4. **Bản ghi outbox chưa publish tích lại giữa chừng.** Đây là nguyên nhân gốc của HTTP 503
   ở mục 5.3 thiết kế 2026-11-12. Kiểm sau *mỗi* nhiệm vụ bằng `Show-TestState.ps1`.
5. **Nhiều phiên cùng lúc.** Ba vai mở song song, và cùng một tài khoản mở ở hai profile —
   `SessionGeneration` tăng có thể đá phiên cũ ra mà không báo gì. Kiểm ở Nhiệm vụ 4 bước 3.

---

## Nhiệm vụ 0: Dựng công cụ quan sát và chốt tiền đề

**Liên quan:**
- Tạo: `scripts/dev/Show-TestState.ps1` (chỉ đọc)
- Dùng: `scripts/dev/Test-DevReady.ps1`, `deploy/.local/dev/.env`

**Tạo ra cho bước sau:** lệnh `.\scripts\dev\Show-TestState.ps1` in ra, cho một alias:
trạng thái `Users` phía DMS, trạng thái `Identities` phía Auth (có mật khẩu chưa, đã chấp
nhận lời mời chưa, đã đăng nhập chưa), và số bản ghi `OutboxMessages` chưa publish.

- [ ] **Bước 1: Chạy chẩn đoán môi trường**

```powershell
.\scripts\dev\Test-DevReady.ps1
```

Đạt khi: mọi dòng là `OK`, kết thúc bằng *"Mọi kiểm tra đều đạt"*. Có dòng `LỖI` thì dừng
lại, chữa theo gợi ý của chính script, rồi chạy lại.

- [ ] **Bước 2: Tạo `scripts/dev/Show-TestState.ps1`**

Nhận tham số `-Alias <chuỗi>` (ví dụ `r1ta`), đọc mật khẩu MySQL từ `deploy\.local\dev\.env`
(`DMS_MYSQL_ROOT_PASSWORD`, `AUTH_MYSQL_ROOT_PASSWORD`), rồi `docker exec` vào
`cloud-dms-dev-dms-mysql-1` (database `cloud_dms`) và `cloud-dms-dev-auth-mysql-1`
(database `cloud_dms_auth`). Không sửa dữ liệu, không khởi động dịch vụ.

In ba khối:
- `Users` khớp `%+<Alias>@%`: `Email`, `IsActive`, `ProvisioningState`, vai trò từ `UserRoles`
- `Identities` khớp `%+<Alias>@%`: `IsActive`, `Ready`, có `PasswordHash`, có
  `InvitationAcceptedAt`, có `CredentialVerifiedAt`
- Tồn đọng: `SELECT COUNT(*) FROM OutboxMessages WHERE PublishedAt IS NULL`

- [ ] **Bước 3: Chạy thử trên alias đã hoàn tất để biết "đạt" trông thế nào**

```powershell
.\scripts\dev\Show-TestState.ps1 -Alias tp
```

Đạt khi: khối `Identities` hiện `Ready=1`, có mật khẩu, đã chấp nhận, đã đăng nhập — đây
là tài khoản alias đã đi hết hành trình, dùng làm mẫu đối chiếu.

- [ ] **Bước 4: Xác nhận alias vòng `r1` còn trống**

```powershell
foreach ($a in 'r1ta','r1da','r1nv1','r1nv2') { .\scripts\dev\Show-TestState.ps1 -Alias $a }
```

Đạt khi: cả bốn đều **không có bản ghi nào**. Có bản ghi thì đổi sang vòng `r2`.

- [ ] **Bước 5: Mở nhật ký lượt chạy**

Tạo `docs/test-runs/2026-11-16-r1.md`, ghi: giờ bắt đầu, vòng `r1`, hộp thư dùng, commit
`7276059`. Mỗi bước sau ghi thêm một dòng: kết quả, độ trễ mail, lỗi gặp phải.

---

## Nhiệm vụ 1: Đăng nhập SystemAdmin

**Màn hình:** `LoginPage` → `SystemAdminPortal`, nav *Trung tâm điều khiển* / *Dashboard*
([`Sidebar.tsx:96-103`](../../../../Cloud-DMS-FE/src/layouts/Sidebar.tsx))

**Cần từ bước trước:** môi trường đã `OK` ở Nhiệm vụ 0.
**Tạo ra cho bước sau:** phiên SystemAdmin đang mở ở profile trình duyệt số 1.

- [ ] **Bước 1: Lấy mật khẩu SystemAdmin**

```powershell
dotnet user-secrets list --project src\CloudDms.Auth.API | Select-String 'Dev:SysAdminPassword'
```

- [ ] **Bước 2: Mở `https://localhost:8443` ở profile 1, qua cảnh báo chứng chỉ, đăng nhập**

Email `kayt***@gmail.com` (địa chỉ đầy đủ xem ở Nhiệm vụ 0 bước 3), mật khẩu vừa lấy.
Dùng **form email + mật khẩu**, không dùng nút Google.

Đạt khi: vào được, sidebar hiện *Tenants*, *Duyệt Quota*, *Storage Providers*, *Audit Logs*.
Sidebar chỉ hiện các mục này khi vai là `SystemAdmin`.

- [ ] **Bước 3: Kiểm chứng tồn đọng chưa phát sinh**

```powershell
.\scripts\dev\Show-TestState.ps1 -Alias r1ta
```

Đạt khi: `OutboxMessages` chưa publish = **0**.

**Bẫy:** báo lỗi *"Hệ thống xác thực chưa sẵn sàng"* (HTTP 503) có bốn nguyên nhân khác
nhau và hiện cùng một câu. Gặp thì chạy `Test-DevReady.ps1`, đừng đoán.

---

## Nhiệm vụ 2: Tạo tenant và mời TenantAdmin — mắt xích email

Đây là bước nguy hiểm nhất của cả chuỗi: nếu mail không tới, token mất vĩnh viễn và không
có cách phục hồi ngoài việc gửi lại lời mời.

**Màn hình:** nav *Tenants* → `TenantManagementView` → `CreateTenantModal` →
`AssignTenantAdminModal`

**Cần từ bước trước:** phiên SystemAdmin ở profile 1.
**Tạo ra cho bước sau:** một tenant, và lời mời `TenantAdminInvitation` gửi tới `+r1ta`.

- [ ] **Bước 1: Chuyển log DMS API ra file (làm một lần, dùng cho cả 7 bước)**

Console trôi quá nhanh để bắt được dòng quyết định. Tắt tiến trình đang giữ cổng 7444 rồi
khởi động lại DMS API với output vào `%TEMP%\cloud-dms-dms-api.log`. Phải tắt **theo tiến
trình giữ cổng**, không theo tiêu đề cửa sổ: đóng cửa sổ PowerShell không giết `dotnet run`
và tiến trình API con, chúng thành mồ côi và vẫn giữ cổng, làm bản mới chết với
`Failed to bind to address https://0.0.0.0:7444: address already in use`.

Đạt khi: log có `Now listening on: https://0.0.0.0:7444`.

- [ ] **Bước 2: Tạo tenant VÀ mời TenantAdmin — một form duy nhất**

Nav *Tenants* → tạo tenant mới. `CreateTenantModal` chứa cả thông tin tenant lẫn thông tin
TenantAdmin trong cùng một form, gửi một payload
`{ tenantName, email, firstName, lastName, storageProviderId?, storageQuotaBytes? }` tới
`CreateUserCommandHandler` — và chính handler đó phát lời mời `TenantAdminInvitation`.
Không có hai bước tách rời.

Bắt buộc: tên tenant, email, họ, tên. Điền:
- Tên tenant: `Acme R1`
- Email: `<hộp-thư>+r1ta@gmail.com`
- Storage provider: **`Storage 2`** — provider duy nhất đang `IsActive=1`; các provider
  `Nghiem Thu ...` đều đã tắt. Không chọn provider thì `storageQuotaBytes` không được gửi,
  tenant ra đời **không có dung lượng**, và Nhiệm vụ 5–6 sẽ bị chặn.
- Hạn mức Quota: **1 GB**. Cố ý nhỏ, để Nhiệm vụ 6 (đẩy nhân viên chạm trần quota) chỉ cần
  vài file chứ không phải upload hàng GB. Provider còn 433 TB nên con số này không bị từ chối.

**Ghi lại giờ bấm nút** — cần cho số đo độ trễ mail.

- [ ] **Bước 3: Đọc tín hiệu email từ log, không nhìn console**

```powershell
Select-String -Path "$env:TEMP\cloud-dms-dms-api.log" -Pattern 'successfully sent|simulation mode|Failed to deliver'
```

| Thấy gì | Nghĩa |
|---|---|
| `Email successfully sent via SMTP to ...` | Đã gửi thật, đi tiếp |
| `Email simulation mode: ...` | **Không gửi gì**, token mất vĩnh viễn — dừng lại |
| `Failed to deliver email via SMTP ...` | Có thử gửi nhưng lỗi — dừng lại |
| Không dòng nào | Lệnh mời chưa chạm tới `EmailService` — dừng lại |

Lưu ý: `[TENANT ADMIN INVITATION] Invitation prepared` **không** đủ — nó chỉ nghĩa là đã
chuẩn bị, chưa phải đã gửi.

**Tín hiệu trên giao diện không dùng được ở bước này.** Lời mời TenantAdmin không trả về cờ
email nào. Lời mời nhân viên (Nhiệm vụ 4) thì có cờ thật `ActivationEmailSent`; còn
`IsInvitationEmailSent` của lời mời trưởng phòng chỉ nghĩa là token đã cấp, không phải thư
đã gửi — xem `AssignVacantDepartmentLeadCommandHandler.cs:461`.

- [ ] **Bước 4: Xác minh phía database trước khi đi tìm mail**

```powershell
.\scripts\dev\Show-TestState.ps1 -Alias r1ta
```

Đạt khi: `Users` có một dòng; `Identities` có một dòng với `PasswordHash` rỗng và
`InvitationAcceptedAt` rỗng — đúng trạng thái "đã mời, chưa nhận"; tồn đọng outbox = 0.

- [ ] **Bước 5: Tìm thư, ghi độ trễ**

Trong Gmail tìm `to:<hộp-thư>+r1ta`. Nếu Hộp thư đến không có, tìm trong **Tất cả thư** và
**Spam** — thư tự gửi cho mình rất hay bị lọc. Ghi số giây từ lúc bấm nút tới lúc thư tới.

Đạt khi: thư có tiêu đề `[Cloud-DMS] Lời mời làm Quản trị viên (Tenant Admin) ...`, và liên
kết trong thư trỏ tới `https://localhost:8443/accept-invitation?token=...&email=...`.

**Bẫy:** trong hộp thư còn thư của các vòng cũ. Luôn lọc theo `to:` của alias vòng hiện tại,
đừng bấm thư trên cùng.

---

## Nhiệm vụ 3: TenantAdmin nhận lời mời, tạo phòng ban, cấp quota

**Màn hình:** `AcceptInvitationPage` → `TenantPortal`, nav *Phòng ban & Nhân viên*
(`TenantDepartmentsView`) và `AllocateDepartmentQuotaModal`

**Cần từ bước trước:** liên kết kích hoạt trong thư `+r1ta`.
**Tạo ra cho bước sau:** tài khoản TenantAdmin dùng được, một phòng ban có quota.

- [ ] **Bước 1: Mở liên kết ở profile trình duyệt số 2**

Mở profile 2 (ẩn danh), dán liên kết từ thư.

Đạt khi: trang hiện form đặt mật khẩu, email hiển thị đúng là `+r1ta`.

- [ ] **Bước 2: Đặt mật khẩu và ghi lại**

Mật khẩu phải có chữ hoa, chữ thường, chữ số và ký tự đặc biệt. Ghi vào nhật ký lượt chạy.

Đạt khi: **vào thẳng ứng dụng, không phải đăng nhập lại** — `invitations/accept` trả về
phiên luôn. Sidebar hiện *Tenant Overview*, *Phòng ban & Nhân viên*, *Cài đặt Tenant*.

- [ ] **Bước 3: Kiểm chứng tài khoản đã thật sự hoàn tất**

```powershell
.\scripts\dev\Show-TestState.ps1 -Alias r1ta
```

Đạt khi: `Identities` hiện `Ready=1`, có mật khẩu, đã chấp nhận, **và đã đăng nhập** — cùng
hình dạng với alias mẫu `tp` ở Nhiệm vụ 0.

- [ ] **Bước 4: KHÔNG tạo phòng ban ở đây — thứ tự thật khác kế hoạch ban đầu**

Kiểm tra mã nguồn ngày 2026-11-16 cho thấy **TenantAdmin không tạo được phòng ban**:

- `CreateDepartmentAdminCommand` nhận `DepartmentId` **tuỳ chọn** và không hề tạo phòng ban;
  frontend ghi thẳng `'Chưa gán phòng ban'` khi để trống.
- Nơi duy nhất tạo phòng ban là `SetupDepartmentCommandHandler`, qua
  `POST /api/department/setup` với policy **`department.manage`** — tức chính
  **DepartmentAdmin** tạo phòng ban của mình sau khi đăng nhập (`SetupDepartmentView`).
- TenantAdmin chỉ **cấp quota cho phòng ban đã tồn tại**, qua
  `PUT /api/tenant/{tenantId}/departments/{departmentId}/quota`.

Thứ tự đúng, thay cho Nhiệm vụ 3 bước 4 và Nhiệm vụ 4 bước 1-2 của bản kế hoạch cũ:

1. TenantAdmin tạo **tài khoản DepartmentAdmin**, để trống phòng ban → gửi lời mời
2. DepartmentAdmin nhận lời mời, đặt mật khẩu, đăng nhập
3. DepartmentAdmin **tự tạo phòng ban** qua `SetupDepartmentView`
4. TenantAdmin cấp quota cho phòng ban vừa có
5. DepartmentAdmin mời nhân viên

Màn hình tạo DepartmentAdmin: nav *Phòng ban & Nhân viên* → `CreateDepartmentUserView`.
Bắt buộc: **Họ và tên**, **Email**. Phòng ban, quota, provider đều tuỳ chọn. Form này hiện
lỗi rõ ràng khi thiếu, không im lặng như `CreateTenantModal`.

Lưu ý cách tách tên: ô "Họ và tên" bị cắt theo khoảng trắng đầu tiên — `lastName` là từ đầu,
`firstName` là phần còn lại. `Nguyen Van B` → họ `Nguyen`, tên `Van B`.

- [ ] **Bước 5: Thử đăng nhập lại bằng alias — chứng minh alias dùng được lâu dài**

Đăng xuất ở profile 2, đăng nhập lại bằng `<hộp-thư>+r1ta@gmail.com` và mật khẩu vừa đặt.

Đạt khi: vào được. Đây là bằng chứng alias không bị chuẩn hóa mất phần `+`.

---

## Nhiệm vụ 4: Gán DepartmentAdmin, DepartmentAdmin mời nhân viên

**Màn hình:** `TenantPortal` → `AssignVacantDepartmentLeadModal`; rồi
`DepartmentAdminPortal` nav *Quản lý nhân viên* (`StaffManagementView`) → `AddMemberModal`
("Mời nhân viên vào phòng ban")

**Cần từ bước trước:** phiên TenantAdmin, phòng ban `Phòng IT R1`.
**Tạo ra cho bước sau:** DepartmentAdmin dùng được, hai nhân viên dùng được.

- [ ] **Bước 1: TenantAdmin gán trưởng phòng `<hộp-thư>+r1da@gmail.com`**

Đạt khi: console DMS API hiện lời mời loại `DepartmentAdminInvitation` được chuẩn bị.

- [ ] **Bước 2: Mở thư `to:<hộp-thư>+r1da`, kích hoạt ở profile số 3**

Đạt khi: vào thẳng ứng dụng; sidebar hiện *Kho chung*, *Quản lý nhân viên*,
*Hạn mức & Quota*, *Thùng rác phòng ban*.

- [ ] **Bước 3: Kiểm tra nhiều phiên cùng lúc**

Trước hết, quay lại profile 1 (SystemAdmin) và profile 2 (TenantAdmin), tải lại trang.
Đạt khi: cả hai vẫn còn đăng nhập.

Sau đó mở thêm một cửa sổ ẩn danh thứ hai và đăng nhập **cùng tài khoản TenantAdmin**
`+r1ta` đang mở ở profile 2. Quay lại profile 2, tải lại trang.

Đạt khi: profile 2 vẫn còn đăng nhập. Nếu bị đẩy ra thì ghi lại ngay — đó là
`SessionGeneration` đá phiên cũ, và nó sẽ xảy ra y hệt trên sân khấu nếu máy demo và máy
cá nhân cùng đăng nhập một tài khoản. Đóng cửa sổ phụ sau khi kiểm xong.

- [ ] **Bước 4: DepartmentAdmin mời hai nhân viên**

Nav *Quản lý nhân viên* → *Mời nhân viên vào phòng ban*, lần lượt
`<hộp-thư>+r1nv1@gmail.com` và `<hộp-thư>+r1nv2@gmail.com`.

Đạt khi: cả hai lời mời `EmployeeInvitation` được gửi.

- [ ] **Bước 5: Kích hoạt cả hai nhân viên**

Nhân viên 1 ở profile số 4, nhân viên 2 có thể dùng lại profile 1 sau khi đăng xuất
SystemAdmin — nhưng ghi rõ trong nhật ký profile nào đang giữ vai nào.

- [ ] **Bước 6: Kiểm chứng cả bốn alias**

```powershell
foreach ($a in 'r1ta','r1da','r1nv1','r1nv2') { .\scripts\dev\Show-TestState.ps1 -Alias $a }
```

Đạt khi: cả bốn đều `Ready=1`, có mật khẩu, đã chấp nhận, đã đăng nhập; vai trò in ra đúng
như mong đợi; tồn đọng outbox = 0.

**Đây là mốc quan trọng nhất của cả kế hoạch:** bốn vai dùng được, không tốn thêm địa chỉ
email nào. Mục tiêu 1 và 3 của thiết kế đã đạt tại đây.

---

## Nhiệm vụ 5: Nhân viên upload, ClamAV quét, chia sẻ

**Màn hình:** `UserPortal` nav *Tài liệu & My Drive* → `DepartmentFilesView` / `SharedStoreView`

**Cần từ bước trước:** hai tài khoản nhân viên dùng được, phòng ban có quota.

- [ ] **Bước 1: Xác nhận ClamAV đã ấm trước khi upload**

```powershell
docker ps --filter name=clouddms-clamav --format "{{.Status}}"
```

Đạt khi: trạng thái là `healthy`. Nếu mới `Up` vài chục giây, **đợi**. Upload lúc ClamAV
chưa sẵn sàng làm trạng thái quét kẹt mà không hiện lỗi nào.

- [ ] **Bước 2: Nhân viên 1 upload một file nhỏ (vài trăm KB)**

Đạt khi: file hiện trong danh sách **và** trạng thái quét chuyển sang đã quét. Dừng ở
trạng thái "đang quét" quá 2 phút là một phát hiện, ghi lại.

- [ ] **Bước 3: Chia sẻ file cho nhân viên 2**

Đạt khi: giao diện xác nhận đã chia sẻ và `+r1nv2` hiện trong danh sách người được chia sẻ
của file đó.

- [ ] **Bước 4: Đăng nhập nhân viên 2, mở nav *Được chia sẻ***

Đạt khi: thấy đúng file vừa chia sẻ và mở xem được.

- [ ] **Bước 5: Kiểm chứng tồn đọng**

```powershell
.\scripts\dev\Show-TestState.ps1 -Alias r1nv1
```

Đạt khi: tồn đọng outbox = 0.

---

## Nhiệm vụ 6: Hết quota, xin tăng, duyệt

**Màn hình:** `UserPortal` nav *Dung lượng lưu trữ*; `DepartmentAdminPortal`
`RequestApprovalsView`; `SystemAdminPortal` nav *Duyệt Quota* (`QuotaRequestsView`)

**Cần từ bước trước:** nhân viên 1 đã upload được.

- [ ] **Bước 1: Đẩy nhân viên 1 chạm trần quota**

Upload file đủ lớn để vượt hạn mức đã cấp ở Nhiệm vụ 3. Nếu quota cấp quá rộng thì quay lại
vai TenantAdmin hạ hạn mức xuống trước.

Đạt khi: hệ thống chặn upload và báo hết dung lượng.

- [ ] **Bước 2: Nhân viên 1 gửi yêu cầu tăng quota, có lý do**

- [ ] **Bước 3: Mở vai duyệt và xác nhận yêu cầu hiện ra**

Yêu cầu đi tới ai là do luật định tuyến người duyệt quyết định. Kiểm `RequestApprovalsView`
phía DepartmentAdmin trước; không thấy thì kiểm *Duyệt Quota* phía SystemAdmin. **Ghi lại
vai nào thật sự nhận được** — đây là thứ cần biết chắc trước khi demo.

- [ ] **Bước 4: Duyệt, rồi xác nhận quota tăng thật**

Đạt khi: hạn mức phía nhân viên tăng đúng số đã duyệt, **và** nhân viên 1 upload lại được
file vừa bị chặn.

---

## Nhiệm vụ 7: Upload lớn có resume, tìm kiếm, offboarding

Bước nhiều phụ thuộc ngoài nhất và ít được chạy nhất. Thiết kế 2026-11-12 khuyên dò bước
này **trước** khi dò các bước khác; trong lượt chạy chính thì nó vẫn ở cuối.

**Màn hình:** `LargeUploadPanel` + `UploadManagerContext`; ô tìm kiếm trong `UserPortal`;
`OffboardEmployeeModal` phía DepartmentAdmin

- [ ] **Bước 1: Xác nhận embedding và Qdrant còn sống**

```powershell
docker ps --filter name=cloud-dms-embedding-1 --filter name=cloud-dms-qdrant-1 --format "{{.Names}} {{.Status}}"
```

- [ ] **Bước 2: Nhân viên 1 upload một file lớn, ngắt giữa chừng, rồi nối lại**

Ngắt bằng cách tắt mạng vài giây hoặc tạm dừng trong `LargeUploadPanel`.

Đạt khi: thanh tiến trình nối tiếp từ chỗ dừng, không bắt đầu lại từ 0, và file hoàn tất.

- [ ] **Bước 3: Tìm kiếm theo một từ có trong nội dung file vừa upload**

Đạt khi: file xuất hiện trong kết quả. Không ra kết quả thì ghi lại và kiểm log hai
container ở bước 1 — đây là phụ thuộc ngoài, không phải lỗi logic nghiệp vụ.

- [ ] **Bước 4: DepartmentAdmin offboard nhân viên 2**

Đạt khi: tài liệu của nhân viên 2 được chuyển giao theo đúng lựa chọn trong hộp thoại, và
nhân viên 2 không đăng nhập được nữa.

- [ ] **Bước 5: Kiểm chứng lần cuối toàn bộ vòng**

```powershell
foreach ($a in 'r1ta','r1da','r1nv1','r1nv2') { .\scripts\dev\Show-TestState.ps1 -Alias $a }
```

Đạt khi: `r1nv2` có `IsActive=0`; ba alias còn lại vẫn hoạt động; tồn đọng outbox = 0.

- [ ] **Bước 6: Chốt nhật ký lượt chạy**

Ghi: tổng thời gian chạy hết 7 bước, độ trễ mail từng lần, danh sách chỗ đứt gãy kèm bước
xảy ra, và alias vòng tiếp theo (`r2`).

---

---

## Nhiệm vụ 8: Đăng nhập Google — phần trình bày thêm, chạy sau cùng

Không phải mắt xích của chuỗi: không bước nào từ 1 tới 7 cần Google. Chạy riêng ở cuối để
nếu nó hỏng thì chuỗi chính vẫn nguyên vẹn.

**Màn hình:** `LoginPage`, nút *Đăng nhập với Google Workspace* (chỉ hiện khi
`VITE_GOOGLE_LOGIN_ENABLED=true`)

**Giới hạn đã biết, không phải lỗi:** nút này **luôn fail với mọi tài khoản alias**.
`CompleteGoogleLoginCommandHandler.cs:68` đòi email trong `id_token` khớp đúng
`NormalizedEmail`, mà Google luôn trả địa chỉ gốc chứ không trả alias. Vì vậy chỉ test
Google trên **một** tài khoản được mời bằng **địa chỉ Google thật**, không có dấu `+`.

- [ ] **Bước 1: Xác nhận nút Google có hiện không**

Không hiện thì đặt `VITE_GOOGLE_LOGIN_ENABLED=true` trong env của frontend và tải lại.

- [ ] **Bước 2: Mời một nhân viên bằng địa chỉ Google thật**

Vai DepartmentAdmin mời địa chỉ Google thật của bạn (miền `gmail.com` hoặc `fpt.edu.vn` —
hai miền duy nhất trong `GoogleAuth:AllowedDomains`). Kích hoạt qua thư như Nhiệm vụ 4.

- [ ] **Bước 3: Đăng xuất, đăng nhập lại bằng nút Google**

Đạt khi: vào được đúng vai nhân viên đó.

**Không đạt với `redirect_uri_mismatch`:** lỗi nằm ở Google Cloud Console, ngoài repo —
`RedirectUri` khai trong user-secrets phải khớp từng ký tự với cái đã đăng ký.

---

## Thế nào là xong

1. Bốn vai có tài khoản đăng nhập được, không tốn thêm địa chỉ email mới nào.
2. Ít nhất ba lời mời đã đi qua hộp thư thật và được kích hoạt bằng liên kết thật.
3. Cả 7 nhiệm vụ đều có kết quả ghi trong `docs/test-runs/2026-11-16-r1.md`, kể cả phần hỏng.
4. `OutboxMessages` chưa publish = 0 ở lần kiểm cuối.
5. Không có dòng mã sản phẩm nào bị sửa trong lượt chạy.
