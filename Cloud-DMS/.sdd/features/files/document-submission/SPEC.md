# SDD Pha 1: Đặc Tả Kỹ Thuật — Nộp Tài Liệu 1 Bước Nguyên Tử Kèm Siêu Dữ Liệu & Quản Lý Thời Hạn Lưu Trữ

- **Mã tính năng (Feature Slug):** `document-submission`
- **Phân hệ (Module):** `Phân hệ Quản lý & Tiếp nhận Tài liệu Lõi (Core Document Management / Ingestion Subsystem)`
- **Phiên bản (Version):** `1.2.0`
- **Trạng thái (Status):** `PENDING HUMAN REVIEW`
- **Mức độ chi tiết (Spec Depth Baseline):** `DETAILED`
- **Độ rủi ro (Risk Posture):** `MEDIUM`
- **Quy trình rà soát (Review Route):** `Bắt buộc qua Hội đồng Kiến trúc & Bảo mật (@arch-board)`
- **Người quyết định (Decision Owner):** Tech Lead & Security Lead (@arch-board)

---

## 1. Bối Cảnh & Mục Tiêu

### 1.1. Bối cảnh
Phân hệ quản lý tệp tin hiện tại của hệ thống Cloud-DMS (`CleanArchCqrs.Application/Features/Files`) đã sở hữu sẵn nền tảng xử lý tệp vật lý rất hoàn chỉnh: kiểm soát hạn mức lưu trữ (`UploadQuota`), quét mã độc ClamAV thời gian thực (`IVirusScannerService`), tính mã băm SHA-256 bảo đảm tính toàn vẹn dữ liệu, và điều phối lưu trữ đa đám mây (`IStorageServiceFactory`).

Tuy nhiên, API tải tệp hiện tại (`POST /api/files/upload`) chỉ phục vụ nhu cầu tải các tệp tin thô (không có thông tin ngữ nghĩa như Tiêu đề, Tác giả, Ngày phát hành, Tóm tắt nội dung, Từ khóa). Nếu tách việc upload tệp và việc nhập siêu dữ liệu thành nhiều bước hoặc nhiều API tách biệt, khi người dùng hủy bỏ giữa chừng hoặc mất mạng sẽ khiến tệp trên Cloud Storage trở thành **tệp mồ côi (file rác)** chiếm dụng dung lượng Quota của người dùng.

### 1.2. Mục tiêu kỹ thuật
Thiết kế và chuẩn hóa luồng nộp tài liệu **1 bước nguyên tử (Atomic Single-Action)** thông qua **1 API duy nhất** (`POST /api/documents/upload-with-metadata`), vận dụng 100% hạ tầng tải tệp sẵn có:
1. Tiếp nhận Form dữ liệu gồm tệp đính kèm và toàn bộ siêu dữ liệu mô tả tinh gọn trong cùng một yêu cầu `multipart/form-data`.
2. **Tái sử dụng trực tiếp lệnh `UploadFileCommand` có sẵn qua cơ chế lồng ghép MediatR**: Luồng tệp tự động đi xuyên qua máy quét ClamAV, tính mã băm SHA-256, lưu lên MinIO/S3, và trừ hạn mức Quota cá nhân mà không cần viết lại bất kỳ dòng code lưu trữ nào.
3. Tự động xác thực danh tính và trích xuất Tác giả trực tiếp từ JWT Token của tài khoản đăng nhập (`CurrentUser.FullName`).
4. Thiết lập chính sách bảo mật mặc định là Riêng tư (Private by Default) chuẩn Google Drive.
5. Cho phép người dùng chủ động cấu hình số ngày lưu trữ (`RetentionDays`), tự động phát cảnh báo sao lưu trước 7 ngày và **xóa vĩnh viễn tệp ngay khi đến ngày hết hạn**.
6. **Cơ chế bồi hoàn tự động (Compensating Transaction)**: Nếu quá trình lưu siêu dữ liệu hoặc CSDL bị lỗi, hệ thống tự động kích hoạt lệnh `PermanentDeleteFileCommand` có sẵn để xóa ngay tệp trên Cloud Storage và hoàn trả Quota -> **Bảo đảm tuyệt đối 0% file rác**.
7. **Xử lý hoàn chỉnh 3 trường hợp nghiệp vụ quan trọng**:
   - **Thay thế File mới (Replace File):** Xóa vĩnh viễn tệp cũ trên Cloud Storage (Google Drive / S3) ngay lập tức, điều chỉnh Quota bù trừ, và **bảo toàn 100% Siêu dữ liệu (Metadata)**.
   - **Sửa Siêu dữ liệu (Edit Metadata):** Cập nhật thông tin mô tả qua `PUT /api/documents/{id}/metadata`, giữ nguyên 100% tệp vật lý.
   - **Chia sẻ Tài liệu (Share File):** Tài liệu chia sẻ đi kèm đầy đủ 100% Siêu dữ liệu mô tả (Tiêu đề, Tác giả, Ngày phát hành, Từ khóa, Tóm tắt) cho người nhận.
