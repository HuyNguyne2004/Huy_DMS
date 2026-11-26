# Báo cáo kiểm thử đường demo Cloud-DMS

**Ngày kiểm thử:** 12/11/2026
**Phạm vi:** 7 bước của đường demo, chạy trực tiếp trên hệ thống đang vận hành (Kong + Auth API + DMS API + MySQL x2 + Redis TLS + ClamAV)
**Cách kiểm thử:** gọi API thật qua gateway `https://localhost:8443`, kiểm chứng kết quả bằng truy vấn trực tiếp vào MySQL và Redis. Không dùng mock, không dùng dữ liệu giả.

---

## 1. Kết luận

Cả 7 bước của đường demo **đã chạy thông suốt**. Ba lỗi chặn đường demo đã được tìm ra và sửa trong phiên này; một lỗi nữa đã được xác định nguyên nhân nhưng chưa sửa.

Lỗi nghiêm trọng nhất — sai định dạng GUID giữa hai service — làm **toàn bộ chức năng upload, chia sẻ và quota trả về HTTP 503 cho mọi người dùng**. Lỗi này bị che bởi một cơ chế dự phòng chỉ hoạt động ở môi trường Development, nên đăng nhập vẫn chạy và lỗi không lộ ra khi thử sơ bộ.

---

## 2. Kết quả theo từng bước

| # | Bước | Kết quả | Bằng chứng |
|---|---|---|---|
| 1 | System Admin đăng nhập | **Đạt** | JWT đúng `iss`/`aud`/`sub`/`sid`; vào được SYSADMIN PORTAL trên trình duyệt thật |
| 2 | Tạo doanh nghiệp + cấp hạn mức | **Đạt** | Tenant `CONGTYTH`; `QuotaAllocation` 50 GB thật trên provider Local |
| 3 | Mời Quản trị viên doanh nghiệp | **Đạt** | SMTP thật gửi tới hộp thư; nhận lời mời → `Ready=1`, có mật khẩu, `InvitationAcceptedAt` ghi đúng |
| 4 | Mời Trưởng phòng → tự thiết lập phòng ban | **Đạt** | Phòng "Phòng Kinh doanh" (KD), 20 GB, trưởng phòng Lê Thị Hồng, retention 30 ngày |
| 5 | Mời nhân viên + tải tệp lên | **Đạt** | Thư mời đã gửi; tệp `baocao.txt` lên thành công, **`ScanStatus = Clean`** (ClamAV quét thật) |
| 6 | Chia sẻ tệp | **Đạt** | Quyền `Viewer` đúng: `canRead=true`, `canWrite=false`, `canDelete=false` |
| 7 | Xin thêm hạn mức → duyệt | **Đạt** | Định tuyến đúng người duyệt; phòng ban 20 GB → 25 GB, số liệu dồn đúng toàn hệ thống |

### Kiểm chứng tính nhất quán sau bước 7

Truy vấn trực tiếp MySQL sau khi duyệt hạn mức, toàn bộ hệ thống phân cấp khớp nhau:

```
Tenant CONGTYTH    50 GB cấp  →  25 GB cấp cho cấp dưới   (đã dùng 214 B)
  Phòng KD         25 GB cấp  →   7 GB cấp cho cấp dưới   (20 GB ban đầu + 5 GB vừa duyệt)
    Lê Thị Hồng     5 GB cấp                              (đã dùng 214 B)
    Phạm Văn Nam    2 GB cấp
baocao.txt   214 B   ScanStatus=Clean   Lifecycle=Active
```

---

## 3. Các lỗi đã tìm ra và sửa

### 3.1 Sai định dạng GUID giữa Auth và DMS — HTTP 503 toàn bộ luồng tệp tin

**Mức độ:** Chặn demo. Nghiêm trọng hơn ở môi trường Production.

