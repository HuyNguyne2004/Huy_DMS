# SDD Phase 3: Task Decomposition — Document Submission with Metadata (TASKS.md)

- **Feature Slug:** `files/document-submission`
- **Module:** `Core Document Management / Storage Subsystem`
- **Version:** `1.3.0`
- **Status:** `APPROVED`
- **Plan Reference:** `PLAN.md` (v1.3.0 — `APPROVED`)
- **Spec Reference:** `SPEC.md` (v1.2.0 — `APPROVED & LOCKED`)
- **Spec Depth Baseline:** `DETAILED`
- **Risk Posture:** `HIGH`
- **Review Route:** `Architecture & Security Review Mandatory`
- **Decision Owner:** Tech Lead & Security Lead (@arch-board)

---

## 1. Task Dependency & Execution Matrix

```mermaid
graph TD
    T001["T001: Domain & EF Core Schema (FileMetadata, Config, Migration)"]
    T002["T002: Bổ sung RetentionDays vào UploadFileCommand (Uploader-Driven)"]
    T003["T003: Command UploadDocumentWithMetadata (MediatR Composition + Compensating)"]
    T004["T004: Command ReplaceDocumentFile (Hard Delete S3 Cũ, Outbox Fallback)"]
    T005["T005: Command UpdateDocumentMetadata (Sửa Metadata, Giữ File Vật Lý)"]
    T006["T006: Command ExtendDocumentRetention (Gia Hạn Lưu Trữ)"]
    T007["T007: Query GetDocumentDetails & Enrich Shared Metadata"]
    T008["T008: API Controller DocumentsController (RESTful Routes)"]
    T009["T009: Cập nhật Worker Hard Purge khi Quá Hạn (Zero-Waste Purge)"]
    T010["T010: Bộ Kiểm Thử Unit & Integration Tests Hoàn Chỉnh"]
    T011["T011: FE Types & API Client (document.types.ts, documentApi.ts)"]
    T012["T012: FE Modal Nộp tài liệu 1 bước (DocumentSubmissionModal.tsx)"]
    T013["T013: FE Modal Chi tiết & Quản trị tài liệu (DocumentDetailsModal.tsx)"]
    T014["T014: FE Modal Thay thế file & Sửa metadata (Replace & Edit Modals)"]
    T015["T015: FE Modal Gia hạn thời hạn lưu trữ (ExtendRetentionModal.tsx)"]
    T016["T016: FE Tích hợp DriveView & SharedFilesView"]

    T001 --> T003
    T002 --> T003
    T001 --> T004
    T001 --> T005
    T001 --> T006
    T001 --> T007
    T003 --> T008
    T004 --> T008
    T005 --> T008
    T006 --> T008
    T007 --> T008
    T001 --> T009
    T008 --> T010
    T009 --> T010
    T008 --> T011
    T011 --> T012
    T011 --> T013
    T011 --> T014
    T011 --> T015
    T012 --> T016
    T013 --> T016
    T014 --> T016
    T015 --> T016
```

---

## 2. Chi Tiết Danh Sách Công Việc (Task Records)