8. Phân chia công việc độc lập: Người đồng đội tiếp tục hoàn thiện thư mục `Features/Files/Commands/UploadFile`; Bạn làm chủ thư mục mới `Features/DocumentSubmission` lồng ghép lệnh trên.

---

## 2. Tác Nhân & Phân Quyền

| Tác nhân (Actor) | Vai trò trong hệ thống | Quyền hạn và phạm vi thao tác |
| :--- | :--- | :--- |
| **Nhân viên đã đăng nhập (Authenticated Employee)** | Chủ sở hữu tài liệu (`Owner`) | - Nộp tài liệu vào Drive cá nhân của mình.<br>- Tự động được gắn tên làm Tác giả từ JWT Token.<br>- Tự chọn số ngày hết hạn lưu trữ (`RetentionDays`).<br>- Chỉnh sửa tệp (xóa tệp cũ trên Cloud, giữ metadata) hoặc chỉnh sửa metadata.<br>- Xem, tải bản sao lưu (backup), chia sẻ kèm siêu dữ liệu và gia hạn thời gian lưu trữ. |
| **Người nhận chia sẻ (Share Recipient)** | Người được cấp quyền đọc | - Xem đầy đủ Siêu dữ liệu (Tiêu đề, Tác giả, Tóm tắt, Từ khóa) và tải tệp tin được chia sẻ. |
| **Quản trị viên tổ chức (Tenant Admin)** | Quản trị viên hệ thống | - Giám sát tổng dung lượng Quota sử dụng của toàn tổ chức.<br>- Nhận thông báo tổng hợp khi có tài liệu trong tổ chức sắp hết hạn lưu trữ. |
| **Khách vãng lai (Anonymous / Unauthenticated)** | Chưa đăng nhập | - Bị từ chối truy cập 100% (HTTP `401 Unauthorized`). |
| **Tác vụ nền hệ thống (Background Worker)** | Tiến trình tự động chạy ngầm | - Định kỳ mỗi giờ quét các tệp sắp hết hạn để phát thông báo cảnh báo.<br>- Tự động chuyển tệp đã hết hạn sang trạng thái Thùng rác (`FileLifecycle.Binned`). |

---

## 3. Yêu Cầu Chức Năng (Tuân Thủ Quy Chuẩn EARS)

### 3.1. Xác thực Danh tính & Tự động Trích xuất Tác giả

- **[EARS-REQ-001] Bắt buộc toàn hệ thống (Ubiquitous):**
  Hệ thống SHALL trích xuất trực tiếp danh tính người dùng (`UserId`, `TenantId`, `FullName`, `Email`) từ JWT Claims đã được xác thực cho mỗi yêu cầu nộp tài liệu.
- **[EARS-REQ-002] Theo sự kiện (Event-driven):**
  WHEN yêu cầu nộp tài liệu được xử lý, hệ thống SHALL tự động gán tên Tác giả của tài liệu bằng `CurrentUser.FullName` (hoặc dùng `CurrentUser.Email` nếu trường họ tên bị trống).
- **[EARS-REQ-003] Xử lý ngoại lệ (Unwanted):**
  IF yêu cầu gửi lên không có JWT Bearer Token hợp lệ hoặc token đã hết hạn, THEN hệ thống SHALL từ chối ngay lập tức với mã lỗi HTTP `401 Unauthorized` mà không đọc luồng dữ liệu tệp.

---

### 3.2. Nộp Tài Liệu Nguyên Tử & Vận Dụng Code Upload Có Sẵn

