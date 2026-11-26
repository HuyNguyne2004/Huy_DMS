# Kế hoạch chi tiết: Khắc phục lỗi nộp tài liệu (HTTP 409 Conflict) & Triển khai Upload file lớn Session-First

- **Mã kế hoạch:** `PLAN-2026-11-18-DOC-UPLOAD-409-AND-SESSION-FIRST`
- **Ngày lập:** 18/11/2026
- **Trạng thái:** `PROPOSED (Chờ duyệt)`
- **Phạm vi gồm 2 Giai đoạn:**
  - **Giai đoạn 1 (Cấp bách):** Khắc phục triệt để lỗi `HTTP 409 Conflict` (Race Condition Token Rotation), đồng bộ `AuthorizationVersion` giữa DMS và Auth, chuẩn hóa ProblemDetails tiếng Việt.
  - **Giai đoạn 2 (Tính năng cao cấp - Cách 2):** Triển khai kiến trúc **Session-First** cho phép nộp hồ sơ tài liệu dung lượng lớn (100MB – 5GB), bảo đảm Fail-Fast (kiểm tra metadata trước khi upload), Direct-to-Cloud và tính nguyên tử dữ liệu.

---

# GIAI ĐOẠN 1: KHẮC PHỤC TRIỆT ĐỂ CÁC LỖI HIỆN TẠI

## 1. Phân tích nguyên nhân gốc rễ

1. **Race Condition TOCTOU trong `UploadAuthorization.AssertCurrentAsync`:**
   - Pre-flight (`RequireAsync`) ghi nhận `prior.Session.Version = V`.
   - Trong lúc upload tệp (quét ClamAV + tính SHA-256 + đẩy lên Google Drive qua mạng WAN mất vài giây), Access Token (hạn 5 phút) hết hạn hoặc có request ngầm ở FE gọi `/api/auth/refresh`.
   - `AuthSessionService` tăng `session.Version` lên `V + 1`.
   - Đến bước Commit (`AssertCurrentAsync`), code kiểm tra nghiêm ngặt `raw.Session.Version != prior.Session?.Version`. Vì `V + 1 != V`, hệ thống ném `AuthorizationChangedException`, dẫn đến HTTP 409 Conflict và rollback toàn bộ transaction.
2. **Lệch `AuthorizationVersion` giữa 2 Database (Bug 2):**
   - Trong `SetupDepartmentCommandHandler.cs` (dòng 171), Trưởng phòng thiết lập phòng ban làm tăng `user.AuthorizationVersion` từ 1 lên 2 trong CSDL `cloud_dms`.
   - Tuy nhiên, handler này **quên không gọi** `_identitySync.EnqueueProvisionAsync(user, ct)`. Do đó, bảng `cloud_dms_auth.Identities` vẫn giữ `Version = 1`, gây lệch phiên bản phân quyền giữa 2 microservices.
3. **Hiển thị lỗi mập mờ ở Frontend (Bug 3):**
   - `GlobalExceptionHandlerMiddleware` khi trả HTTP 409 chỉ trả JSON `{ type: "...", title: "Conflict", status: 409 }` mà không có trường `detail` thân thiện.
   - Frontend `axiosClient.ts` và `DocumentSubmissionModal.tsx` không đọc được mô tả lỗi cụ thể, fallback ra câu kỹ thuật mặc định của Axios: `Request failed with status code 409`.

---

## 2. Các Task sửa lỗi Giai đoạn 1

### Task 1.1: Sửa điều kiện Session Version trong `UploadAuthorization.cs` (Gốc rễ 409)

- **File:** `src/CleanArchCqrs.Application/Features/Files/Commands/UploadFile/UploadAuthorization.cs` (dòng 80–83)
- **Mục tiêu:** Cho phép `raw.Session.Version >= (prior.Session?.Version ?? 0)`. Chỉ ném ngoại lệ nếu phiên bị hạ version (`<`), bị hủy (`IsActive != true`) hoặc đổi thế hệ đăng nhập (`SessionGeneration` khác).

```csharp
// SAU KHI SỬA (UploadAuthorization.cs:80-83):
|| raw.Session is not { IsActive: true, Complete: true }
|| raw.Session.UserId != user.Id || raw.Session.SessionId != context.Actor.SessionId
|| raw.Session.Version < (prior.Session?.Version ?? 0) || raw.Session.ExpiresAt <= raw.ServerTime)
    throw new AuthorizationChangedException();
```