### T001 [COMPLETED] — Domain Entity, Cấu Hình EF Core & Migration cho `FileMetadata`
- **Intent reference:** Intent Packet WHAT/DoD và `@ears SPEC.md#EARS-REQ-004`, `@ears SPEC.md#EARS-REQ-011`
- **Input and expected outcome:**
  - *Input:* Chưa có bảng `FileMetadata` trong CSDL; entity `FileEntry` chưa có liên kết 1-1 tới metadata.
  - *Expected Outcome:* Entity `FileMetadata.cs` được định nghĩa; `FileEntry` có navigation property `Metadata`; cấu hình Fluent API `FileMetadataConfiguration` hoàn tất với các chỉ mục tối ưu; migration EF Core được sinh thành công và `IApplicationDbContext` có `DbSet<FileMetadata>`.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Domain/Entities/FileMetadata.cs`
  - `src/CleanArchCqrs.Domain/Entities/FileEntry.cs`
  - `src/CleanArchCqrs.Infrastructure/Persistence/Configurations/FileMetadataConfiguration.cs`
  - `src/CleanArchCqrs.Application/Common/Interfaces/IApplicationDbContext.cs`
  - `src/CleanArchCqrs.Infrastructure/Persistence/AppDbContext.cs`
  - `src/CleanArchCqrs.Infrastructure/Migrations/`
- **Owner and dependencies:** Backend Core Engineer (@architecture-team); `blockedBy: none`
- **Estimated effort:** 2.5 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  - Exact command: `dotnet build dotnet-clean-architecture-cqrs-starter.sln`
- **Scope category:** `persistence schema/business-data mutation`
- **Human checkpoint:** required; Verify EF Core cascade delete and unique 1-1 index.
- **Shared contract and sync-back:** /sdd-sync; đồng bộ entity schema sang database snapshot.
- **High-risk review route:** Architecture & Security Review Mandatory.
- **Post-code review:** required.
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### T002 [COMPLETED] — Bổ sung `RetentionDays` vào `UploadFileCommand` & `UploadFileCommandHandler` (Uploader-Driven)
- **Intent reference:** `@ears SPEC.md#EARS-REQ-004`, `@ears features/files/retention-lifecycle/SPEC.md#REQ-RET-01`
- **Input and expected outcome:**
  - *Input:* `UploadFileCommand` chưa nhận tham số `RetentionDays`; `UploadFileCommandHandler` chỉ đọc từ `Department.RetentionDays`.
  - *Expected Outcome:* `UploadFileCommand` có thêm `public int? RetentionDays { get; init; }`; `UploadFileCommandHandler` ưu tiên dùng `request.RetentionDays` (nếu > 0), loại bỏ việc áp đặt thời hạn theo phòng ban và fallback về mặc định hệ thống 30 ngày.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/Files/Commands/UploadFile/UploadFileCommand.cs`
  - `src/CleanArchCqrs.Application/Features/Files/Commands/UploadFile/UploadFileCommandHandler.cs`
- **Owner and dependencies:** Backend Core Engineer; `blockedBy: none`
- **Estimated effort:** 1.5 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  - Exact command: `dotnet test --filter "FullyQualifiedName~UploadFile"`
- **Scope category:** `permission/security/runtime configuration`
- **Human checkpoint:** N/A
- **Shared contract and sync-back:** Tương thích ngược 100% cho các caller hiện tại của `UploadFileCommand`.
- **High-risk review route:** N/A
- **Post-code review:** required.
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### T003 [COMPLETED] — CQRS Command: `UploadDocumentWithMetadataCommand` (MediatR In-Process Composition + Compensating Transaction)
- **Intent reference:** `@ears SPEC.md#EARS-REQ-001`, `@ears SPEC.md#EARS-REQ-002`, `@ears SPEC.md#EARS-REQ-004`, `@ears SPEC.md#EARS-REQ-005`, `@ears SPEC.md#EARS-REQ-006`, `@ears SPEC.md#EARS-REQ-007`, `@ears SPEC.md#EARS-REQ-009`, `@ears SPEC.md#EARS-REQ-010`
- **Input and expected outcome:**
  - *Input:* Người dùng gửi `multipart/form-data` chứa file và metadata.
  - *Expected Outcome:*
    1. Trích xuất Tác giả tự động từ JWT Token (`ICurrentUserService.FullName`).
    2. Gọi `UploadFileCommand` nội bộ qua MediatR, file được quét ClamAV, tính SHA-256, lưu vào S3 và trừ Quota cá nhân trong Personal Drive.
    3. Tạo bản ghi `FileMetadata` và lưu vào CSDL.
    4. **Compensating Transaction:** Nếu bước lưu CSDL bị lỗi, tự động gọi `PermanentDeleteFileCommand` để xóa ngay file trên S3 và hoàn trả Quota -> Tuyệt đối 0% file rác.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/DocumentSubmission/Commands/UploadDocumentWithMetadata/UploadDocumentWithMetadataCommand.cs`
  - `src/CleanArchCqrs.Application/Features/DocumentSubmission/Commands/UploadDocumentWithMetadata/UploadDocumentWithMetadataCommandValidator.cs`
  - `src/CleanArchCqrs.Application/Features/DocumentSubmission/Commands/UploadDocumentWithMetadata/UploadDocumentWithMetadataCommandHandler.cs`
  - `src/CleanArchCqrs.Application/Features/DocumentSubmission/DTOs/DocumentSubmissionResultDto.cs`
- **Owner and dependencies:** Backend Application Engineer; `blockedBy: T001, T002`
- **Estimated effort:** 4.0 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  - Exact command: `dotnet test --filter "FullyQualifiedName~UploadDocumentWithMetadata"`
- **Scope category:** `persistence schema/business-data mutation` & `external side effect`
- **Human checkpoint:** required; Verify compensating rollback logic.
- **Shared contract and sync-back:** /sdd-trace; liên kết trace tới EARS-REQ-001..010.
- **High-risk review route:** Architecture & Security Review Mandatory.
- **Post-code review:** required.
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### T004 [COMPLETED] — CQRS Command: `ReplaceDocumentFileCommand` (Xóa File Cũ trên S3, Giữ Nguyên 100% Metadata)
- **Intent reference:** `@ears SPEC.md#EARS-REQ-007`, `@ears SPEC.md#EARS-REQ-008`
- **Input and expected outcome:**
  - *Input:* Mã `fileId` của tài liệu và file mới thay thế (`IFormFile`).
  - *Expected Outcome:*
    1. Kiểm tra quyền sở hữu (chỉ Owner hoặc TenantAdmin).
    2. Tải tệp mới lên S3 (`IStorageService.UploadAsync`).
    3. Xóa vĩnh viễn tệp cũ trên S3 (`IStorageService.DeleteAsync`). Nếu xóa S3 lỗi mạng, ghi nhận vào `DocumentOutboxMessage` để Worker quét xóa bù.
    4. Cập nhật `StorageKey`, `FileName`, `ContentType`, `SizeBytes`, `Sha256Checksum`, `ClamAvStatus` trên `FileEntry`.
    5. Cập nhật biến động dung lượng Quota (`TryAcquireAsync` hoặc `ReleaseAsync`).
    6. Bảo toàn 100% bản ghi `FileMetadata` (Tiêu đề, Tác giả, Ngày phát hành, Từ khóa, Tóm tắt...).
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/DocumentSubmission/Commands/ReplaceDocumentFile/ReplaceDocumentFileCommand.cs`
  - `src/CleanArchCqrs.Application/Features/DocumentSubmission/Commands/ReplaceDocumentFile/ReplaceDocumentFileCommandValidator.cs`
  - `src/CleanArchCqrs.Application/Features/DocumentSubmission/Commands/ReplaceDocumentFile/ReplaceDocumentFileCommandHandler.cs`
- **Owner and dependencies:** Backend Application Engineer; `blockedBy: T001`
- **Estimated effort:** 3.5 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  - Exact command: `dotnet test --filter "FullyQualifiedName~ReplaceDocumentFile"`
- **Scope category:** `persistence schema/business-data mutation` & `external side effect`
- **Human checkpoint:** required; Verify S3 hard deletion and quota reconciliation.
- **Shared contract and sync-back:** N/A
- **High-risk review route:** Architecture & Security Review Mandatory.
- **Post-code review:** required.
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### T005 [COMPLETED] — CQRS Command: `UpdateDocumentMetadataCommand` (Sửa Metadata, Giữ Nguyên 100% File Vật Lý)
- **Intent reference:** `@ears SPEC.md#EARS-REQ-008`
- **Input and expected outcome:**
  - *Input:* Mã `fileId`, `Title`, `ReleaseYear`, `ReleaseMonth`, `ReleaseDay`, `Keywords`, `Abstract`, `Description`.
  - *Expected Outcome:* Cập nhật các trường thông tin trong `FileMetadata`, cập nhật `LastModifiedAt` và `LastModifiedBy`. Tệp nhị phân trên S3 và dung lượng Quota giữ nguyên 100%.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/DocumentSubmission/Commands/UpdateDocumentMetadata/UpdateDocumentMetadataCommand.cs`
  - `src/CleanArchCqrs.Application/Features/DocumentSubmission/Commands/UpdateDocumentMetadata/UpdateDocumentMetadataCommandValidator.cs`
  - `src/CleanArchCqrs.Application/Features/DocumentSubmission/Commands/UpdateDocumentMetadata/UpdateDocumentMetadataCommandHandler.cs`
- **Owner and dependencies:** Backend Application Engineer; `blockedBy: T001`
- **Estimated effort:** 2.0 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  - Exact command: `dotnet test --filter "FullyQualifiedName~UpdateDocumentMetadata"`
- **Scope category:** `persistence schema/business-data mutation`
- **Human checkpoint:** N/A
- **Shared contract and sync-back:** N/A
- **High-risk review route:** N/A
- **Post-code review:** required.
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### T006 [COMPLETED] — CQRS Command: `ExtendDocumentRetentionCommand` (Gia Hạn Lưu Trữ Tài Liệu)
- **Intent reference:** `@ears SPEC.md#EARS-REQ-010`
- **Input and expected outcome:**
  - *Input:* Mã `fileId`, số ngày gia hạn thêm `AdditionalDays > 0`.
  - *Expected Outcome:*
    1. Kiểm tra tài liệu đang hoạt động (`FileLifecycle.Active`).
    2. Tính toán mốc `ExpiresAt` mới: `(ExpiresAt > UtcNow ? ExpiresAt : UtcNow).AddDays(AdditionalDays)`.
    3. Đặt lại `ExpiryWarningSentAt = null` để hệ thống tiếp tục cảnh báo trước 7 ngày khi đến chu kỳ mới.
    4. Ghi `AuditLog(FileRetentionExtended)`.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/DocumentSubmission/Commands/ExtendDocumentRetention/ExtendDocumentRetentionCommand.cs`
  - `src/CleanArchCqrs.Application/Features/DocumentSubmission/Commands/ExtendDocumentRetention/ExtendDocumentRetentionCommandValidator.cs`
  - `src/CleanArchCqrs.Application/Features/DocumentSubmission/Commands/ExtendDocumentRetention/ExtendDocumentRetentionCommandHandler.cs`
- **Owner and dependencies:** Backend Application Engineer; `blockedBy: T001`
- **Estimated effort:** 1.5 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  - Exact command: `dotnet test --filter "FullyQualifiedName~ExtendDocumentRetention"`
- **Scope category:** `persistence schema/business-data mutation`
- **Human checkpoint:** N/A
- **Shared contract and sync-back:** N/A
- **High-risk review route:** N/A
- **Post-code review:** required.
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### T007 [COMPLETED] — CQRS Query: `GetDocumentDetailsQuery` & Bổ sung Metadata vào DTO Chia Sẻ Tệp
- **Intent reference:** `@ears SPEC.md#EARS-REQ-003`, `@ears SPEC.md#EARS-REQ-011`
- **Input and expected outcome:**
  - *Input:* `fileId` từ request client.
  - *Expected Outcome:*
    1. Trả về thông tin tổng hợp gồm tệp và siêu dữ liệu trong `DocumentDetailsDto`. Sử dụng `AsNoTracking` và 1 câu truy vấn đơn để chống lỗi N+1.
    2. Bổ sung `DocumentMetadataDto? Metadata` vào `SharedFileItemDto` để khi chia sẻ file, người nhận xem được đầy đủ Tiêu đề, Tác giả, Ngày phát hành, Từ khóa...
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/DocumentSubmission/Queries/GetDocumentDetails/GetDocumentDetailsQuery.cs`
  - `src/CleanArchCqrs.Application/Features/DocumentSubmission/Queries/GetDocumentDetails/GetDocumentDetailsQueryHandler.cs`
  - `src/CleanArchCqrs.Application/Features/DocumentSubmission/DTOs/DocumentDetailsDto.cs`
  - `src/CleanArchCqrs.Application/Features/Files/DTOs/SharedFileItemDto.cs`
- **Owner and dependencies:** Backend Application Engineer; `blockedBy: T001`
- **Estimated effort:** 2.0 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  - Exact command: `dotnet test --filter "FullyQualifiedName~GetDocumentDetails"`
- **Scope category:** `read query/optimization`
- **Human checkpoint:** N/A
- **Shared contract and sync-back:** /sdd-sync; cập nhật shared DTO contract.
- **High-risk review route:** N/A
- **Post-code review:** required.
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### T008 [COMPLETED] — API Controller: `DocumentsController` (RESTful Routes)
- **Intent reference:** `@ears SPEC.md#EARS-REQ-001`, `@ears SPEC.md#EARS-REQ-007`, `@ears SPEC.md#EARS-REQ-008`, `@ears SPEC.md#EARS-REQ-010`, `@ears SPEC.md#EARS-REQ-011`
- **Input and expected outcome:**
  - *Input:* HTTP Requests từ Client.
  - *Expected Outcome:* Expose 5 REST endpoints chuẩn mực theo quy ước API:
    1. `POST /api/documents/upload-with-metadata` (`multipart/form-data`)
    2. `POST /api/documents/{fileId}/replace-file` (`multipart/form-data`)
    3. `PUT /api/documents/{fileId}/metadata` (`application/json`)
    4. `POST /api/documents/{fileId}/extend-retention` (`application/json`)
    5. `GET /api/documents/{fileId}`