- **[EARS-REQ-004] Theo sự kiện luồng chuẩn (Event-driven - Happy Path):**
  WHEN người dùng đã đăng nhập gửi tệp hợp lệ cùng các thông tin bắt buộc (`title`, `issueYear`) và thông tin tùy chọn (`otherTitle`, `issueMonth`, `issueDay`, `keywords`, `abstract`, `description`, `retentionDays`, `folderId`) tới `POST /api/documents/upload-with-metadata`, hệ thống SHALL thực hiện tuần tự:
  1. Gửi lệnh nội bộ `UploadFileCommand` tới bộ máy tải tệp có sẵn với tham số `Drive = DriveKind.Personal`;
  2. Bộ máy có sẵn quét luồng tệp qua ClamAV, tính mã băm SHA-256, đẩy tệp lên MinIO/S3, khấu trừ Quota cá nhân và trả về `FileEntryDto`;
  3. Tính toán thời điểm hết hạn `ExpiresAt = DateTimeOffset.UtcNow.AddDays(retentionDays ?? SystemDefaultRetention (mặc định 30 ngày))`;
  4. Lưu bản ghi `FileMetadata` vào CSDL với khóa ngoại liên kết 1-1 tới `FileEntry.Id`;
  5. Cập nhật thời điểm `ExpiresAt` vào bản ghi `FileEntry`;
  6. Trả về kết quả thành công HTTP `201 Created` kèm `DocumentId`, `Title`, `Author`, `SizeBytes`, và `ExpiresAt`.

- **[EARS-REQ-005] Xử lý ngoại lệ dữ liệu không hợp lệ (Unwanted):**
  IF tệp gửi lên bị thiếu, tệp rỗng (0 bytes), dung lượng vượt quá 100MB, hoặc tiêu đề `title` bị bỏ trống hoặc dài quá 500 ký tự, THEN hệ thống SHALL từ chối yêu cầu với mã lỗi HTTP `400 Bad Request` trước khi gọi lệnh `UploadFileCommand`.

- **[EARS-REQ-006] Xử lý ngoại lệ phát hiện mã độc (Unwanted):**
  IF ClamAV phát hiện mã độc trong luồng tệp khi đang chạy `UploadFileCommand`, THEN hệ thống SHALL hủy bỏ việc tải lên, không ghi CSDL, và trả về mã lỗi HTTP `422 Unprocessable Entity` ("Phát hiện mã độc trong tệp tin!").

- **[EARS-REQ-007] Xử lý ngoại lệ vượt quá dung lượng Quota (Unwanted):**
  IF dung lượng còn trống trong Quota cá nhân của người dùng nhỏ hơn kích thước tệp tải lên, THEN lệnh `UploadFileCommand` SHALL thất bại ngay và trả về mã lỗi HTTP `400 Bad Request` ("Vượt quá hạn mức lưu trữ cá nhân").

- **[EARS-REQ-008] Xử lý ngoại lệ thư mục không hợp lệ (Unwanted):**
  IF tham số `folderId` được truyền vào nhưng thư mục đó không tồn tại hoặc không thuộc Drive cá nhân của người dùng, THEN hệ thống SHALL từ chối với mã lỗi HTTP `403 Forbidden` hoặc `404 Not Found`.

---

### 3.3. Cơ Chế Bồi Hoàn Tự Động Chống File Rác (Compensating Transaction)

- **[EARS-REQ-009] Xử lý ngoại lệ lỗi CSDL sau khi đã tải file (Unwanted):**
  IF xảy ra sự cố mất kết nối hoặc lỗi CSDL trong quá trình lưu `FileMetadata` sau khi tệp vật lý đã được đẩy lên Cloud Storage thành công, THEN hệ thống SHALL lập tức tự động gửi lệnh `PermanentDeleteFileCommand(fileEntryDto.Id)` để xóa sạch tệp trên MinIO/S3, hoàn trả Quota, và trả về mã lỗi HTTP `500 Internal Server Error`.
- **[EARS-REQ-010] Xử lý ngoại lệ người dùng ngắt kết nối giữa chừng (Unwanted):**
  IF trình duyệt của người dùng ngắt kết nối hoặc hủy yêu cầu trước khi giao dịch CSDL hoàn tất, THEN hệ thống SHALL bắt ngoại lệ `OperationCanceledException`, tiêu hủy các tệp tạm trên kho lưu trữ và giải phóng toàn bộ tài nguyên đã cấp phát.

---

### 3.4. Bảo Mật Mặc Định Riêng Tư & Chia Sẻ Kèm Siêu Dữ Liệu

- **[EARS-REQ-011] Bắt buộc toàn hệ thống (Ubiquitous):**
  Hệ thống SHALL thiết lập quyền truy cập ban đầu của tài liệu vừa nộp là `Riêng tư (Private)`, bảo đảm chỉ có người tạo tệp (`OwnerId == CurrentUser.Id`) và Quản trị viên mới có quyền xem hoặc tải tệp cho đến khi được chủ sở hữu chia sẻ chủ động.
