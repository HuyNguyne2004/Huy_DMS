# Feature Specification: File Upload Subsystem (SPEC.md)

- **Feature Slug:** `file-upload`
- **Module:** `Core Document Management / Storage Subsystem`
- **Version:** `1.2.0`
- **Status:** `PENDING HUMAN REVIEW`
- **Spec Depth Baseline:** `DETAILED`
- **Risk Posture:** `HIGH`
- **Review Route:** `Architecture & Security Review Mandatory`
- **Decision Owner:** Tech Lead & Security Lead (@arch-board)

---

## 1. Context & Goal

### 1.1 Bối cảnh (Context)
Hệ thống Cloud-DMS quản lý tệp tin đa người thuê (Multi-Tenancy) với kiến trúc Clean Architecture & CQRS. Ban đầu, phân hệ tiếp nhận dữ liệu nhị phân qua phương pháp truyền thống (`POST /api/files/upload`), nơi toàn bộ dữ liệu đi qua web server backend trước khi đẩy lên dịch vụ lưu trữ. Phương pháp này gặp giới hạn hiệu năng nghẽn cổ chai (Server-side Streaming I/O Bottleneck), gây tiêu tốn bộ nhớ RAM, CPU và băng thông máy chủ khi xử lý các tệp tin dung lượng lớn (hàng trăm MB tới hàng GB) hoặc khi nhiều người dùng tải tệp đồng thời.

Để giải quyết triệt để vấn đề này mà vẫn đảm bảo tính tương thích ngược 100%, hệ thống mở rộng kiến trúc **Unified Direct-to-Storage Ingestion**:
1. Hỗ trợ tải trực tiếp từ trình duyệt Client tới Cloud Storage (Google Drive qua Resumable Upload URI, Microsoft OneDrive qua Graph `UploadUrl`, và S3/MinIO qua Presigned Multipart Parts).
2. Tái cấu trúc bộ xử lý phiên `MultipartUploadService` để quản lý giữ chỗ Quota nguyên tử, bảo vệ Idempotency, xác thực kiểm chứng tệp tin trên Cloud và kích hoạt Outbox Pattern cho quét mã độc ClamAV ngầm.
3. Hỗ trợ chiến lược **Dual-Upload Client Buttons** trên giao diện Frontend trong giai đoạn thử nghiệm để người dùng có thể đối soát và kiểm chứng tốc độ song song giữa phương pháp Mới và Cũ trước khi hợp nhất.

### 1.2 Mục tiêu (Goal)
- Chuẩn hóa hai luồng xử lý tệp tin song hành:
  - **Luồng 1 (Standard / Legacy Upload):** Nhận `multipart/form-data` qua Backend `POST /api/files/upload`, quét ClamAV đồng bộ và lưu trữ trực tiếp.
  - **Luồng 2 (Unified Direct-to-Storage Upload):** Khởi tạo phiên qua `POST /api/files/upload-sessions`, cấp URL trực tiếp cho Client tải theo chunk 3.2MB lên Cloud, nghiệm thu qua `POST /api/files/upload-sessions/complete`, và quét mã độc ClamAV ngầm qua `DocumentIndexWorker`.
- Đảm bảo tính toàn vẹn dữ liệu, chống tấn công qua tệp tin độc hại, ngăn ngừa rò rỉ dữ liệu hoặc leo quyền chéo tổ chức (Anti-BOLA/IDOR), và loại bỏ hoàn toàn các điều kiện tương tranh (Race Conditions) gây thất thoát hạn mức Quota.
- Cung cấp hợp đồng dữ liệu chuẩn xác (DTOs), mã lỗi định kiểu an toàn (Typed Errors) và quy tắc bồi hoàn giao dịch khi gặp sự cố lưu trữ.

---

## 2. Actors & Permissions

| Actor / Role | Policy / Permissions | Quyền hạn trong luồng Upload |
| :--- | :--- | :--- |
| **Employee (User)** | `file.upload`, `file.read` | Tải lên tệp tin cá nhân hoặc tệp tin thuộc phòng ban của mình (qua cả luồng Standard lẫn Direct Upload). Bị giới hạn bởi Quota cá nhân, Quota phòng ban và Quota Tenant. |
| **DepartmentAdmin** | `file.upload`, `file.read`, `storage.manage` | Tải lên tệp tin vào bất kỳ thư mục nào thuộc phạm vi phòng ban quản lý. |
| **TenantAdmin** | `file.upload`, `file.read`, `file.*`, `storage.manage` | Tải lên tệp tin trên toàn tổ chức (Tenant). |
| **SystemAdmin** | Toàn quyền hệ thống | Quản trị và cấu hình Storage Provider, có thể kiểm tra mọi luồng tải lên. |
| **Unauthenticated / Unknown** | Không có quyền | Bị chặn ngay tại API Gateway / Middleware với mã HTTP `401 Unauthorized` hoặc `403 Forbidden`. |

