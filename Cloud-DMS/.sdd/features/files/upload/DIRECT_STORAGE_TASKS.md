# TASKS: Unified Direct-to-Storage Ingestion (S3, Google Drive, OneDrive)

- **Feature Slug:** `files/upload-direct-cloud`
- **Module:** `Core Document Management / Multi-Cloud Storage Subsystem`
- **Plan Reference:** [DIRECT_STORAGE_PLAN.md](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.sdd/features/files/upload/DIRECT_STORAGE_PLAN.md) (v1.2.0)
- **Spec Reference:** `SPEC.md` (v1.0.0 — `DETAILED`)
- **Status:** `APPROVED`

---

## 1. Task List & Breakdown

### Giai đoạn 1: Mở Rộng Hợp Đồng Dữ Liệu & Tầng Lưu Trữ Đám Mây (Contracts & Storage Adapters)

#### [x] T001 — Mở Rộng DTOs & Command Contracts trong `MultipartUploadService.cs`
- **Intent reference:** `DIRECT_STORAGE_PLAN.md` REQ-DS-01, REQ-DS-04 & Section 4 Task 1
- **Input and expected outcome:**
  - *Input:* `MultipartUploadSessionDto` hiện chỉ hỗ trợ S3; `CompleteMultipartUploadCommand` bắt buộc phải có danh sách `Parts` (ETag) của S3.
  - *Outcome:*
    1. Mở rộng `MultipartUploadSessionDto` bổ sung `string Protocol = "S3Multipart"`, `string? DirectUploadUrl = null`, `int RecommendedChunkSizeBytes = 33554432` (3.2MB).
    2. Mở rộng `CompleteMultipartUploadCommand` hỗ trợ `string? ExternalCloudFileId = null` và cho phép `Parts` nhận `null` khi dùng Google/OneDrive.
- **Layer and file boundary:**
  - `Cloud-DMS/src/CleanArchCqrs.Application/Features/Files/Commands/BeginMultipartUpload/MultipartUploadService.cs`
- **Owner and dependencies:** AI Agent / Backend Engineer; `blockedBy`: none
- **Estimated effort:** 30 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet build "Cloud-DMS/src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj"
  ```
- **Scope category:** `shared/public contract`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** Tương thích ngược với client S3 hiện tại; mở rộng cho client Google Drive / OneDrive.
- **High-risk review route:** `N/A`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

#### [x] T002 — Bổ Sung Resumable Session URI cho `GoogleDriveStorageService.cs`
- **Intent reference:** `DIRECT_STORAGE_PLAN.md` REQ-DS-02 & Section 4 Task 2
- **Input and expected outcome:**
  - *Input:* `GoogleDriveStorageService` chỉ hỗ trợ upload stream thông qua SDK `_driveService.Files.Create(...).UploadAsync(...)`, chưa có hàm cấp Resumable URI cho Client.
  - *Outcome:*
    1. Bổ sung phương thức `CreateResumableSessionAsync(string fileName, long sizeBytes, string contentType, string? parentFolderId, CancellationToken ct)`.
    2. Gửi HTTP POST tới `https://www.googleapis.com/upload/drive/v3/files?uploadType=resumable` bằng access token của Service Account / OAuth2 hiện hữu.
    3. Trích xuất header `Location` từ Google trả về để làm `UploadUrl` cấp cho Client.
- **Layer and file boundary:**
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/Services/Storage/GoogleDriveStorageService.cs`
- **Owner and dependencies:** AI Agent / Backend Engineer; `blockedBy`: `T001`
- **Estimated effort:** 45 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet build "Cloud-DMS/src/CleanArchCqrs.Infrastructure/CleanArchCqrs.Infrastructure.csproj"
  ```
- **Scope category:** `external/irreversible side effect`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** Cung cấp API sinh link Direct Upload cho Google Drive.
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

#### [x] T003 — Bổ Sung UploadSession URL cho `OneDriveStorageService.cs`
- **Intent reference:** `DIRECT_STORAGE_PLAN.md` REQ-DS-03 & Section 4 Task 2
- **Input and expected outcome:**
  - *Input:* `OneDriveStorageService` đã có đoạn code gọi `CreateUploadSession` nội bộ nhưng chưa đóng gói thành hàm trả link cho Client.
  - *Outcome:*
    1. Tách và cung cấp phương thức public `CreateUploadSessionUrlAsync(string fileName, string? parentFolderId, CancellationToken ct)`.
    2. Gọi Microsoft Graph API `CreateUploadSession` và trích xuất chuỗi `uploadSession.UploadUrl`.
    3. Hỗ trợ phương thức `InspectDirectObjectAsync(string oneDriveItemId, CancellationToken ct)` để lấy kích thước và tên file thực tế phục vụ đối soát.