### Task 1.2: Tiêm `IIdentitySync` vào `SetupDepartmentCommandHandler.cs` & Sửa dữ liệu hiện tại

- **File:** `src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/SetupDepartment/SetupDepartmentCommandHandler.cs`
- **Mục tiêu:** Tiêm `IIdentitySync? identitySync = null` và gọi `await _identitySync.EnqueueProvisionAsync(user, ct);` ngay sau khi tăng `user.AuthorizationVersion`.
- **Dữ liệu thực tế:** Cập nhật tài khoản `he180817nguyenthaihuy@gmail.com` (`UserId = 9a762c2b-2314-4709-b00c-221cf416a9d6`) trong container `cloud-dms-dev-auth-mysql-1`:
  ```sql
  UPDATE cloud_dms_auth.Identities SET Version = 2 WHERE UserId = '9a762c2b-2314-4709-b00c-221cf416a9d6';
  ```
  Và cập nhật key Redis `auth:identity:9a762c2b23144709b00c221cf416a9d6` để `identityVersion = 2`.

### Task 1.3: Chuẩn hóa ProblemDetails tiếng Việt tại Backend

- **File:** `src/CleanArchCqrs.API/Middleware/GlobalExceptionHandlerMiddleware.cs`
- **Mục tiêu:** Bổ sung mô tả chi tiết bằng tiếng Việt vào `problem.Detail` và mã lỗi vào `Extensions["code"]`:
  - `AUTHORIZATION_CHANGED`: *"Phiên làm việc hoặc trạng thái ủy quyền của bạn đã thay đổi trong khi tải tệp. Vui lòng thử lại thao tác."*

### Task 1.4: Cải thiện phân giải lỗi tại Frontend (`axiosClient.ts`)

- **File:** `Cloud-DMS-FE/src/api/axiosClient.ts` (dòng 178–180)
- **Mục tiêu:** Ưu tiên đọc `data?.detail` (theo chuẩn RFC 7807 ProblemDetails), sau đó mới fallback đến `message`, `error`, `title` và `error.message`.

---

# GIAI ĐOẠN 2: TRIỂN KHAI CÁCH 2 (SESSION-FIRST LARGE FILE SUBMISSION)

## 3. Kiến trúc tổng thể Cách 2 (Session-First)

Trong mô hình **Session-First**, Backend là người nắm quyền quyết định tuyệt đối (Single Source of Truth) từ lúc hồ sơ được khai báo cho đến khi tệp ghép hoàn tất:

```mermaid
sequenceDiagram
    autonumber
    actor User as Người dùng (FE Modal)
    participant DocAPI as DocumentsController
    participant SubInit as InitDocumentSubmissionHandler
    participant Multi as MultipartUploadService
    participant Cloud as Cloud Storage (Google Drive / S3)
    participant SubComp as CompleteDocumentSubmissionHandler
    participant DB as MySQL (FileEntries & FileMetadatas)

    User->>DocAPI: 1. POST /api/documents/init-submission<br/>(Metadata: Title, Author, Year... + FileInfo: Name, Size)
    DocAPI->>SubInit: Dispatch InitDocumentSubmissionCommand
    Note over SubInit: Validate Metadata ngay lập tức (Fail-Fast!)<br/>Kiểm tra Quota, Quyền hạn, Chữ ký tệp (FileSignature)
    alt Metadata hoặc Quota không hợp lệ
        SubInit-->>User: 400 Bad Request / 403 / 422 (Dừng ngay từ giây thứ 0!)
    else Hợp lệ
        SubInit->>Multi: Tạo FileUploadSession
        SubInit->>DB: Lưu tạm Metadata JSON vào FileUploadSession.PendingMetadataJson
        SubInit-->>User: 201 Created (SessionId, PartSize, TotalParts, UploadUrls)
    end

    loop Upload từng phần (Chunks 16MB)
        User->>Cloud: 2. Tải Part trực tiếp lên Cloud (Direct-to-Cloud / Có Pause-Resume)
    end

    User->>DocAPI: 3. POST /api/documents/submissions/{sessionId}/complete<br/>(Parts list hoặc CloudFileId)
    DocAPI->>SubComp: Dispatch CompleteDocumentSubmissionCommand
    SubComp->>Multi: CompleteAsync (Ghép tệp, tạo FileEntry)
    SubComp->>DB: Đọc PendingMetadataJson từ Session -> Tạo FileMetadata chính thức
    SubComp->>DB: Commit Transaction & Ghi AuditLog
    SubComp-->>User: 200 OK (DocumentSubmissionResultDto hoàn tất)
```