- **Layer and file boundary:**
  - `src/CleanArchCqrs.API/Controllers/DocumentSubmission/DocumentsController.cs`
- **Owner and dependencies:** Backend API Engineer; `blockedBy: T003, T004, T005, T006, T007`
- **Estimated effort:** 2.5 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  - Exact command: `dotnet build dotnet-clean-architecture-cqrs-starter.sln`
- **Scope category:** `api transport/routing`
- **Human checkpoint:** N/A
- **Shared contract and sync-back:** /sdd-sync; đồng bộ Swagger schema.
- **High-risk review route:** N/A
- **Post-code review:** required.
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### T009 [COMPLETED] — Cập nhật Background Worker `FileRetentionMonitoringWorker` (Xóa Vĩnh Viễn Khi Quá Hạn)
- **Intent reference:** `@ears features/files/retention-lifecycle/SPEC.md#REQ-RET-03`, `PLAN.md#Section 2.5`
- **Input and expected outcome:**
  - *Input:* Worker hiện tại chỉ mới phát thông báo cảnh báo 7 ngày.
  - *Expected Outcome:* Bổ sung nhánh xử lý khi `f.ExpiresAt <= UtcNow`: tự động tiêu hủy tệp vật lý trên Cloud Storage qua `IStorageService`, xóa bản ghi `FileMetadata` và `FileEntry`, hoàn trả Quota nguyên tử qua `UploadQuota.ReleaseAsync`, ghi nhật ký `AuditLog(FileExpiredAutoPurged)`, và gửi thông báo In-App thông báo tệp đã bị xóa dứt điểm.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Infrastructure/Workers/FileRetentionMonitoringWorker.cs`
- **Owner and dependencies:** Infrastructure Engineer; `blockedBy: T001`
- **Estimated effort:** 3.0 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  - Exact command: `dotnet test --filter "FullyQualifiedName~FileRetentionMonitoringWorker"`
- **Scope category:** `external/irreversible side effect`
- **Human checkpoint:** required; Review permanent purge batching and quota release.
- **Shared contract and sync-back:** N/A
- **High-risk review route:** Architecture & Security Review Mandatory.
- **Post-code review:** required.
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### T010 [COMPLETED] — Bộ Kiểm Thử Đơn Vị & Tích Hợp Toàn Diện (Unit & Integration Tests)
- **Intent reference:** Definition of Done & Acceptance Criteria (Scenario 1..4 của SPEC)
- **Input and expected outcome:**
  - *Input:* Chưa có test case cho phân hệ `DocumentSubmission`.
  - *Expected Outcome:* Viết các bài test bao phủ đầy đủ:
    1. Upload nộp tài liệu thành công kèm Metadata và trích xuất Author từ JWT.
    2. Kiểm thử Compensating Transaction: Giả lập lỗi DB lưu Metadata -> xác minh tệp trên S3 bị xóa sạch và Quota được hoàn trả.
    3. Thay thế tệp mới: Xóa file cũ trên S3, bảo toàn 100% `FileMetadata`.
    4. Cập nhật Metadata: Giữ nguyên file vật lý.
    5. Gia hạn thời hạn lưu trữ: Mốc `ExpiresAt` tăng chính xác và reset cảnh báo.
    6. Worker quét dọn dẹp: File quá hạn bị xóa vĩnh viễn và giải phóng dung lượng.
- **Layer and file boundary:**
  - `tests/CloudDms.UnitTests/Files/DocumentSubmissionTests.cs`
- **Owner and dependencies:** QA / Backend Test Engineer; `blockedBy: T008, T009`
- **Estimated effort:** 3.5 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  - Exact command: `dotnet test tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj`
- **Scope category:** `none (test code only)`
- **Human checkpoint:** N/A
- **Shared contract and sync-back:** N/A
- **High-risk review route:** N/A
- **Post-code review:** required.
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### T011 [COMPLETED] — Frontend Type Definitions & REST API Client Service
- **Intent reference:** `@ears SPEC.md#EARS-REQ-001`, `PLAN.md#Section 2.6 & 3`
- **Input and expected outcome:**
  - *Input:* Chưa có kiểu dữ liệu TypeScript và hàm gọi API cho phân hệ Document Submission trên frontend.
  - *Expected Outcome:* Tạo `src/features/user/types/document.types.ts` với đầy đủ interfaces (`DocumentMetadataDto`, `DocumentDetailsDto`, `UploadDocumentPayload`, `ReplaceDocumentFilePayload`, `UpdateDocumentMetadataPayload`, `ExtendRetentionPayload`); Tạo `src/features/user/api/documentApi.ts` với các phương thức gọi API bọc `apiClient` (`uploadWithMetadata`, `replaceFile`, `updateMetadata`, `extendRetention`, `getDocumentDetails`).
