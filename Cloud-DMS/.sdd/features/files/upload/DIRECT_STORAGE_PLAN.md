# SDD Phase 2: Architecture Planning — Unified Direct-to-Storage Ingestion (S3, Google Drive, OneDrive)

- **Feature Slug:** `files/upload-direct-cloud`
- **Module:** `Core Document Management / Multi-Cloud Storage Subsystem`
- **Version:** `1.2.0`
- **Status:** `PENDING HUMAN REVIEW`
- **Spec Reference:** `SPEC.md` (v1.0.0 — `DETAILED`) & Performance Remediation (`[IO] SERVER-SIDE STREAMING`)
- **Core Pattern:** Unified Multipart & Direct Ingestion via Existing `MultipartUploadService`
- **Spec Depth Baseline:** `DETAILED`
- **Risk Posture:** `HIGH`
- **Review Route:** `Architecture & Security Review Mandatory`
- **Decision Owner:** Tech Lead & Security Lead (@arch-board)

---

## 1. Architectural Approach (Tái Sử Dụng & Mở Rộng Kiến Trúc Sẵn Có)

Thay vì tạo các Command/Service mới gây trùng lặp mã nguồn (DRY Violation), kế hoạch này **tái cấu trúc và tổng quát hóa chính `MultipartUploadService.cs`** — nơi đã có sẵn toàn bộ cơ chế quản lý giao dịch phân tán, giữ chỗ Quota nguyên tử, bảo vệ Idempotency-Key và Outbox Pattern:

1. **Tổng quát hóa giao thức phiên tải lên (`Unified Ingestion Protocol`):**
   - Mở rộng bảng `FileUploadSessions` và `MultipartUploadSessionDto` để hỗ trợ 2 giao thức tải lên:
     - **`S3Multipart`:** Áp dụng cho S3/MinIO (cấp link theo PartNumber, nghiệm thu bằng danh sách ETag).
     - **`ResumableUri`:** Áp dụng cho Google Drive (Resumable Upload URI) và Microsoft OneDrive (Graph `UploadUrl`). Link tải trực tiếp được cấp ngay từ lệnh `BeginAsync`.
2. **Cầu nối lưu trữ đa đám mây (`Storage Provider Abstraction`):**
   - Mở rộng `IStorageService` / `IMultipartObjectStorage` để `GoogleDriveStorageService` và `OneDriveStorageService` có thể sinh `Resumable Session URI` từ thông tin chứng thực (Service Account / OAuth2 Token) trong `BeginAsync`.