- **[EARS-REQ-012] Chia sẻ tài liệu kèm Siêu dữ liệu đầy đủ (Optional):**
  WHERE chủ sở hữu chia sẻ tài liệu cho đồng nghiệp qua `POST /api/files/{id}/share`, hệ thống SHALL trả về thông tin tài liệu cho người nhận bao gồm cả tệp đính kèm và **toàn bộ siêu dữ liệu mô tả 100%** (`Title`, `Author`, `IssueDate`, `Keywords`, `Abstract`, `Description`) cho phép người nhận đọc bản tóm tắt nội dung trước khi quyết định tải về.

---

### 3.5. Chỉnh Sửa Tài Liệu: Thay Thế File & Cập Nhật Siêu Dữ Liệu

- **[EARS-REQ-013] Thay thế File mới và Xóa sạch File cũ trên Cloud/Drive (Event-driven):**
  WHEN chủ sở hữu gửi yêu cầu thay thế tệp mới cho tài liệu qua `PUT /api/documents/{id}/replace-file`, hệ thống SHALL:
  1. Quét mã độc ClamAV và tính mã băm SHA-256 cho tệp mới;
  2. Tải tệp mới lên Cloud Storage (MinIO/S3/Google Drive);
  3. **Xóa vĩnh viễn tệp vật lý cũ trên Cloud Storage và CSDL ngay lập tức** (không lưu lại phiên bản cũ nhằm tiết kiệm Quota tối đa theo yêu cầu);
  4. Điều chỉnh hạn mức Quota: hoàn trả dung lượng tệp cũ và trừ dung lượng tệp mới;
  5. Cập nhật các trường vật lý của `FileEntry` (`StorageKey`, `SizeBytes`, `Hash`, `ContentType`, `Name`);
  6. **Bảo toàn nguyên vẹn 100% bản ghi `FileMetadata`** (Tiêu đề, Tác giả, Ngày phát hành, Từ khóa, Tóm tắt, Mô tả không bị thay đổi);
  7. Trả về mã thành công HTTP `200 OK`.

- **[EARS-REQ-014] Chỉnh sửa Siêu dữ liệu giữ nguyên File vật lý (Event-driven):**
  WHEN chủ sở hữu gửi yêu cầu cập nhật thông tin mô tả qua `PUT /api/documents/{id}/metadata`, hệ thống SHALL:
  1. Xác thực quyền sở hữu (`OwnerId == CurrentUser.Id`);
  2. Cập nhật các trường thông tin trong bảng `FileMetadata` (`Title`, `OtherTitle`, `IssueYear`, `IssueMonth`, `IssueDay`, `Keywords`, `Abstract`, `Description`);
  3. **Giữ nguyên 100% tệp vật lý trên Cloud Storage**, không can thiệp Quota và không thay đổi mã băm SHA-256;
  4. Trả về mã thành công HTTP `200 OK`.

---

### 3.6. Vòng Đời Thời Hạn Lưu Trữ & Cảnh Báo Sao Lưu (Retention & Expiration Lifecycle)

- **[EARS-REQ-015] Theo trạng thái cảnh báo sắp hết hạn (State-driven):**
  WHILE tài liệu ở trạng thái hoạt động (`Lifecycle == Active`), có hạn dùng `ExpiresAt != null`, thời gian còn lại `ExpiresAt <= UtcNow + 7 ngày`, và chưa từng gửi cảnh báo (`ExpiryWarningSentAt == null`), tiến trình quét nền SHALL:
  1. Tạo một thông báo nội bộ (In-App Notification) gửi tới chủ sở hữu tệp nhắc nhở tài liệu sẽ hết hạn vào ngày `ExpiresAt` và hướng dẫn tải về sao lưu;
  2. Ghi nhận `ExpiryWarningSentAt = UtcNow` để tránh gửi thông báo lặp lại.

- **[EARS-REQ-016] Tự động xóa vĩnh viễn khi đến ngày hết hạn lưu trữ (State-driven):**
  WHILE tài liệu ở trạng thái hoạt động (`Lifecycle == Active`) và đã đến ngày hết hạn lưu trữ (`ExpiresAt <= UtcNow`), tiến trình quét nền SHALL:
  1. Tiêu hủy vĩnh viễn tệp vật lý trên Cloud Storage (MinIO / S3 / Google Drive);
  2. Hoàn trả lại 100% dung lượng Quota cho người dùng;
  3. Xóa bản ghi `FileMetadata` và cập nhật `FileEntry.Lifecycle = FileLifecycle.Purged` (hoặc xóa sạch bản ghi trong CSDL);
  4. Ghi nhật ký hệ thống `AuditLog` với hành động `FileExpiredPermanentlyDeleted`;
  5. Gửi thông báo nội bộ In-App tới chủ sở hữu thông báo tệp tin đã hết hạn lưu trữ và đã được hệ thống tiêu hủy vĩnh viễn nhằm giải phóng dung lượng.