- **Layer and file boundary:**
  - `Cloud-DMS-FE/src/features/user/types/document.types.ts`
  - `Cloud-DMS-FE/src/features/user/types/index.ts`
  - `Cloud-DMS-FE/src/features/user/api/documentApi.ts`
  - `Cloud-DMS-FE/src/features/user/api/index.ts`
- **Owner and dependencies:** Frontend Engineer; `blockedBy: T008`
- **Estimated effort:** 1.5 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  - Exact command: `npm run build` (trong thư mục `Cloud-DMS-FE`)
- **Scope category:** `interface/client-integration`
- **Human checkpoint:** N/A
- **Shared contract and sync-back:** /sdd-sync; mapping 100% với DTOs của Backend C#.
- **High-risk review route:** N/A
- **Post-code review:** required.
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### T012 [COMPLETED] — Component Modal Nộp Tài Liệu 1 Bước Nguyên Tử (`DocumentSubmissionModal.tsx`)
- **Intent reference:** `@ears SPEC.md#EARS-REQ-001`, `@ears SPEC.md#EARS-REQ-002`, `@ears SPEC.md#EARS-REQ-004`, `PLAN.md#Section 2.6`
- **Input and expected outcome:**
  - *Input:* Người dùng chỉ có form upload file thô, chưa thể nộp tài liệu kèm siêu dữ liệu.
  - *Expected Outcome:* Component `DocumentSubmissionModal.tsx` cung cấp giao diện:
    1. Vùng kéo thả tệp (Drag & Drop Zone) hỗ trợ chọn tệp, hiển thị tên và kích thước.
    2. Trường nhập Tiêu đề (Title - bắt buộc).
    3. Bộ chọn Ngày phát hành thông minh: Năm (bắt buộc), Tháng (tùy chọn), Ngày (tùy chọn).
    4. Huy hiệu Tác giả (Author Badge) hiển thị cố định họ tên/email từ JWT (`useAuth()`), có icon khóa để minh bạch bảo mật.
    5. Trường Từ khóa (Keywords) hỗ trợ nhập cách nhau bằng dấu phẩy hoặc nhấn Enter tạo Tags trực quan.
    6. Tóm tắt nội dung (Abstract) và Mô tả chi tiết (Description).
    7. Bộ chọn Thời hạn lưu trữ (`RetentionDays`): Cho phép chọn 30 ngày, 90 ngày, 180 ngày, 365 ngày hoặc tùy chỉnh số ngày mong muốn.
    8. Thanh tiến trình tải lên (Progress bar) và xử lý lỗi hiển thị rõ ràng.