---

## 3. Functional Requirements (EARS Specifications)

### 3.1 Giao diện & Ranh giới Tiếp nhận HTTP (Interface Boundary - Standard Upload)

- **REQ-FU-01 (Event-driven):** `WHEN` người dùng gửi yêu cầu HTTP `POST /api/files/upload` kèm theo danh sách tệp tin dạng `multipart/form-data`, hệ thống API `SHALL` kiểm tra JWT token và xác thực quyền `file.upload`.
- **REQ-FU-02 (Unwanted):** `IF` yêu cầu không có header xác thực hoặc token không hợp lệ/hết hạn, `THEN` hệ thống `SHALL` từ chối với HTTP `401 Unauthorized`.
- **REQ-FU-03 (Unwanted):** `IF` tài khoản người dùng không có claim/permission `file.upload`, `THEN` hệ thống `SHALL` từ chối với HTTP `403 Forbidden`.
- **REQ-FU-04 (Unwanted):** `IF` tổng kích thước payload vượt quá 100 MB (`RequestSizeLimit`), `THEN` web server `SHALL` ngắt kết nối và trả về mã HTTP `413 Payload Too Large`.
- **REQ-FU-05 (Unwanted):** `IF` danh sách tệp tin đính kèm rỗng (`files == null || files.Count == 0`), `THEN` hệ thống `SHALL` trả về HTTP `400 Bad Request` kèm thông báo lỗi: `"Không tìm thấy tệp tin đính kèm để tải lên."`
- **REQ-FU-06 (Unwanted):** `IF` số lượng tệp tin tải lên trong một request vượt quá 20 tệp (`files.Count > 20`), `THEN` hệ thống `SHALL` từ chối yêu cầu với HTTP `400 Bad Request` kèm thông báo: `"Mỗi lần tải lên chỉ được phép gửi tối đa 20 tệp tin."`
- **REQ-FU-07 (Ubiquitous):** Hệ thống `SHALL` áp dụng rate limiting policy `"upload"` cho endpoint `POST /api/files/upload` để chống tấn công từ chối dịch vụ (DoS / Flooding).

---

### 3.2 Kiểm tra Danh tính, Tổ chức & Thư mục Đích (Authorization & Multi-Tenancy)

- **REQ-FU-08 (Event-driven):** `WHEN` `UploadFileCommandHandler` hoặc `MultipartUploadService` nhận lệnh tải lên, hệ thống `SHALL` trích xuất `UserId` và `TenantId` trực tiếp từ `ICurrentUserService`.
- **REQ-FU-09 (Unwanted):** `IF` `currentUserId` không tồn tại hoặc người dùng không có trong CSDL hoặc `user.IsActive == false`, `THEN` hệ thống `SHALL` trả về lỗi: `"Người dùng hiện tại không hợp lệ hoặc đã bị vô hiệu hóa."`
- **REQ-FU-10 (Unwanted):** `IF` `currentTenantId` không tồn tại hoặc tổ chức tương ứng có `tenant.IsActive == false`, `THEN` hệ thống `SHALL` trả về lỗi: `"Tổ chức/Tenant không tồn tại hoặc đã bị khóa/vô hiệu hóa."`
- **REQ-FU-11 (Unwanted):** `IF` command chứa `UserIdOverride` khác với `currentUserId`, hoặc `TenantIdOverride` khác với `currentTenantId`, hoặc `StorageProviderIdOverride` trái phép, `THEN` hệ thống `SHALL`:
  1. Ghi ngay bản ghi cảnh báo an ninh vào `AuditLog` với `Action = "SecurityTamperingAttempt"`.
  2. Từ chối yêu cầu với lỗi: `"Phát hiện hành vi thay đổi danh tính/tổ chức trái phép."`