- **[EARS-REQ-017] Theo sự kiện gia hạn lưu trữ (Event-driven):**
  WHEN chủ sở hữu gửi yêu cầu gia hạn tới `POST /api/files/{id}/extend-retention` với số ngày `additionalDays > 0`, hệ thống SHALL:
  1. Kiểm tra xác thực quyền sở hữu (`OwnerId == CurrentUser.Id`);
  2. Cập nhật `ExpiresAt = (ExpiresAt > UtcNow ? ExpiresAt : UtcNow).AddDays(additionalDays)`;
  3. Đặt lại `ExpiryWarningSentAt = null` để tái khởi động chu kỳ cảnh báo mới;
  4. Trả về mã thành công HTTP `200 OK` kèm mốc thời gian hết hạn mới.

- **[EARS-REQ-018] Xử lý ngoại lệ gia hạn trái phép (Unwanted):**
  IF người dùng không phải là chủ sở hữu và không phải Admin cố tình gửi yêu cầu gia hạn tệp của người khác, THEN hệ thống SHALL từ chối với mã lỗi HTTP `403 Forbidden`.

---

## 4. Yêu Cầu Phi Chức Năng (Non-Functional Requirements)

| Mã tiêu chuẩn | Mục tiêu kỹ thuật | Chỉ số đo lường cụ thể |
| :--- | :--- | :--- |
| **NFR-SEC-01** | Quét mã độc ClamAV | 100% tệp tin phải được quét qua luồng stream trước khi ghi nhận thành công. Chế độ **Fail-Closed**: nếu ClamAV bị treo quá 30 giây hoặc mất kết nối, hệ thống từ chối tải tệp (HTTP 503). |
| **NFR-SEC-02** | Tính toàn vẹn dữ liệu | Mã băm SHA-256 được tính toán trực tiếp trong quá trình truyền stream và lưu trữ vào cột `FileEntry.Hash`. |
| **NFR-SEC-03** | Chống mạo danh (Anti-IDOR) | Không chấp nhận trường `OwnerId` hoặc `TenantId` trong request payload; 100% danh tính được trích xuất từ JWT Token của người dùng đang đăng nhập. |
| **NFR-PERF-01**| Thời gian phản hồi API | $\le 1.5$ giây đối với tệp tin kích thước tiêu chuẩn $\le 10\text{MB}$ (trên môi trường mạng nội bộ / MinIO). |
| **NFR-PERF-02**| Tối ưu bộ nhớ đệm (Zero-Buffering)| Dữ liệu tệp được stream truyền thẳng vào ClamAV và Cloud Storage; không đệm toàn bộ tệp lớn vào RAM nhằm tránh lỗi tràn bộ nhớ (Out-Of-Memory). |
| **NFR-PERF-03**| Giới hạn dung lượng tệp | Cho phép tối đa 100MB cho một tệp tin nộp qua API chuẩn. |
| **NFR-REL-01** | Chống tệp mồ côi (Zero-Orphan)| Tỷ lệ tệp mồ côi trên Cloud Storage do ứng dụng gặp sự cố đạt **0%** nhờ cơ chế bồi hoàn gọi `PermanentDeleteFileCommand`. |
| **NFR-REL-02** | Chu kỳ quét nền | Tiến trình `FileRetentionMonitoringWorker` chạy định kỳ 1 giờ một lần, mỗi đợt xử lý tối đa 500 bản ghi để không làm nghẽn CSDL. |

---

## 5. Mô Hình Dữ Liệu & Danh Mục API Endpoints

### 5.1. Thực thể CSDL `FileMetadata` (Domain Entity)

Bảng `FileMetadata` được tạo riêng biệt, quan hệ 1-1 với bảng `FileEntry`:

```csharp
namespace CleanArchCqrs.Domain.Entities;

public class FileMetadata : BaseEntity
{
    // Khóa chính đồng thời là Khóa ngoại 1-1 liên kết tới FileEntry
    public Guid FileEntryId { get; set; }
    public FileEntry FileEntry { get; set; } = null!;

    // Tác giả tự động trích xuất từ JWT Token
    public string Author { get; set; } = string.Empty;

    // Siêu dữ liệu mô tả nội dung tài liệu
    public string Title { get; set; } = string.Empty;
    public string? OtherTitle { get; set; }

    public int IssueYear { get; set; }
    public int? IssueMonth { get; set; }
    public int? IssueDay { get; set; }

    public string? Keywords { get; set; }
    public string? Abstract { get; set; }
    public string? Description { get; set; }
}
```