- **Layer and file boundary:**
  - `Cloud-DMS-FE/src/features/user/components/DocumentSubmissionModal.tsx`
  - `Cloud-DMS-FE/src/features/user/components/index.ts`
- **Owner and dependencies:** Frontend Engineer; `blockedBy: T011`
- **Estimated effort:** 3.0 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  - Exact command: `npm run build`
- **Scope category:** `ui component/form validation`
- **Human checkpoint:** N/A
- **Shared contract and sync-back:** N/A
- **High-risk review route:** N/A
- **Post-code review:** required.
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### T013 [COMPLETED] — Component Modal Chi Tiết & Quản Trị Siêu Dữ Liệu (`DocumentDetailsModal.tsx`)
- **Intent reference:** `@ears SPEC.md#EARS-REQ-011`, `PLAN.md#Section 2.6`
- **Input and expected outcome:**
  - *Input:* Chưa có giao diện xem chi tiết siêu dữ liệu của tài liệu đã nộp.
  - *Expected Outcome:* Component `DocumentDetailsModal.tsx` hiển thị:
    1. Tab Thông tin tệp vật lý: Tên tệp, Định dạng, Kích thước, Ngày tải lên, Thư mục cha.
    2. Tab Siêu dữ liệu tài liệu: Tiêu đề, Tác giả, Ngày phát hành (đầy đủ hoặc theo Năm/Tháng), Danh sách từ khóa (Tags), Tóm tắt, Mô tả.
    3. Hộp trạng thái Vòng đời lưu trữ (Lifecycle Status): Số ngày còn lại, Ngày hết hạn dự kiến, Cảnh báo nếu sắp đến hạn (trước 7 ngày).
    4. Các nút hành động nhanh: Tải xuống, Thay thế tệp mới, Chỉnh sửa siêu dữ liệu, Gia hạn thời gian lưu trữ.