- **REQ-FU-12 (Event-driven):** `WHEN` yêu cầu tải lên có truyền `FolderId` (`request.FolderId.HasValue`), hệ thống `SHALL` truy vấn bản ghi `Folder` trong CSDL.
- **REQ-FU-13 (Unwanted):** `IF` thư mục đích không tồn tại, hoặc `folder.TenantId != tenant.Id`, hoặc thư mục thuộc phòng ban khác mà người dùng không có quyền truy cập, `THEN` hệ thống `SHALL` từ chối tải lên với lỗi: `"Thư mục đích không tồn tại hoặc bạn không có quyền truy cập."` (Chống lỗ hổng BOLA/IDOR).

---

### 3.3 Kiểm tra Định dạng & Tính Hợp Lệ của Tệp Tin (File Validation)

- **REQ-FU-14 (Unwanted):** `IF` tệp tin có kích thước bằng 0 (`item.Length == 0`), `THEN` hệ thống `SHALL` bỏ qua hoặc ghi nhận lỗi tệp tin rỗng vào danh sách `Failed`.
- **REQ-FU-15 (Unwanted):** `IF` phần mở rộng của tệp tin thuộc danh sách cấm (`.exe`, `.bat`, `.cmd`, `.sh`, `.php`, `.vbs`, `.js`, `.ps1`, `.msi`, `.dll`, `.jar`, `.com`, `.pif`, `.scr`, `.hta`, `.jsp`, `.aspx`, `.cgi`, `.config`) HOẶC không thuộc danh sách loại tệp được cấu hình cho Tenant, `THEN` hệ thống `SHALL` từ chối tệp tin và thêm vào danh sách `Failed` với thông báo: `"Tệp tin '{FileName}' có định dạng không được phép tải lên hệ thống vì lý do bảo mật."`
- **REQ-FU-16 (Ubiquitous):** Hệ thống `SHALL` làm sạch tên tệp tin (`FileName`), loại bỏ ký tự điều khiển, ký tự nguy hiểm (`../`, `..\`) và mã độc kịch bản (XSS payload) trước khi lưu vào CSDL và Cloud Storage.

---

### 3.4 Kiểm soát Hạn Mức Dung Lượng (3-Tier Quota & Concurrency Safety)

- **REQ-FU-17 (Event-driven):** `WHEN` kiểm tra dung lượng cho tệp tin có kích thước `request.FileSize`, hệ thống `SHALL` kiểm tra tuần tự:
  1. Hạn mức Tenant: `tenant.StorageUsedBytes + request.FileSize <= tenant.StorageQuotaBytes`.
  2. Hạn mức User: `userQuota == null || userQuota.UsedBytes + request.FileSize <= userQuota.QuotaBytes`.
  3. Dung lượng Cloud Provider: `provider.TotalCapacityBytes == 0 || provider.UsedCapacityBytes + request.FileSize <= provider.TotalCapacityBytes`.
- **REQ-FU-18 (Unwanted):** `IF` bất kỳ hạn mức nào bị vượt quá, `THEN` hệ thống `SHALL` từ chối tải lên và ghi nhận lỗi vào danh sách `Failed` với chi tiết dung lượng cụ thể.
- **REQ-FU-19 (Ubiquitous):** Hệ thống `SHALL` thực hiện cập nhật dung lượng `StorageUsedBytes` và lưu `FileEntry` trong môi trường bảo đảm tính nhất quán (Row Version / Concurrency Token / Database Transaction) để ngăn chặn tình trạng thất thoát Quota do race condition khi nhiều tệp tin được tải lên đồng thời.

---

### 3.5 Quét Mã Độc Thời Gian Thực (ClamAV TCP Stream & Fail-Closed - Standard Upload)

- **REQ-FU-20 (Event-driven):** `WHEN` bắt đầu kiểm tra nội dung tệp tin trong luồng Standard Upload, hệ thống `SHALL` truyền trực tiếp `FileStream` qua socket TCP tới ClamAV daemon bằng giao thức `zINSTREAM`.
- **REQ-FU-21 (Unwanted):** `IF` ClamAV phản hồi phát hiện mã độc (`scanResult.IsInfected == true`), `THEN` hệ thống `SHALL`:
  1. Hủy ngay lập tức luồng tải lên của tệp tin đó.
  2. Ghi bản ghi `AuditLog` với `Action = "VirusDetected"`, kèm tên mối đe dọa `ThreatName` và `FileName`.
  3. Thêm tệp tin vào danh sách `Failed` với thông báo: `"Phát hiện mã độc trong tệp tin: {ThreatName}! Quá trình tải lên đã bị chặn."`
- **REQ-FU-22 (State-driven):** `WHILE` hệ thống đang vận hành trên môi trường Non-Development (Staging / Production), `IF` ClamAV daemon bị mất kết nối, quá hạn timeout hoặc bị vô hiệu hóa trong cấu hình, `THEN` hệ thống `SHALL` thực thi chính sách **Fail-Closed** (từ chối tải lên vì lý do an toàn bảo mật, cấm không cho phép bypass).
- **REQ-FU-23 (State-driven):** `WHILE` hệ thống đang vận hành trên môi trường Development (`IHostEnvironment.IsDevelopment()`), `IF` ClamAV không khả dụng, hệ thống `SHALL` ghi log cảnh báo và cho phép đi tiếp nhằm phục vụ thử nghiệm cục bộ.

---

### 3.6 Băm Toàn Vẹn & Lưu Trữ Đa Đám Mây (SHA-256 & Multi-Cloud Routing)

- **REQ-FU-24 (Ubiquitous):** Hệ thống `SHALL` tính toán mã băm SHA-256 từ luồng nhị phân của tệp tin và lưu trữ chuỗi Hex 64 ký tự vào thuộc tính `FileEntry.Hash`.
- **REQ-FU-25 (Event-driven):** `WHEN` các bước kiểm tra hợp lệ, hệ thống `SHALL` khởi tạo `IStorageService` qua `IStorageServiceFactory` dựa trên nhà cung cấp lưu trữ của Tenant (`tenant.StorageProvider`).
- **REQ-FU-26 (Ubiquitous):** Thông tin cấu hình nhạy cảm của Cloud Storage Provider (`ConfigEncrypted`) `SHALL` được giải mã bằng `IAesEncryptionService` (AES-256) trong bộ nhớ, không được log ra file hoặc console.
- **REQ-FU-27 (Event-driven):** `WHEN` tải lên Local Disk, hệ thống `SHALL` tạo khóa lưu trữ an toàn chống Path Traversal (`{Guid}_{SafeFileName}`) và kiểm tra đường dẫn đích nằm hoàn toàn trong thư mục cơ sở (`_basePath`).
- **REQ-FU-28 (Event-driven):** `WHEN` tải lên Google Drive hoặc OneDrive, hệ thống `SHALL` truyền stream tệp tin lên API chính thống qua SDK tương ứng và nhận về `StorageKey` đại diện cho ID tệp tin trên đám mây.

---

### 3.7 Nguyên Tắc Nguyên Khối & Bồi Hoàn (Atomic Persistence & Compensation)

- **REQ-FU-29 (Event-driven):** `WHEN` lưu trữ trên Cloud hoàn tất, hệ thống `SHALL` tạo bản ghi `FileEntry`, cộng dung lượng sử dụng cho `Tenant`, `Department`, `StorageProvider`, `UserStorageQuota`, tạo `AuditLog` với `Action = "Upload"` và gọi `_context.SaveChangesAsync()`.
- **REQ-FU-30 (Unwanted):** `IF` quá trình ghi vào CSDL thất bại sau khi tệp tin đã được lưu lên Cloud Provider, `THEN` hệ thống `SHALL` kích hoạt cơ chế bồi hoàn (Compensating Transaction): gọi `storageService.DeleteFileAsync(storageKey)` để dọn dẹp file vật lý, ngăn chặn hoàn toàn tệp tin mồ côi (Ghost / Orphan Files).

---

### 3.8 Xử Lý Tải Lên Hàng Loạt (Batch Upload Isolation)

- **REQ-FU-31 (Ubiquitous):** Trong một lượt gửi tải lên nhiều tệp tin (`List<IFormFile>`), nếu một tệp tin bị thất bại (do virus, do sai định dạng hoặc do dung lượng), hệ thống `SHALL NOT` làm gián đoạn hoặc hủy bỏ các tệp tin hợp lệ khác trong cùng lô tải lên.
- **REQ-FU-32 (Event-driven):** `WHEN` toàn bộ danh sách tệp tin được xử lý xong, API `SHALL` trả về mã HTTP `200 OK` kèm theo DTO `MultipleFileUploadResultDto` chứa danh sách đầy đủ các tệp tin thành công (`Uploaded`) và các tệp tin thất bại kèm lý do cụ thể (`Failed`).

---

### 3.9 Khởi Tạo Phiên Tải Lên Trực Tiếp (Unified Direct-to-Storage Session Initialization)

- **REQ-FU-33 (Event-driven):** `WHEN` người dùng gửi yêu cầu HTTP `POST /api/files/upload-sessions` (`BeginMultipartUploadCommand`) chứa `FileName`, `SizeBytes`, `ContentType`, và tùy chọn `FolderId`, hệ thống `SHALL` xác thực quyền hạn `file.upload`, kiểm tra định dạng tên tệp, và gọi `UploadQuota.ReserveAsync` để giữ chỗ dung lượng nguyên tử trên CSDL.
- **REQ-FU-34 (State-driven):**
  - `IF` Cloud Storage Provider của Tenant là `GoogleDrive`, hệ thống `SHALL` gọi `GoogleDriveStorageService.CreateResumableSessionAsync` tạo phiên Resumable Upload tại Google API v3 và trả về `DirectUploadUrl`.
  - `IF` Cloud Storage Provider của Tenant là `OneDrive`, hệ thống `SHALL` gọi `OneDriveStorageService.CreateUploadSessionUrlAsync` tạo phiên Microsoft Graph `UploadSession` và trả về `DirectUploadUrl`.
  - `IF` Cloud Storage Provider của Tenant là `S3` hoặc `MinIO`, hệ thống `SHALL` gọi S3 `CreateMultipartUpload` và trả về `UploadId`.
- **REQ-FU-35 (Ubiquitous):** Hệ thống `SHALL` lưu bản ghi `FileUploadSession` với `Status = "Pending"`, hạn sử dụng 1 giờ, và phản hồi DTO `MultipartUploadSessionDto` chứa `SessionId`, `FileId`, `Protocol` (`"ResumableUri"` hoặc `"S3Multipart"`), `DirectUploadUrl`, và `RecommendedChunkSizeBytes = 33554432` (3.2 MB).

---

### 3.10 Truyền Tải Phân Đoạn Trực Tiếp Từ Trình Duyệt (Client-to-Storage Chunk Streaming)

- **REQ-FU-36 (Event-driven):** `WHEN` nhận được phiên có `Protocol == "ResumableUri"`, Client trình duyệt `SHALL` phân chia nhị phân tệp tin thành các đoạn chunk (mặc định 3.2 MB) và gửi trực tiếp bằng HTTP `PUT` tới `DirectUploadUrl` kèm header `Content-Range: bytes {start}-{end}/{total}` mà không đi qua máy chủ Backend.
- **REQ-FU-37 (Event-driven):** `WHEN` nhận được phiên có `Protocol == "S3Multipart"`, Client trình duyệt `SHALL` gọi `POST /api/files/upload-sessions/presign-part` để nhận URL ký sẵn cho từng PartNumber, sau đó gửi HTTP `PUT` dữ liệu part trực tiếp tới S3/MinIO.
- **REQ-FU-38 (Ubiquitous):** Client trình duyệt `SHALL` hỗ trợ cơ chế retry lũy thừa (Exponential Backoff) nếu gặp lỗi mạng tạm thời hoặc mã phản hồi `5xx` từ Cloud API trong quá trình tải chunk.

---

### 3.11 Nghiệm Thu & Quyết Toán Phiên Tải Lên Trực Tiếp (Direct Session Completion & Reconciliation)

- **REQ-FU-39 (Event-driven):** `WHEN` toàn bộ các đoạn chunk đã tải lên Cloud hoàn tất, Client `SHALL` gửi yêu cầu HTTP `POST /api/files/upload-sessions/complete` (`CompleteMultipartUploadCommand`) chứa `SessionId` kèm theo `ExternalCloudFileId` (với Google Drive / OneDrive) HOẶC danh sách `Parts` (với S3/MinIO).
- **REQ-FU-40 (Event-driven):** Hệ thống `SHALL` gọi `storage.InspectAsync` tới Cloud Storage API để xác thực tệp tin thực sự tồn tại trên đám mây và kiểm chứng kích thước byte thực tế (`inspectedSize`).
- **REQ-FU-41 (Ubiquitous):** Hệ thống `SHALL` thực hiện lưu trữ trong một CSDL Transaction nguyên tử:
  1. Tạo bản ghi `FileEntry` và `FileContentVersion` với `ScanStatus = FileScanStatus.Pending` (tệp tin được đánh dấu đang chờ kiểm định an toàn ngầm).
  2. Cập nhật `FileUploadSession` thành `Completed`.
  3. Quyết toán hạn mức Quota: Nếu kích thước thực tế nhỏ hơn kích thước giữ chỗ ban đầu (`inspectedSize < session.ReservedBytes`), hệ thống `SHALL` gọi `UploadQuota.ReleaseAsync` để hoàn trả phần dung lượng chênh lệch thừa cho User và Tenant.
  4. Tạo bản ghi `DocumentOutboxMessage` với `Type = "DocumentCreated"` để kích hoạt worker quét mã độc nền.

---

### 3.12 Kiểm Tra An Toàn Bất Đồng Bộ & Mở Khóa Tệp Tin (Async Security Scan & Unlock)

- **REQ-FU-42 (Event-driven):** `WHEN` `DocumentIndexWorker` tiếp nhận thông điệp Outbox `DocumentCreated` trong hàng đợi ngầm, worker `SHALL` tải luồng stream của tệp tin từ Cloud Provider qua mạng nội bộ, truyền vào ClamAV TCP Stream để quét mã độc và tính toán mã băm SHA-256.
- **REQ-FU-43 (State-driven):**
  - `IF` tệp tin sạch (Clean), worker `SHALL` cập nhật `FileEntry.ScanStatus = Clean`, cập nhật `FileEntry.Hash = sha256Hex`, và mở khóa tệp tin cho phép người dùng tải xuống hoặc chia sẻ.
  - `IF` tệp tin nhiễm mã độc (Infected), worker `SHALL` lập tức gọi `storage.DeleteFileAsync` để tiêu hủy tệp tin vật lý trên Cloud, cập nhật `FileEntry.ScanStatus = Infected`, và ghi bản ghi `AuditLog` cảnh báo an ninh nguy cấp.

---

### 3.13 Giao Diện Người Dùng & Chiến Lược Hai Nút Tải Lên (Frontend Dual-Upload Strategy)

- **REQ-FU-44 (Ubiquitous):** Trong giai đoạn thử nghiệm và đối soát hiệu năng, giao diện Client tại mọi màn hình tải tệp (User Drive cá nhân, Quản trị phòng ban, Quản trị Tenant Storage) `SHALL` hiển thị đồng thời hai phương thức lựa chọn trực quan:
  1. **Nút "Tải lên Cloud (Direct)" [Mới]:** Styled gradient xanh nổi bật, icon `UploadCloud`, nhãn badge `Mới`. Kích hoạt luồng Direct-to-Storage Cloud Upload qua `POST /api/files/upload-sessions`.
  2. **Nút "Tải qua Server" [Truyền thống]:** Styled màu trung tính, icon `Server`. Kích hoạt luồng tải qua backend `POST /api/files/upload`.
- **REQ-FU-45 (State-driven):** `WHILE` tệp tin đang được tải lên qua luồng Direct Upload, giao diện người dùng `SHALL` cập nhật thanh tiến trình theo tỷ lệ phần trăm thực tế dựa trên các chunk 3.2MB đã gửi thành công tới Cloud.
- **REQ-FU-46 (Ubiquitous):** Khi giai đoạn thử nghiệm hoàn tất và được phê duyệt chính thức, hệ thống `SHALL` cho phép cấu hình gộp hai nút về một nút tải lên duy nhất tự động điều hướng luồng tối ưu theo loại Cloud Storage của Tenant.

---

## 4. Non-Functional Requirements (NFR)

- **NFR-SEC-01 (Security - Zero Secrets):** Không hardcode JWT Secret, mật khẩu SMTP hay OAuth Client Secrets trong file cấu hình git-tracked. Mọi bí mật phải nạp qua Environment Variables.
- **NFR-SEC-02 (Security - Anti-IDOR):** Mọi tài nguyên (`FolderId`, `TenantId`, `UserId`, `SessionId`) đều phải được kiểm tra ràng buộc sở hữu trước khi thực hiện thao tác.
- **NFR-SEC-03 (Security - Presigned Session Isolation):** URL tải lên trực tiếp (`DirectUploadUrl`) và các S3 Presigned URLs chỉ có thời hạn hiệu lực tối đa 60 phút (`ExpiresAt`). Hết thời gian này, worker `MultipartUploadRecoveryWorker` sẽ tự động dọn dẹp và hoàn trả Quota đã giữ chỗ.
- **NFR-PERF-01 (Performance - Buffer Size):** Trong luồng Standard Upload, stream dữ liệu không được nạp toàn bộ vào RAM dưới dạng `byte[]` mà phải đọc/ghi theo chunk stream (buffer 8192 bytes) để đảm bảo bộ nhớ máy chủ ổn định.
- **NFR-PERF-02 (Performance - Direct Ingestion Scalability):** Trong luồng Direct Upload, 0 byte dữ liệu nhị phân của tệp tin đi qua CPU/RAM của máy chủ Web Backend trong quá trình truyền tải, loại bỏ hoàn toàn hiện tượng nghẽn I/O khi người dùng tải tệp tin dung lượng lớn.
- **NFR-REL-01 (Reliability):** Thời gian chờ kết nối ClamAV daemon tối đa 3 giây; nếu quá hạn, chuyển sang xử lý lỗi Fail-Closed hoặc Fail-Safe tùy môi trường.

---

## 5. Data Contracts & Typed Errors

### 5.1 Command & DTOs

#### Standard Upload Contracts
```csharp
public record UploadFileCommand : IRequest<Result<FileEntryDto>>
{
    public required Stream FileStream { get; init; }
    public required string FileName { get; init; }
    public required string ContentType { get; init; }
    public required long FileSize { get; init; }
    public Guid? FolderId { get; init; }
    public Guid? TenantIdOverride { get; init; }
    public Guid? UserIdOverride { get; init; }
    public Guid? StorageProviderIdOverride { get; init; }
}

public class MultipleFileUploadResultDto
{
    public List<FileEntryDto> Uploaded { get; set; } = new();
    public List<FileUploadFailureDto> Failed { get; set; } = new();
}

public class FileUploadFailureDto
{
    public string FileName { get; set; } = string.Empty;
    public long FileSize { get; set; }
    public string Error { get; set; } = string.Empty;
}
```

#### Unified Direct-to-Storage Upload Contracts
```csharp
public sealed record BeginMultipartUploadCommand(
    string FileName,
    long SizeBytes,
    string ContentType,
    Guid? FolderId = null,
    string? ChecksumSha256 = null,
    string? IdempotencyKey = null
) : MediatR.IRequest<MultipartUploadSessionDto>;

public sealed record MultipartUploadSessionDto(
    Guid SessionId,
    Guid FileId,
    long DocumentVersion,
    DateTimeOffset ExpiresAt,
    long ReservedBytes,
    string Protocol = "S3Multipart", // "S3Multipart" | "ResumableUri"
    string? DirectUploadUrl = null,
    int RecommendedChunkSizeBytes = 33554432 // 3.2 MB
);

public sealed record CompleteMultipartUploadCommand(
    Guid SessionId,
    IReadOnlyList<MultipartPart>? Parts = null,
    string? ExternalCloudFileId = null
) : MediatR.IRequest<MultipartCompletionDto>;

public sealed record MultipartCompletionDto(
    Guid FileId,
    long DocumentVersion,
    string StorageKey,
    long FinalSizeBytes,
    string Status // "PendingScan" | "Available"
);

public sealed record PresignPartUploadCommand(
    Guid SessionId,
    int PartNumber
) : MediatR.IRequest<PresignedPartDto>;

public sealed record AbortMultipartUploadCommand(
    Guid SessionId
) : MediatR.IRequest<Unit>;
```

---

### 5.2 Error Codes & Standard Messages

| Error Code | Mô tả | HTTP Mapping |
| :--- | :--- | :--- |
| `NO_FILES_ATTACHED` | Không tìm thấy tệp tin đính kèm | 400 Bad Request |
| `BATCH_SIZE_EXCEEDED` | Vượt quá 20 tệp tin trên một lượt gửi | 400 Bad Request |
| `FILE_SIZE_EXCEEDED` | Tệp tin vượt quá 100 MB (với Standard Upload) | 413 Payload Too Large |
| `INVALID_EXTENSION` | Tệp tin có phần mở rộng bị cấm | Ghi nhận vào DTO `Failed` / 400 |
| `UNAUTHORIZED_FOLDER` | Thư mục đích không tồn tại hoặc không thuộc quyền sở hữu | Ghi nhận vào DTO `Failed` / 403 |
| `QUOTA_EXCEEDED` | Hết dung lượng Tenant, User hoặc Cloud Provider | Ghi nhận vào DTO `Failed` / 400 |
| `VIRUS_DETECTED` | Phát hiện mã độc trong tệp tin (ClamAV) | Ghi nhận vào DTO `Failed` / 400 |
| `SCAN_UNAVAILABLE` | Dịch vụ quét virus không phản hồi (Fail-Closed) | Ghi nhận vào DTO `Failed` / 503 |
| `TAMPERING_DETECTED` | Phát hiện thay đổi Tenant/User/Provider ID bất hợp pháp | 400 Bad Request |
| `UPLOAD_SESSION_NOT_FOUND` | Không tìm thấy phiên tải lên hoặc phiên đã bị hủy | 404 Not Found |
| `SESSION_EXPIRED` | Phiên tải lên trực tiếp đã quá hạn 1 giờ | 410 Gone |
| `CLOUD_OBJECT_INSPECTION_FAILED` | Không thể kiểm chứng tệp tin trên Cloud sau khi tải lên | 422 Unprocessable Entity |
| `STORAGE_RESERVATION_CONFLICT` | Tranh chấp giữ chỗ dung lượng khi nhiều phiên đồng thời | 409 Conflict |

---

## 6. Definition of Done (DoD)

- [x] Đặc tả đầy đủ các yêu cầu chức năng theo cú pháp chuẩn EARS cho cả luồng Standard Upload và Unified Direct Upload.
- [x] Phân định ranh giới Clean Architecture rõ ràng giữa Controller, Command Handler, Storage Adapters và Background Workers.
- [x] Thiết lập đầy đủ các Invariants bảo mật: Anti-BOLA cho `FolderId`, kiểm soát Quota 3 tầng, ClamAV fail-closed, SHA-256 integrity, và cơ chế dọn dẹp bồi hoàn file rác trên Cloud.
- [x] Đặc tả chi tiết cơ chế phân đoạn Resumable Session (Google Drive / OneDrive) và S3 Multipart Parts.
- [x] Đặc tả chiến lược kiểm thử giao diện Frontend với 2 nút bấm riêng biệt ("Tải lên Cloud (Direct)" và "Tải qua Server").
- [x] Xác định rõ ràng hợp đồng lỗi (Typed Error Schema) và DTO phản hồi đồng bộ giữa Backend và Frontend.

---

## 7. Change Impact Record

- **Changed intent, requirement, architecture, or task assumption:** Bổ sung đặc tả hệ thống Unified Direct-to-Storage Ingestion (REQ-FU-33 đến REQ-FU-46) cho Google Drive, Microsoft OneDrive và S3/MinIO; đồng bộ hóa các contracts DTO của `MultipartUploadService` và chiến lược 2 nút bấm trên giao diện Client trong giai đoạn thử nghiệm.
- **Feature Lock boundary affected:** Mở rộng phạm vi phân hệ lưu trữ, tương thích ngược 100% với luồng Standard Upload `POST /api/files/upload`.
- **Material state-change classification:** `api-contract-extension`, `storage-adapter-extension`, `frontend-ui-dual-button-strategy`.
- **Downstream artifacts invalidated:** `SPEC.md` bumped to `1.2.0`; `PLAN.md` và `TASKS.md` đã có kế hoạch thực thi đồng bộ (`DIRECT_STORAGE_PLAN.md` & `DIRECT_STORAGE_TASKS.md`).
- **Required trace, test, and sync actions:** Kiểm thử backend (`dotnet test tests/CleanArchCqrs.Tests` - 73/73 tests pass), kiểm thử frontend (`npx tsc --noEmit` - 0 errors).
- **Review follow-up:** Yêu cầu Tech Lead / Architecture Reviewer xác nhận trạng thái `APPROVED & LOCKED` cho phiên bản 1.2.0.

---

## 8. AI Recommendation & Human Review

### AI Agent Recommendation
- **Status:** `PENDING HUMAN REVIEW`
- **Assessment:** Đặc tả kỹ thuật `SPEC.md` đã được nâng cấp lên v1.2.0, đồng bộ hóa 100% với mã nguồn Backend (.NET 8 Clean Architecture CQRS) và Frontend (React/Vite TypeScript) đã triển khai. Các yêu cầu chức năng mới từ REQ-FU-33 đến REQ-FU-46 tuân thủ nghiêm ngặt chuẩn cú pháp EARS, bảo toàn tính nhất quán hạn mức Quota và an ninh hệ thống.
- **Risk:** High (Core storage ingestion subsystem handling direct cloud credentials and external streams).
- **Next Command for Human Reviewer:**
  ```text
  /sdd-review --feature=files/upload --artifact=spec --status=APPROVED --reviewer="Tech Lead" --decision="Approved unified direct upload spec v1.2.0" --follow-up="/add-execute"
  ```

### Human Final Review
- **Reviewer:** PENDING HUMAN REVIEW
- **Decision:** PENDING HUMAN REVIEW
- **Timestamp:** PENDING HUMAN REVIEW