Phía Auth ghi GUID vào Redis theo định dạng `"N"` (32 ký tự hex, không dấu gạch) cho `auth:session:*` và `auth:identity:*`; phía DMS ghi `dms:*` theo định dạng `"D"` (có dấu gạch). `System.Text.Json` khi đọc vào kiểu `Guid` **chỉ chấp nhận định dạng `"D"`**, nên `SessionSnapshotWire.UserId` luôn giải tuần tự thất bại:

```
JsonException: The JSON value could not be converted to ...SessionSnapshotWire. Path: $.userId
FormatException: The JSON value is not in a supported Guid format.
```

Hậu quả: mọi yêu cầu đi qua `FileAccessContextResolver` đều ném `SecurityUnavailableException` → HTTP 503, cho **mọi người dùng**. Tức toàn bộ tải lên, chia sẻ, hạn mức — các bước 5, 6, 7 — đã chết sẵn.

**Vì sao không lộ ra sớm:** `KongTokenAuthenticationHandler` bắt và bỏ qua ngoại lệ này, rồi ở môi trường Development dựng một snapshot thay thế. Nhờ vậy đăng nhập và các endpoint quản trị vẫn trả 200, che hẳn lỗi. Ở môi trường Production không có cơ chế dự phòng đó, nên **xác thực sẽ thất bại hoàn toàn**.

**Cách sửa:** thêm `TolerantGuidConverter` vào `RedisAccessSnapshotStore` — chỉ sửa phía đọc, chấp nhận cả hai định dạng (đồng nhất với `normalizeId` trong `evaluate-access.lua`), vẫn từ chối giá trị không phải GUID nên không nới lỏng kiểm tra bảo mật. Không cần chuyển đổi dữ liệu đang có.

**Kiểm chứng:** 3 test mới (`SnapshotGuidFormatTests`) — đỏ trước khi sửa, xanh sau khi sửa. Trên hệ thống thật: `GET /api/files/upload-sessions?status=Pending` chuyển từ **503 → 200** với tài khoản thuộc doanh nghiệp, và log không còn dòng `Security dependency unavailable` nào.

### 3.2 Bản ghi mồ côi trong OutboxMessages — HTTP 503 khi đăng nhập

**Mức độ:** Chặn demo.

Bảng `OutboxMessages` của Auth DB chứa bản ghi có `UserId` không còn tồn tại trong `Identities`. Mỗi lần `SecurityRecoveryWorker` dựng lại trạng thái bảo mật, nó phát hiện thiếu và ném `SecurityUnavailableException`, khiến trạng thái trên Redis kẹt ở trạng thái đóng và mọi yêu cầu đăng nhập trả 503.

**Cách sửa:** áp dụng quy tắc phân tầng trong `AuthRecoveryProjectionBuilder` — nếu `PublishedAt != null` thì thao tác đã hoàn tất, việc Identity không còn tồn tại là hợp lệ nên bỏ qua an toàn; nếu `PublishedAt == null` thì đây là lỗi toàn vẹn thật sự nên vẫn ném. Bổ sung endpoint dọn dẹp các bản ghi mồ côi đã publish.

**Kiểm chứng:** 2 test mới (`OrphanedOutboxMessageTests`) phủ cả hai nhánh.

### 3.3 Hạn mức seed của tenant demo làm cạn dung lượng cấp phát

**Mức độ:** Chặn demo khi chạy từ cơ sở dữ liệu sạch.

`DbInitializer` gán cứng **100 GiB** cho tenant demo ACME, bỏ qua kiểm tra dung lượng. Tài khoản lưu trữ Local khai dung lượng theo ổ đĩa thật (476 GiB, đã dùng 380 GiB bởi dữ liệu ngoài hệ thống → chỉ còn khoảng 95 GB cấp được). Vì `ProviderCapacity.AvailableForGrant` trừ cả phần đã cấp cho các tenant khác, ACME ăn hết phần còn lại.

Hậu quả: **mọi lần cấp hạn mức cho doanh nghiệp tạo sau đều thất bại** với `Tài khoản lưu trữ chỉ còn 0 để cấp` — và do lỗi 3.5 bên dưới, thông báo này không đến được người dùng.