---

### 5.2. Danh Mục Các API Endpoints Chi Tiết

#### 1. `POST /api/documents/upload-with-metadata` — Nộp tài liệu 1 bước nguyên tử
- **Định dạng:** `multipart/form-data`
- **Request Form:** `file` (bắt buộc), `folderId`, `title` (bắt buộc), `otherTitle`, `issueYear` (bắt buộc), `issueMonth`, `issueDay`, `keywords`, `abstract`, `description`, `retentionDays`.
- **Response (`201 Created`):** Trả về `DocumentId`, `Title`, `Author`, `SizeBytes`, `ExpiresAt`.

#### 2. `PUT /api/documents/{id}/replace-file` — Thay thế file mới (Xóa tệp cũ trên S3, giữ nguyên Metadata)
- **Định dạng:** `multipart/form-data`
- **Request Form:** `file` (tệp mới thay thế).
- **Hành vi:** Tải file mới lên S3 -> **Xóa vĩnh viễn file cũ trên S3/Drive ngay lập tức** -> Bù trừ Quota -> Giữ nguyên 100% `FileMetadata`.
- **Response (`200 OK`):** Trả về `SizeBytes` mới, `Hash` mới, `UpdatedAt`.

#### 3. `PUT /api/documents/{id}/metadata` — Chỉnh sửa Siêu dữ liệu (Giữ nguyên file)
- **Định dạng:** `application/json`
- **Request Body:** `{ "title": "...", "otherTitle": "...", "issueYear": 2026, "keywords": "...", "abstract": "...", "description": "..." }`
- **Hành vi:** Cập nhật bảng `FileMetadata`, không động chạm tới file trên S3.
- **Response (`200 OK`):** Trả về thông tin metadata đã cập nhật.

#### 4. `POST /api/files/{id}/extend-retention` — Gia hạn lưu trữ khi sắp hết hạn
- **Định dạng:** `application/json`
- **Request Body:** `{ "additionalDays": 30 }`
- **Response (`200 OK`):** Trả về mốc thời gian `ExpiresAt` mới.

#### 5. `GET /api/files/shared-with-me` — Xem tài liệu chia sẻ kèm Siêu dữ liệu
- **Response:** Trả về danh sách tệp được chia sẻ, trong mỗi tệp **kèm theo đầy đủ `Metadata`** (`Title`, `Author`, `Abstract`, `Keywords`, `IssueDate`) để người nhận nắm rõ thông tin.

---

## 6. Xử Lý Lỗi & Kịch Bản Bồi Hoàn (Compensating Strategy)

| Mã trạng thái HTTP | Nguyên nhân phát sinh | Hành vi xử lý cụ thể của hệ thống |
| :--- | :--- | :--- |
| `400 Bad Request` | Thiếu tệp, tệp rỗng, tiêu đề bỏ trống, `retentionDays <= 0`, hoặc dung lượng vượt Quota cá nhân. | Trả về thông báo lỗi chi tiết. Không tải tệp lên Cloud Storage. |
| `401 Unauthorized` | Không có JWT Token, hoặc token đã hết hạn / không hợp lệ. | Chặn ngay tại cổng Middleware xác thực danh tính. |
| `403 Forbidden` | Cố tình mạo danh `OwnerId` hoặc cố tình sửa/gia hạn tệp của người khác. | Ghi nhật ký bảo mật `AuditLog`, từ chối thực hiện. |
| `413 Payload Too Large` | Kích thước tệp gửi lên vượt quá giới hạn 100MB. | Chặn luồng stream ngay lập tức, không cho phép tải tiếp. |
| `422 Unprocessable` | Máy quét ClamAV phát hiện mã độc trong tệp. | Hủy bỏ luồng stream, xóa dữ liệu đệm, ghi `AuditLog` loại `VirusDetected`. |
| `500 Server Error` | Lỗi CSDL hoặc đứt mạng sau khi tệp đã được tải lên Cloud S3. | **Kích hoạt Bồi hoàn (Compensating Transaction):** Gọi `PermanentDeleteFileCommand` để xóa ngay tệp trên S3, hoàn trả Quota, và trả về thông báo lỗi an toàn cho người dùng. |

---

## 7. Tiêu Chí Nghiệm Thu (Acceptance Criteria / Kịch Bản BDD)