3. **Giữ nguyên 100% luồng Giao dịch CSDL & Quota ([Dòng 268–367 trong MultipartUploadService](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Application/Features/Files/Commands/BeginMultipartUpload/MultipartUploadService.cs#L268)):**
   - Quá trình giữ chỗ dung lượng (`UploadQuota.ReserveAsync`) và hoàn trả dung lượng thừa (`UploadQuota.ReleaseAsync`) được tái sử dụng nguyên vẹn.
   - Trong `CompleteAsync`: Với S3 thì ghép ETag, với Google/OneDrive thì đối soát `CloudFileId` qua `storage.InspectAsync`. Toàn bộ khối Transaction lưu `FileEntry`, `FileContentVersion` (với `ScanStatus = Pending`) và sinh `DocumentOutboxMessage` giữ nguyên 100%.
4. **Giữ nguyên 100% Background Workers:**
   - [DocumentIndexWorker.cs](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Infrastructure/Workers/DocumentIndexWorker.cs): Tiếp tục tự động quét mã độc ClamAV ngầm và mở khóa file khi sạch sẽ.
   - [MultipartUploadRecoveryWorker.cs](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Infrastructure/Workers/MultipartUploadRecoveryWorker.cs): Tiếp tục quét dọn các phiên treo quá hạn.

---

## 2. REQ-to-Component Mapping

| Requirement / Mục tiêu | Mô tả kỹ thuật | Thành phần phụ trách | Lớp kiến trúc | File Path |
| :--- | :--- | :--- | :--- | :--- |
| **REQ-DS-01 (Unified Begin)** | Tháo bỏ ràng buộc `Type == S3`, sinh Resumable URI cho Google/OneDrive | `MultipartUploadService.BeginAsync` | Application Layer | `src/CleanArchCqrs.Application/Features/Files/Commands/BeginMultipartUpload/MultipartUploadService.cs` |
| **REQ-DS-02 (Google Resumable)** | Triển khai phương thức tạo Google Resumable Session URI | `GoogleDriveStorageService` | Infrastructure | `src/CleanArchCqrs.Infrastructure/Services/Storage/GoogleDriveStorageService.cs` |
| **REQ-DS-03 (OneDrive Session)** | Tận dụng Graph `CreateUploadSession` trả về `UploadUrl` | `OneDriveStorageService` | Infrastructure | `src/CleanArchCqrs.Infrastructure/Services/Storage/OneDriveStorageService.cs` |
| **REQ-DS-04 (Unified Complete)** | Nhận `ExternalCloudFileId` cho Google/OneDrive, tái sử dụng Transaction | `MultipartUploadService.CompleteAsync` | Application Layer | `src/CleanArchCqrs.Application/Features/Files/Commands/BeginMultipartUpload/MultipartUploadService.cs` |
| **REQ-DS-05 (Unified API)** | Giữ nguyên controller routes `/api/files/upload-sessions/*` | `FilesController` | Interface Layer | `src/CleanArchCqrs.API/Controllers/FilesController.cs` |
| **REQ-DS-06 (Client Driver)** | Frontend gửi chunk 3.2MB trực tiếp lên Google/OneDrive/S3 | `CloudDirectUploader.ts` | Frontend (Client) | `frontend/src/services/upload/CloudDirectUploader.ts` |
| **REQ-DS-07 (Async Virus Scan)** | Background worker tải ngầm từ Cloud, quét ClamAV, mở khóa file | `DocumentIndexProcessor` | Infrastructure | `src/CleanArchCqrs.Infrastructure/Search/DocumentIndexProcessor.cs` |

---

## 3. Data Flow Chi Tiết (Tái Sử Dụng Endpoints Sẵn Có)

```mermaid
sequenceDiagram
    autonumber
    actor Client as Frontend Client (Trình duyệt)
    participant Ctrl as FilesController (POST /upload-sessions)
    participant Svc as MultipartUploadService
    participant Cloud as S3 / Google Drive / OneDrive
    participant DB as MySQL Database
    participant Worker as DocumentIndexWorker (Background)

    Note over Client,Ctrl: 1. KHỞI TẠO PHIÊN (Dùng chung POST /api/files/upload-sessions)
    Client->>Ctrl: POST /upload-sessions (FileName, SizeBytes, FolderId)
    Ctrl->>Svc: BeginAsync(BeginMultipartUploadCommand)
    Svc->>DB: Atomic Reserve Quota (UploadQuota.ReserveAsync)
    alt Provider == S3 / MinIO
        Svc->>Cloud: S3 CreateMultipartUpload -> Nhận UploadId
        Svc-->>Client: DTO (Protocol: "S3Multipart", UploadId)
    else Provider == Google Drive / OneDrive
        Svc->>Cloud: Tạo Resumable Session / Graph UploadSession
        Cloud-->>Svc: Trả về DirectUploadUrl
        Svc-->>Client: DTO (Protocol: "ResumableUri", DirectUploadUrl, ChunkSize: 3.2MB)
    end

    Note over Client,Cloud: 2. TẢI TRỰC TIẾP TỪ TRÌNH DUYỆT (0 Byte qua Backend)
    alt Nếu Protocol == "S3Multipart"
        Client->>Ctrl: POST /presign-part -> Lấy URL từng part -> PUT S3
    else Nếu Protocol == "ResumableUri" (Google / OneDrive)
        loop Từng Chunk 3.2MB
            Client->>Cloud: PUT [DirectUploadUrl] (Header Content-Range: bytes x-y/total)
            Cloud-->>Client: 200/202 Accepted
        end
        Cloud-->>Client: 201 Created (Trả về Google/OneDrive FileId)
    end

    Note over Client,DB: 3. NGHIỆM THU (Dùng chung POST /api/files/upload-sessions/complete)
    Client->>Ctrl: POST /upload-sessions/complete (SessionId, Parts [S3] HOẶC CloudFileId [Google/OneDrive])
    Ctrl->>Svc: CompleteAsync(CompleteMultipartUploadCommand)
    Svc->>Cloud: InspectAsync(ObjectKey / CloudFileId) -> Xác thực Size thực tế
    Svc->>DB: Transaction TÁI SỬ DỤNG: Cập nhật FileEntry (ScanStatus = "Pending") & Outbox Message
    Svc-->>Client: 200 OK (Thành công, chuyển sang kiểm định an toàn ngầm)

    Note over DB,Worker: 4. QUÉT MÃ ĐỘC NGẦM (DocumentIndexWorker tự động xử lý)
    Worker->>DB: Đọc Outbox Message (DocumentCreated)
    Worker->>Cloud: DownloadFileAsync(ObjectKey) [Mạng nội bộ]
    Worker->>Worker: Quét ClamAV TCP Stream & Tính SHA-256
    alt File Sạch (Clean)
        Worker->>DB: Cập nhật FileEntry (ScanStatus = "Clean", Hash) -> MỞ KHÓA
    else File Nhiễm Mã Độc (Infected)
        Worker->>Cloud: DeleteFileAsync(ObjectKey) -> Tiêu hủy trên Cloud
        Worker->>DB: Cập nhật ScanStatus = "Infected", Ghi AuditLog
    end
```

---

## 4. Kế Hoạch Chỉnh Sửa Mã Nguồn (Refactoring Plan)

### Task 1: Mở rộng DTOs và Contracts trong `MultipartUploadService.cs`
- Thêm trường vào `MultipartUploadSessionDto`:
  ```csharp
  public sealed record MultipartUploadSessionDto(
      Guid SessionId, 
      Guid FileId, 
      long DocumentVersion,
      DateTimeOffset ExpiresAt, 
      long ReservedBytes,
      string Protocol = "S3Multipart",
      string? DirectUploadUrl = null,
      int RecommendedChunkSizeBytes = 33554432 // 3.2MB
  );
  ```
- Thêm trường vào `CompleteMultipartUploadCommand`:
  ```csharp
  public sealed record CompleteMultipartUploadCommand(
      Guid SessionId, 
      IReadOnlyList<MultipartPart>? Parts,
      string? ExternalCloudFileId = null
  ) : MediatR.IRequest<MultipartCompletionDto>;
  ```

### Task 2: Cập nhật `IStorageService` và các Storage Adapters
- Cập nhật `GoogleDriveStorageService.cs`:
  - Thêm phương thức `Task<string> CreateResumableSessionAsync(string fileName, long sizeBytes, string contentType, string? parentFolderId, CancellationToken ct)`.
  - Gửi request `POST https://www.googleapis.com/upload/drive/v3/files?uploadType=resumable` và trích xuất header `Location`.
- Cập nhật `OneDriveStorageService.cs`:
  - Thêm phương thức `Task<string> CreateUploadSessionUrlAsync(string fileName, string? parentFolderId, CancellationToken ct)`.
  - Gọi Microsoft Graph `CreateUploadSession` và trích xuất `uploadSession.UploadUrl`.

### Task 3: Chỉnh sửa logic trong `MultipartUploadService.cs`
- **Trong `BeginAsync`:**
  - Bỏ kiểm tra `if (provider.Type != StorageProviderType.S3)`.
  - Rẽ nhánh:
    - Nếu S3: Gọi `storage.BeginAsync(...)`.
    - Nếu Google Drive: Gọi `CreateResumableSessionAsync(...)` gán vào `session.MultipartUploadId` và trả về `DirectUploadUrl`.
    - Nếu OneDrive: Gọi `CreateUploadSessionUrlAsync(...)` gán vào `session.MultipartUploadId` và trả về `DirectUploadUrl`.
- **Trong `CompleteAsync`:**
  - Nếu `command.Parts != null` (luồng S3): Giữ nguyên logic ghép part.
  - Nếu `command.ExternalCloudFileId != null` (luồng Google/OneDrive): Gọi `storage.InspectAsync` để kiểm chứng dung lượng thực tế.
  - Sau đó tiếp tục chạy vào khối `_coordinator.ExecuteAsync` sẵn có để lưu CSDL và phát sinh Outbox message.

### Task 4: Chỉnh sửa Controller & Client Frontend
- Trong [FilesController.cs](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.API/Controllers/FilesController.cs):
  - Cập nhật endpoint `POST /upload-sessions` và `POST /upload-sessions/{id}/complete` để nhận thêm `ExternalCloudFileId`.
- Ở Frontend:
  - Tạo module `CloudDirectUploader.ts` nhận phản hồi từ `/upload-sessions`.
  - Nếu `Protocol == "ResumableUri"`, client cắt file thành từng chunk 3.2MB và gọi `PUT [DirectUploadUrl]` với header `Content-Range`.

---

## 5. Risks & Mitigations

1. **Rủi ro tính toàn vẹn khi Client tự báo hoàn tất với `ExternalCloudFileId`:**
   - *Mitigation:* Trong `CompleteAsync`, backend không tin tưởng dữ liệu client gửi lên mà luôn gọi ngược lại Google/Microsoft API (`storage.InspectAsync`) để kiểm tra file ID đó có tồn tại, đúng tên, và kích thước có khớp với dung lượng đã giữ chỗ hay không.
2. **Rủi ro rò rỉ mã độc khi tải trực tiếp lên Google/OneDrive:**
   - *Mitigation:* Khối Transaction lưu CSDL luôn đặt `ScanStatus = FileScanStatus.Pending`. Tất cả các API đọc file đều chặn truy cập cho đến khi [DocumentIndexProcessor.cs](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Infrastructure/Search/DocumentIndexProcessor.cs) quét xong ClamAV và đổi trạng thái sang `Clean`.
3. **Rủi ro session hết hạn do người dùng đóng trình duyệt giữa chừng:**
   - *Mitigation:* [MultipartUploadRecoveryWorker.cs](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Infrastructure/Workers/MultipartUploadRecoveryWorker.cs) tự động quét các session quá hạn để hoàn lại dung lượng Quota cho Tenant và giải phóng tài nguyên.

---

## 6. Questions for Human Reviewer

### Q1: Xác thực Google Drive qua Service Account
- **Assumption:** Khi tạo Resumable Session URI cho Google Drive, backend sử dụng quyền của Service Account tập trung của Tenant.
- **Human Decision Required:** Đồng ý sử dụng Service Account tập trung của Tenant để cấp link tải cho người dùng. (Đề xuất: **YES**).

### Q2: Kích thước Chunk tải lên mặc định (3.2 MB)
- **Assumption:** Cố định kích thước mỗi chunk tải lên là 3.2MB (bội số chuẩn 320 KiB của Microsoft Graph và tối ưu cho Google Drive).
- **Human Decision Required:** Phê duyệt kích thước 3.2MB cho phía Client Frontend. (Đề xuất: **YES**).

---

## 7. AI Recommendation & Human Final Review

### AI Agent Recommendation
- **Status:** `PENDING HUMAN REVIEW`
- **Assessment:** Kế hoạch tái sử dụng `MultipartUploadService` loại bỏ 100% sự trùng lặp mã nguồn, tận dụng toàn bộ hạ tầng Quota, Transaction và Background Scanner sẵn có, giảm khối lượng công việc từ 7 task xuống chỉ còn 4 task tinh gọn.
- **Risk:** Medium-High (Cần kiểm thử kỹ tính tương thích giao thức của Google Resumable Session và Microsoft Graph UploadSession).

### Human Final Review
- **Reviewer:** PENDING HUMAN REVIEW
- **Decision:** PENDING HUMAN REVIEW
- **Timestamp:** PENDING HUMAN REVIEW