**Cách sửa:** hạ hạn mức seed của ACME về 5 GiB thông qua một hằng số duy nhất dùng cho cả bản ghi `Tenant` và `QuotaAllocation` (trước đó hai chỗ ghi số rời nhau nên dễ lệch).

### 3.4 Endpoint tạo doanh nghiệp làm bước cấp hạn mức thành vô hiệu

**Mức độ:** Chặn demo. Lỗi do chính thay đổi trong phiên trước gây ra.

Endpoint `POST /api/admin/tenants` ghi thẳng `Tenant.StorageQuotaBytes` mà không tạo bản ghi `QuotaAllocation` tương ứng. Hai hậu quả:

1. Doanh nghiệp trông như có dung lượng nhưng không có bản ghi nào trỏ tới tài khoản lưu trữ, nên việc tải tệp lên không có chỗ đặt tệp.
2. `PUT /api/admin/tenants/{id}/quota` tính lượng chênh lệch dựa trên `StorageQuotaBytes`; vì con số đã khớp sẵn, chênh lệch bằng 0 nên endpoint **trả HTTP 200 mà không làm gì cả**.

**Cách sửa:** doanh nghiệp luôn được tạo với hạn mức 0; việc cấp hạn mức đi qua `IQuotaAllocationService.GrantAsync` — nguồn sự thật duy nhất, vừa tạo `QuotaAllocation` vừa đồng bộ `Tenant.StorageQuotaBytes`. Đồng thời bỏ giá trị mặc định 10 GB tự gán khi người gọi không yêu cầu.

---

## 4. Lỗi đã xác định nhưng chưa sửa

### 4.1 Phản hồi HTTP 400 không có nội dung

Khi cấp hạn mức thất bại, server trả `HTTP 400` với `Content-Length: 0`. Phía server ghi log đầy đủ nguyên nhân (`Tài khoản lưu trữ chỉ còn 0 để cấp`) nhưng **không truyền thông báo này cho phía gọi**.

Đây là loại lỗi nguy hiểm nhất với một buổi trình diễn: người dùng bấm nút và không nhận được phản hồi nào. Đã loại trừ khả năng có ngoại lệ thứ hai; `GlobalExceptionHandlerMiddleware` có chạy (các header của nó xuất hiện trong phản hồi) và cùng đoạn mã đó vẫn trả nội dung đầy đủ cho lỗi 503. Nguyên nhân chính xác chưa được xác định.

### 4.2 Hai bản ghi provisioning mồ côi

`IdentityProvisioningWorker` đang thử lại vô hạn cho hai `UserId` không còn tồn tại trong bảng `Users`:

```
34dbbbaa-5cac-4d4f-88f8-caf8a14534d5
e5e89d70-0258-4a1b-a2a2-bff833e74c21
```

Cùng họ với lỗi 3.2. Hiện chỉ gây rác log, không ảnh hưởng chức năng.

### 4.3 Bốn tài khoản demo không thể đăng nhập

`admin@clouddms.com` và `tenant@acme.com` tồn tại trong DMS DB nhưng **không có bản ghi tương ứng trong bảng `Identities` của Auth DB**, nên không thể đăng nhập. `deptadmin@acme.com` và `user@acme.com` không tồn tại ở đâu cả.

Trang đăng nhập trước đây có 4 nút "đăng nhập nhanh" quảng cáo đúng bốn tài khoản này, kèm mật khẩu in thẳng trên màn hình. Cả bốn đều trả HTTP 401. **Các nút này đã được xoá khỏi giao diện.**

---

## 5. Phát hiện quan trọng về cấu hình

### 5.1 Phải truy cập hệ thống qua `https://localhost:8443`

`BrowserSecurity:AllowedOrigins` của Auth API chỉ cho phép một origin duy nhất: `https://localhost:8443`. `CsrfFilter` yêu cầu header `Origin` nằm trong danh sách này cho mọi yêu cầu đăng nhập, làm mới token, đăng xuất và nhận lời mời.