---

## 4. Chi tiết các Task triển khai Giai đoạn 2

### Task 2.1: Mở rộng Entity `FileUploadSession`

- **File:** `src/CleanArchCqrs.Domain/Entities/FileUploadSession.cs`
- **Thay đổi:** Thêm trường lưu tạm siêu dữ liệu dạng JSON string:
  ```csharp
  /// <summary>
  /// Lưu tạm JSON siêu dữ liệu hồ sơ tài liệu (Title, Author, IssueYear...) 
  /// trong quy trình nộp tài liệu Session-First. Sẽ được tự động kích hoạt thành FileMetadata khi hoàn tất.
  /// </summary>
  public string? PendingMetadataJson { get; set; }
  ```
- **Migration:** Tạo EF Core migration thêm cột `PendingMetadataJson` (kiểu `longtext` nullable trong MySQL) vào bảng `FileUploadSessions`.

### Task 2.2: Tạo DTOs & Commands cho Use Case Nộp tài liệu đa bước

Thư mục: `src/CleanArchCqrs.Application/Features/DocumentSubmission/`

1. **DTOs (`DTOs/DocumentSubmissionSessionDtos.cs`):**
   ```csharp
   public record DocumentMetadataDto(
       string Title,
       string? OtherTitle,
       int IssueYear,
       int? IssueMonth,
       int? IssueDay,
       string? Author,
       string? Keywords,
       string? Abstract,
       string? Description,
       int RetentionDays,
       Guid? FolderId
   );

   public record InitDocumentSubmissionResultDto(
       Guid SessionId,
       string FileName,
       long FileSizeBytes,
       int PartSizeBytes,
       int TotalParts,
       string ProviderType,
       DateTimeOffset ExpiresAt
   );
   ```

2. **Command 1 - Khởi tạo phiên (`Commands/InitDocumentSubmission/`):**
   ```csharp
   public record InitDocumentSubmissionCommand : IRequest<Result<InitDocumentSubmissionResultDto>>
   {
       public required string FileName { get; init; }
       public required long FileSize { get; init; }
       public string? ContentType { get; init; }
       public required DocumentMetadataDto Metadata { get; init; }
   }
   ```

3. **Command 2 - Hoàn tất phiên (`Commands/CompleteDocumentSubmission/`):**
   ```csharp
   public record CompleteDocumentSubmissionCommand(
       Guid SessionId,
       IReadOnlyList<MultipartPart>? Parts = null,
       string? ExternalCloudFileId = null
   ) : IRequest<Result<DocumentSubmissionResultDto>>;
   ```

### Task 2.3: Xử lý `InitDocumentSubmissionCommandHandler.cs`

- **Trách nhiệm:**
  1. **Fail-Fast Validation:** Kiểm tra bắt buộc `Metadata.Title` không được rỗng, `Metadata.IssueYear` hợp lệ, số ngày lưu trữ > 0.
  2. **Bảo mật & Quota:** Gọi `UploadAuthorization.RequireAsync` và `QuotaPlacementService.PickAsync` để đảm bảo user có quyền và đủ dung lượng lưu trữ trước khi mở session.
  3. **File Signature:** Đọc phần mở rộng file và kiểm tra signature cấm qua `FileSignatureInspector`.
  4. **Tạo Session:** Tái sử dụng `MultipartUploadService.BeginAsync` để tạo `FileUploadSession`, sau đó gán `session.PendingMetadataJson = JsonSerializer.Serialize(request.Metadata)` và lưu CSDL.
  5. Trả về thông tin Session, Part size (16MB cho Google, 10MB cho OneDrive, 8MB cho S3) để Client tải Part.

### Task 2.4: Xử lý `CompleteDocumentSubmissionCommandHandler.cs`