- **Layer and file boundary:**
  - `Cloud-DMS-FE/src/features/user/components/DocumentDetailsModal.tsx`
  - `Cloud-DMS-FE/src/features/user/components/index.ts`
- **Owner and dependencies:** Frontend Engineer; `blockedBy: T011`
- **Estimated effort:** 2.5 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  - Exact command: `npm run build`
- **Scope category:** `ui component/view details`
- **Human checkpoint:** N/A
- **Shared contract and sync-back:** N/A
- **High-risk review route:** N/A
- **Post-code review:** required.
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### T014 [COMPLETED] — Component Modal Thay Thế Tệp Mới & Sửa Siêu Dữ Liệu
- **Intent reference:** `@ears SPEC.md#EARS-REQ-007`, `@ears SPEC.md#EARS-REQ-008`, `PLAN.md#Section 2.6`
- **Input and expected outcome:**
  - *Input:* Chưa có giao diện cho phép thay file mới mà giữ nguyên metadata, hoặc sửa metadata mà giữ nguyên file.
  - *Expected Outcome:*
    1. `ReplaceDocumentFileModal.tsx`: Cho phép chọn tệp mới, cảnh báo minh bạch người dùng: "Tệp cũ trên Cloud S3 sẽ được xóa vĩnh viễn ngay lập tức để hoàn trả dung lượng Quota. Toàn bộ siêu dữ liệu (Tiêu đề, Tác giả, Ngày phát hành, Từ khóa...) được giữ nguyên 100%".
    2. `EditDocumentMetadataModal.tsx`: Cho phép chỉnh sửa Title, Release Date, Keywords, Abstract, Description mà không ảnh hưởng đến tệp nhị phân hiện tại.