**Nếu mở ứng dụng ở `http://localhost:3000` (cổng Vite), mọi lần đăng nhập đều trả HTTP 403 `request_rejected`.** Đây là mục kiểm tra số một trước khi trình diễn.

### 5.2 Alias Gmail hoạt động xuyên suốt

Chuẩn hoá địa chỉ thư chỉ thực hiện `Trim().ToLowerInvariant()`, không cắt phần `+`. Đã kiểm chứng thực tế: thư mời gửi thành công tới `anhiuemmatrui+tp@gmail.com` và `anhiuemmatrui+nv@gmail.com`, cả hai đều về hộp thư gốc. Nhờ vậy một hộp thư đủ cho cả ba vai trò cần mời.

### 5.3 Đường demo là một chuỗi ba lời mời

Luồng thực tế không phải "tạo tài khoản" mà là chuỗi ba lời mời qua thư điện tử, mỗi lời mời có thời hạn 48 giờ:

```
System Admin → mời Quản trị viên doanh nghiệp  (thư 1)
             → Quản trị viên doanh nghiệp mời Trưởng phòng  (thư 2)
             → Trưởng phòng tự thiết lập phòng ban từ ví hạn mức được cấp
             → Trưởng phòng mời Nhân viên  (thư 3)
```

Mỗi lời mời đòi hỏi người nhận mở hộp thư và đặt mật khẩu. Cần tính vào thời lượng trình diễn.

---

## 6. Phạm vi chưa kiểm thử

| Hạng mục | Lý do |
|---|---|
| Nhân viên nhận lời mời và đăng nhập | Thư đã gửi, chưa có người nhận |
| Đăng nhập bằng Google (OAuth) | Chưa kiểm thử; đây là cách nhân viên thực tế sẽ hay dùng |
| Tải tệp dung lượng lớn qua multipart | Chỉ kiểm thử đường tải lên thông thường |
| Tìm kiếm tệp tin | Chưa kiểm thử |
| Offboarding (bàn giao khi nhân sự rời đi) | Chưa kiểm thử |
| Chặn tệp nhiễm mã độc | Đã xác nhận ClamAV quét và trả `Clean` cho tệp sạch, nhưng **chưa kiểm chứng nó thực sự chặn tệp bẩn** |

Hạng mục cuối đáng lưu ý: hiện chỉ biết ClamAV trả `Clean`, chưa biết nó có phân biệt được tệp nhiễm hay không.

---

## 7. Kết quả kiểm thử tự động

Chạy sau tất cả thay đổi nêu trên:

| Bộ test | Kết quả |
|---|---|
| `CloudDms.UnitTests` | 127 / 127 đạt |
| `CleanArchCqrs.Tests` | 962 / 969 đạt (7 bỏ qua sẵn có) |
| `AuthService.UnitTests` | 77 / 77 đạt |

Trong đó có 5 test mới viết trong phiên này, đều theo nguyên tắc viết test đỏ trước khi sửa:

- `SnapshotGuidFormatTests` (3 test) — định dạng GUID của snapshot bảo mật
- `OrphanedOutboxMessageTests` (2 test) — bản ghi outbox mồ côi

---

## 8. Việc cần làm trước buổi trình diễn

1. **Mở ứng dụng ở `https://localhost:8443`**, không phải cổng 3000. Xem mục 5.1.
2. Quyết định dùng lại dữ liệu demo hiện có hay xoá sạch cơ sở dữ liệu và diễn lại. Lưu ý địa chỉ thư dùng cho Quản trị viên doanh nghiệp đã bị chiếm trong dữ liệu hiện tại; nếu diễn lại với cùng địa chỉ thì phải dọn trước.
3. Sau khi khởi động ClamAV cần chờ 1–2 phút trước khi nó quét được tệp đầu tiên.
4. Thu hồi mật khẩu ứng dụng Gmail đang dùng để gửi thư, và đổi các mật khẩu tài khoản demo đã tạo trong phiên kiểm thử.