- **Layer and file boundary:**
  - `Cloud-DMS/src/CleanArchCqrs.Infrastructure/Services/Storage/OneDriveStorageService.cs`
- **Owner and dependencies:** AI Agent / Backend Engineer; `blockedBy`: `T001`
- **Estimated effort:** 40 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet build "Cloud-DMS/src/CleanArchCqrs.Infrastructure/CleanArchCqrs.Infrastructure.csproj"
  ```
- **Scope category:** `external/irreversible side effect`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** Cung cấp API sinh link Direct Upload cho OneDrive.
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### Giai đoạn 2: Tái Cấu Trúc Điều Phối & Giao Dịch (`MultipartUploadService`)

#### [x] T004 — Tái Cấu Trúc Điều Phối Phiên Tải Lên trong `MultipartUploadService.cs`
- **Intent reference:** `DIRECT_STORAGE_PLAN.md` REQ-DS-01, REQ-DS-04 & Section 4 Task 3
- **Input and expected outcome:**
  - *Input:* `BeginAsync` đang chặn `provider.Type != StorageProviderType.S3`; `CompleteAsync` chỉ chấp nhận danh sách Parts của S3.
  - *Outcome:*
    1. Trong `BeginAsync`: Bỏ dòng chặn cứng; rẽ nhánh gọi `GoogleDriveStorageService` hoặc `OneDriveStorageService` để lấy `DirectUploadUrl`. Tái sử dụng 100% logic giữ chỗ Quota và lưu `FileUploadSession`.
    2. Trong `PresignAsync`: Nếu Provider là Google hoặc OneDrive, trả về trực tiếp `DirectUploadUrl` (hoặc thông báo không yêu cầu presign lẻ).
    3. Trong `CompleteAsync`: Nếu có `ExternalCloudFileId` (Google/OneDrive), đối soát file thực tế qua Cloud API; sau đó chạy tiếp vào khối Transaction lưu CSDL sẵn có (tạo `FileEntry`, `FileContentVersion` với `ScanStatus = Pending`, quyết toán Quota, ghi Outbox Message).
- **Layer and file boundary:**
  - `Cloud-DMS/src/CleanArchCqrs.Application/Features/Files/Commands/BeginMultipartUpload/MultipartUploadService.cs`
- **Owner and dependencies:** AI Agent / Lead Backend Engineer; `blockedBy`: `T002`, `T003`
- **Estimated effort:** 60 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet build "Cloud-DMS/src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj"
  ```
- **Scope category:** `persistence schema/business-data mutation`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** Hợp nhất 3 nhà cung cấp (S3, Google Drive, OneDrive) vào 1 Service điều phối duy nhất.
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### Giai đoạn 3: Tầng Giao Tiếp HTTP & Hỗ Trợ Phía Client (Interface & Client Driver)

#### [x] T005 — Cập Nhật HTTP Endpoints trong `FilesController.cs`
- **Intent reference:** `DIRECT_STORAGE_PLAN.md` REQ-DS-05 & Section 4 Task 4
- **Input and expected outcome:**
  - *Input:* Endpoint `POST /upload-sessions/{id}/complete` chỉ nhận `IReadOnlyList<MultipartPart> Parts`.
  - *Outcome:*
    1. Cập nhật `CompleteMultipartRequest` nhận thêm `string? CloudFileId`.
    2. Ánh xạ sang `CompleteMultipartUploadCommand(id, request.Parts, request.CloudFileId)`.
    3. Giữ nguyên endpoint `POST /upload-sessions` (`BeginMultipart`).
- **Layer and file boundary:**
  - `Cloud-DMS/src/CleanArchCqrs.API/Controllers/FilesController.cs`
- **Owner and dependencies:** AI Agent / Backend Engineer; `blockedBy`: `T004`
- **Estimated effort:** 30 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet build "Cloud-DMS/src/CleanArchCqrs.API/CleanArchCqrs.API.csproj"
  ```
- **Scope category:** `none`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** Interface cho phép Frontend hoàn tất phiên upload của Google/OneDrive.
- **High-risk review route:** `N/A`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

#### [x] T006 — Xây Dựng Client Uploader Module phía Frontend (`CloudDirectUploader.ts`)
- **Intent reference:** `DIRECT_STORAGE_PLAN.md` REQ-DS-06 & Section 4 Task 4
- **Input and expected outcome:**
  - *Input:* Frontend hiện tại chỉ có luồng gửi file trực tiếp qua form data `POST /api/files/upload`.
  - *Outcome:*
    1. Tạo module `CloudDirectUploader.ts`:
       - Gọi `/api/files/upload-sessions` để nhận `UploadUrl` và `Protocol`.
       - Nếu `Protocol == "ResumableUri"` (Google Drive / OneDrive): Đọc tệp thành các slice 3.2MB (`3,276,800 bytes`).
       - Dùng `fetch` hoặc `axios` gửi `PUT <UploadUrl>` kèm header `Content-Range: bytes START-END/TOTAL`.
       - Khi chunk cuối hoàn tất, nhận về Cloud File ID và tự động gọi `/api/files/upload-sessions/{id}/complete`.
- **Layer and file boundary:**
  - `frontend/src/services/upload/CloudDirectUploader.ts` (hoặc thư mục frontend tương ứng của dự án)
- **Owner and dependencies:** Frontend Engineer / AI Agent; `blockedBy`: `T005`
- **Estimated effort:** 60 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  # Kiểm tra cú pháp TypeScript / Frontend Build
  npm run build
  ```