- **Layer and file boundary:**
  - `Cloud-DMS-FE/src/features/user/components/ReplaceDocumentFileModal.tsx`
  - `Cloud-DMS-FE/src/features/user/components/EditDocumentMetadataModal.tsx`
  - `Cloud-DMS-FE/src/features/user/components/index.ts`
- **Owner and dependencies:** Frontend Engineer; `blockedBy: T011`
- **Estimated effort:** 2.5 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  - Exact command: `npm run build`
- **Scope category:** `ui component/mutation modal`
- **Human checkpoint:** N/A
- **Shared contract and sync-back:** N/A
- **High-risk review route:** N/A
- **Post-code review:** required.
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### T015 [COMPLETED] — Component Modal Gia Hạn Thời Hạn Lưu Trữ (`ExtendRetentionModal.tsx`)
- **Intent reference:** `@ears SPEC.md#EARS-REQ-010`, `PLAN.md#Section 2.6`
- **Input and expected outcome:**
  - *Input:* Chưa có giao diện giúp chủ sở hữu gia hạn thời gian lưu trữ khi nhận cảnh báo 7 ngày.
  - *Expected Outcome:* Component `ExtendRetentionModal.tsx` hiển thị ngày hết hạn hiện tại, cung cấp các nút chọn nhanh (+30 ngày, +60 ngày, +90 ngày, +180 ngày, +365 ngày) hoặc nhập số ngày tùy chỉnh, tính toán và hiển thị trực quan ngày hết hạn mới sau khi gia hạn; gọi API `extendRetention` và cập nhật lại trạng thái tài liệu.
- **Layer and file boundary:**
  - `Cloud-DMS-FE/src/features/user/components/ExtendRetentionModal.tsx`
  - `Cloud-DMS-FE/src/features/user/components/index.ts`
- **Owner and dependencies:** Frontend Engineer; `blockedBy: T011`
- **Estimated effort:** 1.5 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  - Exact command: `npm run build`
- **Scope category:** `ui component/lifecycle action`
- **Human checkpoint:** N/A
- **Shared contract and sync-back:** N/A
- **High-risk review route:** N/A
- **Post-code review:** required.
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### T016 [COMPLETED] — Tích Hợp Vào Giao Diện Chính `DriveView.tsx` & `SharedFilesView.tsx`
- **Intent reference:** `@ears SPEC.md#EARS-REQ-001`, `@ears SPEC.md#EARS-REQ-011`, `PLAN.md#Section 2.6 & 4`
- **Input and expected outcome:**
  - *Input:* `DriveView.tsx` chỉ có nút tải tệp thông thường; context menu chưa có tùy chọn "Chi tiết tài liệu / Metadata"; `SharedFilesView.tsx` chưa hiển thị thông tin metadata đính kèm.
  - *Expected Outcome:*
    1. Bổ sung nút "Nộp tài liệu" (Document Submission) nổi bật cạnh nút Upload hiện tại trong `DriveView.tsx` kèm phím tắt hoặc icon phân biệt (FileText).
    2. Thêm hành động "Chi tiết tài liệu" (Document Metadata) vào menu ngữ cảnh (Context Menu) và danh sách hành động của từng file item trong Drive.
    3. Trong `SharedFilesView.tsx`, hiển thị badge/tag tóm tắt siêu dữ liệu (Tiêu đề, Tác giả, Từ khóa) cho các tài liệu được chia sẻ có metadata.