### Kịch bản 1: Thay thế file mới — Xóa sạch file cũ trên S3 và bảo toàn Metadata
- **Cho trước (GIVEN):** Tài liệu "BaoCao.pdf" có `FileId = X`, dung lượng 5MB, và Siêu dữ liệu `Title = "Báo cáo Q3"`, `Keywords = "tài chính"`.
- **KHI (WHEN):** Chủ sở hữu gửi yêu cầu tới `PUT /api/documents/X/replace-file` kèm tệp mới "BaoCaoV2.pdf" dung lượng 7MB.
- **THÌ (THEN):** Tệp mới được lưu lên MinIO/S3;
- **VÀ (AND):** **Tệp cũ 5MB trên MinIO/S3 bị tiêu hủy vĩnh viễn ngay lập tức**;
- **VÀ (AND):** Quota cá nhân được bù trừ chuẩn xác: cộng lại 5MB và trừ 7MB (tăng thêm 2MB);
- **VÀ (AND):** Bản ghi `FileMetadata` giữ nguyên 100% (`Title` vẫn là "Báo cáo Q3", `Keywords` vẫn là "tài chính");
- **VÀ (AND):** Hệ thống trả về HTTP `200 OK`.

### Kịch bản 2: Chỉnh sửa Metadata — Giữ nguyên file vật lý
- **Cho trước (GIVEN):** Tài liệu `FileId = X` đang lưu trữ tệp trên S3 với mã băm SHA-256 không đổi.
- **KHI (WHEN):** Chủ sở hữu gửi yêu cầu `PUT /api/documents/X/metadata` để sửa tiêu đề thành "Báo cáo Q3 - Đã chỉnh sửa".
- **THÌ (THEN):** Bảng `FileMetadata` được cập nhật tiêu đề mới;
- **VÀ (AND):** Tệp vật lý trên S3 không bị tải lại, dung lượng Quota giữ nguyên 0 byte thay đổi;
- **VÀ (AND):** Hệ thống trả về HTTP `200 OK`.

### Kịch bản 3: Chia sẻ tài liệu kèm Siêu dữ liệu đầy đủ
- **Cho trước (GIVEN):** Người dùng A chia sẻ tài liệu "NghienCuu.pdf" (kèm Metadata đầy đủ) cho Người dùng B.
- **KHI (WHEN):** Người dùng B mở danh sách tài liệu được chia sẻ (`GET /api/files/shared-with-me`).
- **THÌ (THEN):** Người dùng B nhìn thấy tên tệp, kích thước, và **kèm toàn bộ Siêu dữ liệu**: Tiêu đề, Tác giả A, Đoạn tóm tắt nội dung (`Abstract`), và Danh sách từ khóa;
- **VÀ (AND):** Người dùng B có thể đọc tóm tắt nội dung trước khi quyết định bấm Tải về (Download).

### Kịch bản 4: Cảnh báo sao lưu trước 7 ngày và Tự động xóa vĩnh viễn khi đến hạn
- **Cho trước (GIVEN):** Một tài liệu có hạn dùng `ExpiresAt` còn lại 5 ngày ($\le 7$ ngày) và trường `ExpiryWarningSentAt` đang là `null`.
- **KHI (WHEN):** Tiến trình `FileRetentionMonitoringWorker` thực hiện quét định kỳ hàng giờ.
- **THÌ (THEN):** Hệ thống tạo 1 thông báo In-App gửi tới chủ sở hữu tệp nhắc nhở tài liệu sẽ hết hạn vào ngày `ExpiresAt` và hướng dẫn tải về sao lưu;
- **VÀ (AND):** Đánh dấu `ExpiryWarningSentAt = UtcNow` để không gửi lặp lại.
- **Cho trước (GIVEN):** Tài liệu trên đã bước qua ngày hết hạn (`ExpiresAt <= UtcNow`).
- **KHI (WHEN):** Tiến trình `FileRetentionMonitoringWorker` thực hiện quét định kỳ hàng giờ.
- **THÌ (THEN):** Tệp vật lý trên MinIO/S3 bị xóa sạch vĩnh viễn ngay lập tức;
- **VÀ (AND):** Dung lượng Quota được hoàn trả lại 100% cho người dùng;
- **VÀ (AND):** Bản ghi `FileMetadata` bị xóa và `FileEntry.Lifecycle = FileLifecycle.Purged`;
- **VÀ (AND):** Hệ thống gửi thông báo In-App cho chủ sở hữu biết tệp đã hết hạn lưu trữ và đã được tiêu hủy vĩnh viễn.

---

## 8. Các Hạng Mục Nằm Ngoài Phạm Vi (Out of Scope)