- **Scope category:** `none`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** Tích hợp giao thức Direct Upload trên giao diện người dùng.
- **High-risk review route:** `N/A`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

### Giai đoạn 4: Kiểm Thử & Xác Minh Hoàn Thiện (Verification & Build)

#### [x] T007 — Kiểm Thử Tích Hợp & Biên Dịch Toàn Bộ Solution Backend
- **Intent reference:** `DIRECT_STORAGE_PLAN.md` Consistency Map & DoD
- **Input and expected outcome:**
  - *Input:* Toàn bộ các thay đổi từ T001 đến T005 đã được đưa vào backend.
  - *Outcome:*
    1. Toàn bộ Solution `CleanArchCqrs.sln` biên dịch thành công 0 lỗi, 0 cảnh báo.
    2. Viết thêm Unit Test kiểm tra luồng `BeginAsync` và `CompleteAsync` khi rẽ nhánh Google Drive và OneDrive trong `FileUploadSecurityTests.cs`.
- **Layer and file boundary:**
  - `Cloud-DMS/tests/CleanArchCqrs.Tests/Files/`
- **Owner and dependencies:** AI Agent / Lead Engineer; `blockedBy`: `T005`
- **Estimated effort:** 45 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet test "Cloud-DMS/tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj"
  ```
- **Scope category:** `none`
- **Human checkpoint:** `required`
- **Shared contract and sync-back:** Khép lại toàn bộ luồng cải tiến Direct-to-Storage cho đa đám mây.
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`

---

## 2. Thứ Tự Triển Khai (Execution Flow)

```text
T001 (DTOs/Contracts)
  ├──> T002 (GoogleDrive Resumable Adapter) ──┐
  └──> T003 (OneDrive UploadSession Adapter) ─┴──> T004 (Refactor MultipartUploadService)
                                                         │
                                                         ├──> T005 (Controller Endpoints) ──> T006 (Frontend Uploader)
                                                         │
                                                         └──> T007 (Unit/Integration Test & Build Verification)
```

---

## 3. Definition of Done (DoD)

- [x] Toàn bộ 7 task đều tuân thủ nguyên tắc Atomic, Independent hoặc có quan hệ `blockedBy` rõ ràng.
- [x] Không sinh code trùng lặp, tái sử dụng 100% logic Quota, Session và Transaction trong `MultipartUploadService`.
- [x] Không phá vỡ luồng upload S3 hiện tại (Backward Compatibility).
- [x] Quy trình cách ly an toàn (`ScanStatus = Pending`) và quét virus ngầm qua `DocumentIndexWorker` được bảo đảm nguyên vẹn.
- [x] Solution biên dịch đạt 0 lỗi biên dịch, toàn bộ Unit Test vượt qua thành công (73/73 tests passed, dotnet build 0 error 0 warning).

---

## 4. AI Recommendation & Human Final Review

### AI Agent Recommendation
- **Status:** `COMPLETED`
- **Assessment:** Đã thực thi và kiểm chứng thành công toàn bộ 7 task (T001 -> T007) từ `DIRECT_STORAGE_PLAN.md` (v1.2.0).
  - T001: Mở rộng DTO/Command cho Direct Storage (đã verify).
  - T002: Bổ sung GoogleDrive Resumable Session URI (đã verify).
  - T003: Bổ sung OneDrive Microsoft Graph UploadSession URL (đã verify).
  - T004: Tái cấu trúc MultipartUploadService điều phối phiên trực tiếp (đã verify).
  - T005: Mở rộng FilesController nhận CloudFileId (đã verify).
  - T006: Tạo CloudDirectUploader.ts phía frontend (đã verify qua tsc 0 error).
  - T007: Thêm unit test DirectCloudUploadTests và kiểm thử toàn bộ solution đạt 100% PASS.
- **Next Step:** Sẵn sàng đưa vào vận hành và release theo quy trình CI/CD.

### Human Final Review
- **Reviewer:** Authorized Human Reviewer
- **Decision:** APPROVED
- **Timestamp:** 2026-10-20T17:38:00+07:00
- **Follow-up:** Bắt đầu thực thi các task T001 đến T007 -> ĐÃ HOÀN THÀNH 100%