- **Layer and file boundary:**
  - `Cloud-DMS-FE/src/features/user/views/DriveView.tsx`
  - `Cloud-DMS-FE/src/features/user/views/SharedFilesView.tsx`
- **Owner and dependencies:** Frontend Engineer; `blockedBy: T012, T013, T014, T015`
- **Estimated effort:** 2.5 hours
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  - Exact command: `npm run build`
- **Scope category:** `ui view integration`
- **Human checkpoint:** required; Kiểm tra giao diện người dùng thực tế và trải nghiệm luồng nộp tài liệu 1 bước.
- **Shared contract and sync-back:** N/A
- **High-risk review route:** N/A
- **Post-code review:** required.
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

## 3. Quản Trị Rủi Ro Kỹ Thuật Khi Thực Thi

| Task | Rủi ro tiềm tàng | Biện pháp kiểm soát & ngăn chặn |
| :--- | :--- | :--- |
| **T003** | Lệnh bồi hoàn `PermanentDeleteFileCommand` gặp ngoại lệ khi đang rollback. | Bao bọc lệnh rollback trong khối `try-catch` riêng biệt, ghi nhận `AuditLog` cảnh báo bảo mật và thêm bản ghi vào `DocumentOutboxMessage` như cơ chế bảo hiểm thứ cấp. |
| **T004** | Xung đột dung lượng Quota khi kích thước file mới nhỏ hơn hoặc lớn hơn file cũ. | Tính toán độ chênh lệch có dấu `deltaBytes = newSize - oldSize`. Nếu `deltaBytes > 0`, kiểm tra `TryAcquireAsync(deltaBytes)`. Nếu `deltaBytes < 0`, gọi `ReleaseAsync(Math.Abs(deltaBytes))`. |
| **T009** | Worker quét hàng loạt file hết hạn làm chậm truy vấn của người dùng. | Bắt buộc chia lô `Take(500)`, sử dụng `AsNoTracking()` và tận dụng chỉ mục `IX_FileEntries_RetentionCheck`. |
| **T012** | Người dùng chọn file dung lượng lớn làm treo trình duyệt khi tạo form. | Sử dụng luồng tải `FormData` chuẩn của trình duyệt, hiển thị progress bar qua sự kiện `onUploadProgress` của Axios. |
| **T014** | Người dùng nhầm lẫn việc thay file mới sẽ bị mất dữ liệu mô tả trước đó. | Hiển thị hộp thoại cảnh báo với badge thông tin rõ ràng: "Siêu dữ liệu được giữ nguyên 100%, chỉ có file vật lý cũ trên Cloud S3 được xóa vĩnh viễn để bảo toàn Quota". |

---

## 4. AI Recommendation & Human Final Review

### AI Agent Recommendation
- **Status:** `APPROVED`
- **Assessment:** Tài liệu phân rã công việc TASKS.md phiên bản 1.3.0 gồm 16 nhiệm vụ nguyên tử (T001 -> T016), bảo đảm:
  1. Tuân thủ 100% nguyên tắc Clean Architecture và quy chuẩn SDD/ADD.
  2. Toàn bộ phần Backend (T001 -> T010) đã hoàn thành và kiểm thử tự động 12/12 pass.
  3. Bổ sung trọn vẹn 6 tasks Frontend (T011 -> T016) chuẩn React 19 + TypeScript + Tailwind CSS v4.
  4. Trải nghiệm người dùng đạt chuẩn: Nộp tài liệu 1 bước nguyên tử, Author badge từ JWT, Zero-Waste Storage xóa S3 cũ, Hard Purge khi quá hạn, cảnh báo sao lưu trước 7 ngày.
- **Next Step:** Tiến hành triển khai chi tiết mã nguồn Frontend T011 -> T016.

### Human Final Review
- **Reviewer:** Human Project Owner (@arch-board)
- **Decision:** APPROVED — Phê duyệt TASKS.md v1.3.0 gồm toàn bộ các tasks Frontend T011 -> T016. Cho phép triển khai mã nguồn Frontend ngay lập tức.
- **Timestamp:** 2026-11-03T17:10:00+07:00