1. **Lưu lịch sử phiên bản tệp cũ (File Versioning):** Khi thay thế file mới, tệp cũ bị tiêu hủy trực tiếp trên S3 để tiết kiệm Quota theo yêu cầu của bạn, không duy trì kho lưu trữ phiên bản lịch sử.
2. **Nộp trực tiếp vào Drive phòng ban (`DepartmentShared`):** Luồng nộp này chỉ áp dụng riêng cho Drive cá nhân (`Personal Drive`). Nếu muốn chuyển vào phòng ban, người dùng sử dụng tính năng *Chuyển / Chia sẻ tới phòng ban* sẵn có.
3. **Trích xuất siêu dữ liệu tự động bằng Trí tuệ Nhân tạo (AI Auto-Extraction):** Không tự động phân tích tệp để đoán tiêu đề hay tóm tắt (dành cho các giai đoạn nâng cấp sau).

---

## 9. Đánh Giá Đối Kháng & Kiểm Tra Rủi Ro (Adversarial Quality Pass)

### 9.1. Phân tích giả định sự cố (Pre-mortem Analysis)
- **Kịch bản sự cố 1:** Khi thay thế file mới, tệp mới đã tải lên S3 nhưng lệnh xóa tệp cũ trên S3 bị lỗi mạng.
  - *Biện pháp ngăn chặn:* Ghi nhận mã `oldStorageKey` vào bảng `OutboxMessage` để Background Worker quét và xóa bù tệp cũ, đảm bảo không bị rò rỉ dung lượng.
- **Kịch bản sự cố 2:** Người nhận chia sẻ cố tình gửi lệnh sửa Metadata của tệp.
  - *Biện pháp ngăn chặn:* API `PUT /api/documents/{id}/metadata` kiểm tra nghiêm ngặt: chỉ duy nhất chủ sở hữu (`OwnerId == CurrentUser.Id`) mới có quyền sửa, người được share chỉ có quyền đọc (`403 Forbidden`).

---

## 10. Khóa Tính Năng (Feature Lock)

```markdown
- Locked scope: Luồng nộp tài liệu 1 bước nguyên tử qua POST /api/documents/upload-with-metadata, Entity FileMetadata, lồng ghép MediatR gọi UploadFileCommand và PermanentDeleteFileCommand với cơ chế bồi hoàn chống file rác, tự động trích xuất Tác giả từ JWT, cấu hình RetentionDays, cảnh báo sao lưu trước 7 ngày và tự động xóa vĩnh viễn khi đến hạn, API thay thế file xóa tệp cũ trên S3 giữ nguyên metadata (PUT /api/documents/{id}/replace-file), API sửa metadata giữ nguyên file (PUT /api/documents/{id}/metadata), chia sẻ kèm siêu dữ liệu đầy đủ, API gia hạn POST /api/files/{id}/extend-retention.
- Deferred work: Trích xuất siêu dữ liệu bằng AI, nộp nhiều tệp đính kèm dạng Bundle, luồng nộp trực tiếp vào phòng ban.
- Change path: /sdd-update --feature=document-submission --artifact=spec --bump=<patch|minor|major> --reason="..."
- Lock boundary: Giới hạn trong phân hệ document-submission và quan hệ 1-1 giữa FileEntry và FileMetadata.
```

---

## 11. Khuyến Nghị Của AI & Đánh Giá Cuối Cùng Của Con Người

### Khuyến nghị của AI (AI Agent Recommendation)
- **Trạng thái khuyến nghị (Recommendation Status):** `PENDING HUMAN REVIEW`
- **Hành động đề xuất (Recommended Action):** Phê duyệt tài liệu `SPEC.md` phiên bản 1.2.0 (Tiếng Việt) đã tích hợp đầy đủ 3 trường hợp: Thay thế file (xóa sạch tệp cũ trên Cloud/S3, giữ metadata), Sửa metadata (giữ file), và Chia sẻ kèm siêu dữ liệu 100%.
- **Quy chuẩn đối chiếu (Review Protocol Reference):** Tuân thủ `.claude/skills/_shared/ai-review-protocol.md`.

### Đánh giá của Con người (Human Final Review)
- **Trạng thái phê duyệt (Review Status):** `PENDING`
- **Người phê duyệt (Reviewer):** `@tech-lead`
- **Quyết định (Decision):** *Chờ phê duyệt*
- **Thời điểm (Timestamp):** *Chưa ghi nhận*
- **Ý kiến đánh giá (Comments):** *Chờ quyết định phê duyệt và khóa Spec từ Tech Lead / Human Reviewer.*