- **Trách nhiệm:**
  1. Kiểm tra quyền sở hữu `FileUploadSession.UserId == currentUserId` (chống IDOR).
  2. Gọi `_mediator.Send(new CompleteMultipartUploadCommand(request.SessionId, request.Parts, request.ExternalCloudFileId))` để thực hiện ghép part và tạo `FileEntry` trên Cloud.
  3. Lấy `session.PendingMetadataJson`, deserialize thành `DocumentMetadataDto`.
  4. Tạo bản ghi thực thể `FileMetadata`:
     - `FileEntryId = completedFile.Id`
     - `Title = metadata.Title`
     - `Author = metadata.Author ?? currentUserName`
     - `IssueYear = metadata.IssueYear`
     - ...
  5. Thêm `DocumentOutboxMessage` ("DocumentCreated") và ghi `AuditLog`.
  6. Xóa `PendingMetadataJson` để giải phóng dung lượng.
  7. Trả về `DocumentSubmissionResultDto` hoàn chỉnh.

### Task 2.5: Bổ sung Endpoints trong `DocumentsController.cs`

- **File:** `src/CleanArchCqrs.API/Controllers/DocumentSubmission/DocumentsController.cs`
- Thêm 2 endpoints mới:
  1. `POST /api/documents/init-submission`: Tiếp nhận Metadata + FileInfo $\rightarrow$ Gọi `InitDocumentSubmissionCommand`.
  2. `POST /api/documents/submissions/{sessionId}/complete`: Tiếp nhận kết quả upload part $\rightarrow$ Gọi `CompleteDocumentSubmissionCommand`.

### Task 2.6: Tích hợp Giao diện Frontend (`DocumentSubmissionModal.tsx`)

- **File:** `Cloud-DMS-FE/src/features/document-submission/components/DocumentSubmissionModal.tsx`
- **Logic rẽ nhánh thông minh dựa trên dung lượng tệp (`selectedFile.size`):**
  - **Tệp nhỏ ($\le$ 50MB):** Dùng API 1 bước `POST /api/documents/upload-with-metadata` (Nhanh, quét ClamAV đầy đủ).
  - **Tệp lớn (> 50MB):** Tự động kích hoạt luồng Session-First:
    1. Validate Form ở client (bắt lỗi trống ngay lập tức).
    2. Gọi `documentApi.initSubmission(...)` $\rightarrow$ Nhận `sessionId`.
    3. Dùng `largeUploadClient` tải các Part trực tiếp lên Google Drive / S3.
    4. Hiển thị thanh tiến trình chi tiết: *"Đang tải lên Cloud: Phần 2/5 (40%)..."* kèm nút Tạm dừng / Hủy.
    5. Khi đạt 100%, tự động gọi `documentApi.completeSubmission(sessionId)` $\rightarrow$ Báo thành công và làm mới bảng dữ liệu.

---

## 5. Kịch bản kiểm thử & Tiêu chuẩn nghiệm thu (DoD)

| STT | Kịch bản kiểm thử | Kết quả kỳ vọng |
| :--- | :--- | :--- |
| **TC-01** | Nộp tệp nhỏ (`kien_truc_du_an.txt` 2.3KB) qua modal | Thành công 100%, không còn bị HTTP 409 Conflict. `FileMetadata` và `FileEntry` lưu khớp nhau. |
| **TC-02** | Nộp tệp nhỏ với Token hết hạn đúng lúc upload | Token được refresh ngầm, upload vẫn commit thành công nhờ Task 1.1. |
| **TC-03** | Khởi tạo nộp tệp lớn (> 100MB) nhưng để trống Tiêu đề | Backend chặn ngay ở bước `init-submission` với mã `400 Bad Request`. Không có tệp rác nào được upload lên Cloud. |
| **TC-04** | Nộp tệp lớn (ví dụ 150MB) qua Google Drive | Cắt thành các Part 16MB, đẩy lên Google Drive Resumable Session, gọi `complete` thành công, `FileMetadata` được gắn chuẩn xác. |
| **TC-05** | Người dùng tắt trình duyệt khi đang upload dở tệp lớn | `MultipartUploadRecoveryWorker` tự động dọn các part dở dang khi session hết hạn. Bảng `FileMetadatas` không bị rác. |

---

## 6. Kế hoạch hoàn tác (Rollback Strategy)

- Toàn bộ tính năng mới ở Giai đoạn 2 được đóng gói trong các Command/Endpoint mới (`init-submission`, `complete-submission`), không ghi đè lên các API cũ.
- Bất kỳ lỗi phát sinh nào ở Giai đoạn 2 đều có thể rollback tức thì bằng cờ tính năng (Feature Toggle) ở Frontend mà không làm ảnh hưởng đến luồng nộp tài liệu thông thường.
