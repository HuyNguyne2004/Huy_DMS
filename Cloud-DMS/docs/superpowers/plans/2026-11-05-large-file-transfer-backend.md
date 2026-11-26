# Backend: Truyền file dung lượng lớn — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Backend cho phép upload và tải về file đến 250 GiB: chia phần, tải tiếp, server không giữ dữ liệu file trong RAM. Đồng thời sửa 4 lỗ hổng trên đường upload trực tiếp hiện có và áp chính sách cho file quá lớn để quét virus.

**Architecture:**
- Giữ nguyên `MultipartUploadService` (idempotency, lease, đối soát).
- Phần riêng của file lớn đặt trong các lớp nhỏ mới:
  - `LargeUploadPolicy`: phân luồng, giới hạn, kích thước phần.
  - `UploadSessionLifecycle`: hạn phiên.
  - `CompletedObjectVerifier`: server tự xác định object, kiểm tra kích thước và chữ ký file.
  - `DownloadLinkService`: link tải.
- Nhà cung cấp lưu trữ được mở rộng qua `IMultipartObjectStorage` và một interface mới `IDirectDownloadStorage`.
- Quy tắc "chưa quét sạch thì không đọc" được giữ ở lõi. Thêm một "cổng quét" (`FileScanGate`) để danh sách và link tải chấp nhận `TooLargeToScan`, còn `FileRead` thông thường không đổi.

**Tech Stack:** .NET 8, EF Core 8 (MySQL, migrations trong `src/CleanArchCqrs.Infrastructure/Migrations`), MediatR, AWSSDK.S3, Google Drive API v3, Microsoft Graph, xUnit + FluentAssertions + Moq + EF InMemory.

**Spec:** `Cloud-DMS/docs/superpowers/specs/2026-11-05-large-file-transfer-design.md`.

**Plan đi kèm:** `2026-11-05-large-file-transfer-frontend.md` dùng bảng hợp đồng API ở cuối plan này.

**Nhánh:** tạo `feature/large-file-transfer` từ `anhThanh_offbroard` (đã chứa `main` mới nhất). File `src/CleanArchCqrs.API/appsettings.json` đang có mật khẩu MySQL cá nhân chưa commit. **Không bao giờ** `git add` file đó, chỉ add đúng các file của từng task.

## Global Constraints

- Ngưỡng phân luồng: `Upload:LargeFileThresholdBytes = 104857600`. `SizeBytes ≤ ngưỡng` ⇒ bắt buộc `ArchiveKind ∈ {file, folder, batch}`. `SizeBytes > ngưỡng` ⇒ bắt buộc `ArchiveKind = null`.
- Mặc định cấu hình (spec 5.8):
  - `Upload:MaxStorageBytes = 268435456000`
  - `Upload:MaxStagingBytesPerProvider = 1099511627776` (phải ≥ `MaxStorageBytes`, kiểm tra lúc khởi động)
  - `Upload:SessionIdleTimeout = 24:00:00`
  - `Upload:SessionMaxLifetime = 7.00:00:00`
  - `Upload:MaxActiveLargeSessionsPerUser = 3`
  - `Upload:S3PartConcurrency = 4`
  - `Download:LargeFileLinkLifetime = 01:00:00`
  - `Download:MaxProxiedPerUser = 2`, `Download:MaxProxiedPerTenant = 10`
- Giới hạn file theo nhà cung cấp:
  - S3 và Google Drive: `5497558138880` (5 TiB).
  - OneDrive: `268435456000` (250 GiB).
- Kích thước phần:
  - S3: `max(8 MiB, ceilToMiB(ceil(size / 9000)))`.
  - Google Drive: `16777216`.
  - OneDrive: `10485760`.
- Đường file lớn: kích thước object hoàn tất phải **bằng đúng** `ReservedBytes`.
- `FileScanStatus.TooLargeToScan` thêm vào **cuối** enum (giá trị số `4`).
- Không đường xử lý nào được đọc toàn bộ object vào `MemoryStream`/`byte[]`. Bộ đệm tối đa 16 MiB cho mỗi lần đọc.
- URL phiên resumable (Google/OneDrive), `downloadUrl` của OneDrive và vé tải không được xuất hiện trong log hay thông báo lỗi.
- Hành động trong `AuditLog`:
  - `"UnscannedLargeFileDownload"`
  - `"LargeUploadRejectedSignature"`
  - `"UploadCompletionObjectMismatch"`
  - `"TenantUnscannedDownloadPolicyChanged"`
  - `"StorageProviderUploadLimited"`
- Thông báo lỗi trả cho người dùng bằng tiếng Việt. Mã lỗi máy đọc được bằng tiếng Anh, trả trong trường `code`.
- Lệnh test: `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~<Tên>"`. Mỗi task kết thúc bằng `dotnet build` không có lỗi mới và chạy lại toàn bộ `tests/CleanArchCqrs.Tests/Files`.
- Commit message kết thúc bằng `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.

## Review Focus

1. **Đúng ngưỡng 100 MiB:**
   - 104857600 byte ⇒ đường zip.
   - 104857601 byte ⇒ đường file lớn.
   - Gửi sai `ArchiveKind` ở một trong hai phía ⇒ 400 `UPLOAD_ROUTE_MISMATCH`, không mở phiên nào trên cloud.
   - Test thêm ở Task 5.
2. **Mất phản hồi ở bước `complete` rồi gửi lại:** lần gửi thứ hai trả **cùng** `FileId`/`DocumentVersion`. Quota không bị trừ lần nữa, không tạo `FileEntry` thứ hai. Áp dụng cả khi object được server tự xác định. Test thêm ở Task 1.
3. **Tên file Unicode hoặc có ký tự OneDrive cấm** (ví dụ `Báo cáo: Q3?.mp4`, tên 300 ký tự): item trên OneDrive có tên đã làm sạch, đường dẫn hợp lệ. Tên hiển thị trong hệ thống giữ nguyên tên gốc. Test thêm ở Task 12.
4. **Phiên hết hạn trong lúc người dùng đang tạm dừng:**
   - `heartbeat`, `parts/{n}/url` và `complete` trả 410 `UPLOAD_SESSION_EXPIRED`, không phải 500.
   - `GET /files/upload-sessions/{id}` vẫn trả trạng thái `Expired` để FE hiển thị.
   - Test thêm ở Task 6.
5. **Người dùng mất quyền thư mục đích giữa lúc upload:** `complete` bị từ chối như hiện tại. Phiên chuyển `Failed`, quota được hoàn lại, object trên cloud bị xoá, không còn file mồ côi. Test thêm ở Task 9.

---

### Task 1: Server tự xác định object khi hoàn tất (sửa B1, S3 dùng `ListParts`)

**Files:**
- Modify: `src/CleanArchCqrs.Application/Common/Interfaces/IMultipartObjectStorage.cs`
- Modify: `src/CleanArchCqrs.Infrastructure/Services/Storage/S3StorageService.cs`, `GoogleDriveStorageService.cs`, `OneDriveStorageService.cs`
- Create: `src/CleanArchCqrs.Application/Features/Files/Commands/BeginMultipartUpload/CompletedObjectVerifier.cs`
- Modify: `src/CleanArchCqrs.Application/Features/Files/Commands/BeginMultipartUpload/MultipartUploadService.cs` (`CompleteAsync`, dòng 292–398)
- Test: `tests/CleanArchCqrs.Tests/Files/LargeUpload/CompletionObjectResolutionTests.cs`
- Modify (fake trong test cũ): `tests/CleanArchCqrs.Tests/Files/MultipartReplaceQuotaTests.cs` và `DirectCloudUploadTests.cs`. Chỉ thêm `Setup` cho method mới, **không** đổi assertion.

**Interfaces:**
- Produces:
  - Trong `IMultipartObjectStorage`:
    - `Task<UploadProgress> GetProgressAsync(string key, string uploadId, long declaredSize, CancellationToken ct)`
    - `Task<ResolvedObject?> ResolveCompletedAsync(string key, string uploadId, long declaredSize, CancellationToken ct)`
  - `public sealed record UploadProgress(long ReceivedBytes, IReadOnlyList<MultipartPart> Parts, bool IsComplete)`. `Parts` chỉ có dữ liệu với S3. `ReceivedBytes` là tổng byte đã nhận.
  - `public sealed record ResolvedObject(string ObjectKey, long SizeBytes, string ContentType, string? ProviderHash)`
  - `CompletedObjectVerifier.ResolveAsync(FileUploadSession session, IMultipartObjectStorage storage, string? clientHint, CancellationToken ct) -> Task<ResolvedObject>`. Ném `UploadCompletionMismatchException` (lớp mới trong `Application/Common/Exceptions`) khi gợi ý từ client khác kết quả server tự tìm, hoặc khi chưa có object.

**Cách mỗi nhà cung cấp hiện thực:**

| Nhà cung cấp | `GetProgressAsync` | `ResolveCompletedAsync` |
|---|---|---|
| S3 | `ListParts` (phân trang), mỗi phần thành `MultipartPart(Number, ETag)`. | Nếu `HEAD key` có thì trả object đó. Nếu chưa có thì lấy `GetProgressAsync` → `CompleteMultipartUpload` bằng danh sách đó → `HEAD`. |
| Google Drive | `PUT` rỗng `Content-Range: bytes */{declaredSize}`. 308 thì đọc header `Range` để biết byte đã nhận. 200/201 thì phiên đã xong. | Cùng request trên. 200/201 thì đọc `id`, `size`, `mimeType`, `md5Checksum` từ body. |
| OneDrive | `GET {uploadUrl}` → `nextExpectedRanges`. 404 sau khi xong thì `IsComplete = true`. | `Drives[driveId].Root.ItemWithPath(key)` → `id`, `size`, `file.hashes.quickXorHash`. |

- [ ] **Step 1: Viết test thất bại** trong `CompletionObjectResolutionTests` (dựng service theo mẫu `BuildService`/`Seed`/`SetupStorage` của `MultipartReplaceQuotaTests`, chép sang một `LargeUploadTestHarness` dùng chung trong cùng thư mục):
  - `GoogleCompletion_IgnoresClientIdAndUsesServerResolvedObject`: client gửi `CloudFileId = "victim-file"`, storage `ResolveCompletedAsync` trả `ObjectKey = "real-file"`. Kỳ vọng:
    - hoàn tất bị từ chối với `UploadCompletionMismatchException`;
    - có `AuditLog.Action == "UploadCompletionObjectMismatch"`;
    - không có `FileEntry` nào được tạo.
  - `GoogleCompletion_WithoutClientHint_UsesResolvedKey`: `CloudFileId = null` ⇒ `FileEntry.StorageKey == "real-file"`.
  - `S3Completion_UsesListPartsNotClientEtags`: client gửi `Parts = [ (1,"etag-part-1") ]`, `GetProgressAsync` trả `[ (1,"abc"), (2,"def") ]`. Kỳ vọng `CompleteAsync` của storage được gọi với đúng `[ (1,"abc"), (2,"def") ]`.
  - `RepeatCompletion_AfterLostResponse_ReturnsSameFileWithoutDoubleQuota` (Review Focus 2): gọi `CompleteAsync` hai lần ⇒ cùng `FileId`/`DocumentVersion`, đúng 1 `FileEntry`, `QuotaAllocation.UsedBytes` không đổi sau lần 2.
- [ ] **Step 2: Chạy test, kỳ vọng FAIL.** `dotnet test tests/CleanArchCqrs.Tests --filter "FullyQualifiedName~CompletionObjectResolutionTests"`. Expected: lỗi biên dịch vì thiếu `ResolveCompletedAsync`.
- [ ] **Step 3: Hiện thực.**
  - Thêm 2 method vào interface và 3 nhà cung cấp theo bảng trên.
  - Viết `CompletedObjectVerifier`.
  - Trong `CompleteAsync`:
    - Bỏ việc ghi `ObjectKey = resolvedCloudFileId` lúc claim.
    - `manifestHash` tính từ `session.Id` + kết quả resolve, **không** từ dữ liệu client.
    - Thay khối `InspectAsync`/`CompleteAsync`(storage) bằng `CompletedObjectVerifier.ResolveAsync`.
    - Ghi `ObjectKey`, `SizeBytes`, `Hash = ProviderHash ?? ""` từ kết quả này.
  - Ghi `AuditLog` mismatch bằng `db.AuditLogs.Add` trước khi ném.
  - Ở `FilesController.CompleteMultipart`: bắt `UploadCompletionMismatchException` ⇒ 409 `{ code: "UPLOAD_OBJECT_MISMATCH", message: "Tệp đã tải lên không khớp với phiên upload." }`.
- [ ] **Step 4: Chạy test, kỳ vọng PASS** (lệnh như Step 2), sau đó chạy toàn bộ `--filter "FullyQualifiedName~CleanArchCqrs.Tests.Files"`. Expected: tất cả PASS.
- [ ] **Step 5: Commit** `fix(upload): server tu xac dinh object khi hoan tat, khong tin ID tu trinh duyet`.

---

### Task 2: Khai báo kích thước với Google, chặn đuôi cấm, kích thước bằng đúng (sửa B2–B4)

**Files:**
- Modify: `IMultipartObjectStorage.BeginAsync` → `Task<string> BeginAsync(string key, string contentType, string? parentFolderId, long sizeBytes, CancellationToken ct)`. Sửa cả 3 nhà cung cấp và mọi chỗ gọi.
- Modify: `GoogleDriveStorageService.BeginAsync` truyền `sizeBytes` vào `CreateResumableSessionAsync` (header `X-Upload-Content-Length`).
- Modify: `MultipartUploadService.BeginAsync`: với `ArchiveKind == null`, gọi `UploadFileCommandValidator.IsAllowedExtension(FileName)`, sai thì ném `BlockedExtensionException` (lớp mới trong `Application/Common/Exceptions`). `FilesController.BeginMultipart` bắt lỗi này và trả 400 `{ code: "BLOCKED_EXTENSION", message: "Loại tệp này không được phép tải lên." }`.
- Modify: `CompletedObjectVerifier` (Task 1): với phiên `ArchiveKind == null`, bắt buộc `SizeBytes == session.ReservedBytes`.
- Test: `tests/CleanArchCqrs.Tests/Files/LargeUpload/UploadHardeningTests.cs`

- [ ] **Step 1: Viết test thất bại:**
  - `GoogleBegin_SendsDeclaredLength`: verify `BeginAsync(..., sizeBytes: 200_000_000, ...)` được gọi.
  - `RawBegin_BlockedExtension_Rejected`: `"setup.EXE"`, 200 MB, `ArchiveKind = null` ⇒ `BlockedExtensionException`, không gọi `BeginAsync` của storage, không giữ chỗ quota.
  - `RawComplete_SizeOffByOne_Rejected`: đặt trước 200_000_000, object thực 199_999_999 ⇒ `InvalidOperationException`, không có `FileEntry`.
- [ ] **Step 2: Chạy test, kỳ vọng FAIL.**
- [ ] **Step 3: Hiện thực** như phần Files.
- [ ] **Step 4: Chạy test, kỳ vọng PASS**, và toàn bộ `CleanArchCqrs.Tests.Files` vẫn PASS.
- [ ] **Step 5: Commit** `fix(upload): khai bao kich thuoc voi Google, chan duoi cam, kich thuoc phai bang dung`.

---

### Task 3: OneDrive tải về không nạp vào RAM (sửa H9)

**Files:**
- Modify: `OneDriveStorageService.DownloadFileAsync` (dòng 296–311).
- Test: `tests/CleanArchCqrs.Tests/Files/LargeUpload/StreamingDownloadContractTests.cs`

- [ ] **Step 1: Viết test thất bại** `OneDriveDownload_ReturnsProviderStreamWithoutBuffering`. Dùng một `HttpMessageHandler` giả trả luồng 64 MiB sinh dần (không dựng sẵn mảng). Assert:
  - stream trả về **không** phải `MemoryStream`;
  - đọc 1 byte đầu thành công trước khi handler phát hết dữ liệu.

  Nếu `GraphServiceClient` khó giả lập thì chuyển `DownloadFileAsync` sang dùng `@microsoft.graph.downloadUrl` + `RangeClient` (cùng cách `OpenRangeAsync` đang làm) để test được qua handler.
- [ ] **Step 2: Chạy test, kỳ vọng FAIL.**
- [ ] **Step 3: Hiện thực.** Trả luồng gốc bọc trong `LimitedReadStream` (như Google). Rà thêm `DownloadFileAsync`/`OpenRangeAsync` của mọi nhà cung cấp và sửa mọi chỗ còn `CopyToAsync(memoryStream)`.
- [ ] **Step 4: Chạy test, kỳ vọng PASS.**
- [ ] **Step 5: Commit** `fix(onedrive): tai ve theo luong, khong nap ca file vao RAM`.

---

### Task 4: Cấu hình, migration, giá trị trạng thái mới

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/Files/LargeUpload/LargeUploadOptions.cs`. Gồm các thuộc tính đúng tên và mặc định ở Global Constraints. Bind từ section `Upload` và `Download`. Validate lúc khởi động (`ValidateOnStart`): `MaxStagingBytesPerProvider >= MaxStorageBytes`, mọi giá trị > 0.
- Modify: `src/CleanArchCqrs.Infrastructure/DependencyInjection/DependencyInjection.cs` (đăng ký options). `MultipartUploadService` đọc từ options thay vì `configuration[...]` thô.
- Modify: `src/CleanArchCqrs.Domain/Entities/FileUploadSession.cs`: thêm `IsLargeFile`, `PartSizeBytes`, `TotalParts`, `LastActivityAt`, `AbsoluteExpiresAt`, `ProviderSessionExpiresAt`, `ChecksumAlgorithm`, `ReportedUploadedBytes` (kiểu theo spec 5.8).
- Modify: `src/CleanArchCqrs.Domain/Enums/FileScanStatus.cs`: thêm `TooLargeToScan` ở cuối.
- Modify: `src/CleanArchCqrs.Domain/Entities/FileEntry.cs`: `bool ProviderNameOutOfSync`.
- Modify: `src/CleanArchCqrs.Domain/Entities/Tenant.cs`: `bool AllowUnscannedLargeFileDownload { get; set; } = true;`
- Create: migration `AddLargeFileTransfer` bằng `dotnet ef migrations add AddLargeFileTransfer -p src/CleanArchCqrs.Infrastructure -s src/CleanArchCqrs.API`.
  - Dữ liệu cũ: `LastActivityAt = CreatedAt`, `AbsoluteExpiresAt = ExpiresAt`.
  - `Tenants.AllowUnscannedLargeFileDownload` mặc định `true`.
- Modify: `src/CleanArchCqrs.API/appsettings.json` **không được commit** (đang chứa mật khẩu cá nhân). Thay vào đó ghi các khoá mới vào `appsettings.Development.json` và `.env.example`/`docs` nếu dự án dùng.
- Test: `tests/CleanArchCqrs.Tests/Files/LargeUpload/LargeUploadOptionsTests.cs`

- [ ] **Step 1: Viết test thất bại:**
  - `Defaults_MatchSpec`: so từng mặc định với Global Constraints.
  - `Validation_RejectsStagingBelowMaxFile`.
  - `ScanStatus_TooLargeToScan_IsValue4`: `((int)FileScanStatus.TooLargeToScan).Should().Be(4)`.
- [ ] **Step 2: Chạy test, kỳ vọng FAIL.**
- [ ] **Step 3: Hiện thực** và tạo migration. Đọc lại file migration sinh ra: chỉ có các cột mới, không drop gì.
- [ ] **Step 4: Chạy test, kỳ vọng PASS.** `dotnet build` sạch.
- [ ] **Step 5: Commit** `feat(upload): cau hinh va du lieu cho truyen file lon`, gồm migration, **không** gồm `appsettings.json`.

---

### Task 5: Phân luồng và mở phiên file lớn

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/Files/LargeUpload/LargeUploadPolicy.cs`
- Modify: `MultipartUploadService.BeginAsync` và `MultipartUploadSessionDto`
- Modify: `FilesController.BeginMultipart` (bỏ `?? "file"`, dòng 132)
- Test: `tests/CleanArchCqrs.Tests/Files/LargeUpload/LargeUploadPolicyTests.cs` và `LargeUploadBeginTests.cs`

**Interfaces:**
- Produces:
  - `LargeUploadPolicy.ValidateRoute(long sizeBytes, string? archiveKind)`: ném `UploadRouteMismatchException`.
  - `LargeUploadPolicy.MaxBytesFor(StorageProviderType type) -> long`
  - `LargeUploadPolicy.ComputePartSize(StorageProviderType type, long sizeBytes) -> (int PartSizeBytes, int? TotalParts)`
  - `MultipartUploadSessionDto` thêm các trường (giữ trường cũ để đường zip không đổi):
    - `bool IsLargeFile`
    - `int PartSizeBytes`
    - `int? TotalParts`
    - `int MaxConcurrency`
    - `DateTimeOffset IdleExpiresAt`
    - `DateTimeOffset AbsoluteExpiresAt`

- [ ] **Step 1: Viết test thất bại:**
  - `Route_ExactThreshold_RequiresArchive` (104857600 + `null` ⇒ ném).
  - `Route_ThresholdPlusOne_RequiresRaw` (104857601 + `"file"` ⇒ ném).
  - `PartSize_S3_100GiB` ⇒ `(12582912, 8534)`.
  - `PartSize_S3_NeverExceeds9000Parts`: thử các kích thước 100 MiB+1, 1 GiB, 50 GiB, 250 GiB, 5 TiB.
  - `PartSize_S3_Minimum8MiB` (200 MiB ⇒ 8388608).
  - `PartSize_Google_16MiB`.
  - `PartSize_OneDrive_10MiB`, và đó là bội số của 327680.
  - `Begin_OneDrive_Over250GiB_Rejected`.
  - `Begin_FourthActiveLargeSession_Rejected` (3 phiên `Pending` sẵn ⇒ ném `TooManyActiveUploadsException`; controller trả 409 `{ code: "TOO_MANY_ACTIVE_UPLOADS", message: "Bạn đang có quá nhiều tệp lớn upload dở. Hãy hoàn tất hoặc huỷ bớt." }`).
  - `Begin_Large_ReturnsPartSizeAndExpiries`: `IsLargeFile`, `MaxConcurrency` = 4 với S3 và 1 với Google/OneDrive, `IdleExpiresAt ≈ now+24h`, `AbsoluteExpiresAt ≈ now+7d`.
  - `Controller_MissingArchiveKind_SmallFile_Returns400` (Review Focus 1).
- [ ] **Step 2: Chạy test, kỳ vọng FAIL.**
- [ ] **Step 3: Hiện thực.**
  - `BeginAsync` gọi `ValidateRoute` **trước** mọi thao tác quota hay cloud.
  - Với phiên lớn, lưu `IsLargeFile`, `PartSizeBytes`, `TotalParts`, `LastActivityAt = now`, `AbsoluteExpiresAt = now + SessionMaxLifetime`, `ExpiresAt` theo Task 6.
  - Controller trả 400 `{ code: "UPLOAD_ROUTE_MISMATCH" }`.
  - Giữ dòng 73 (zip > 100 MiB) vì nó trùng với quy tắc phân luồng.
- [ ] **Step 4: Chạy test, kỳ vọng PASS**, và toàn bộ `CleanArchCqrs.Tests.Files` PASS.
- [ ] **Step 5: Commit** `feat(upload): phan luong file lon va mo phien voi kich thuoc phan theo nha cung cap`.

---

### Task 6: Vòng đời phiên, heartbeat, worker

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/Files/LargeUpload/UploadSessionLifecycle.cs`
- Modify: `MultipartUploadService` (`PresignAsync` cập nhật hoạt động; thêm `HeartbeatAsync`)
- Modify: `FilesController`: `POST upload-sessions/{id}/heartbeat`
- Modify: `src/CleanArchCqrs.Infrastructure/Workers/MultipartUploadRecoveryWorker.cs`: dọn S3 mồ côi theo `now - SessionMaxLifetime - 1h` thay cho `now.AddHours(-2)`
- Test: `tests/CleanArchCqrs.Tests/Files/LargeUpload/UploadSessionLifecycleTests.cs`, và bổ sung `tests/CloudDms.IntegrationTests/Quota/MultipartRecoveryQuotaIntegrationTests.cs`

**Interfaces:**
- Produces:
  - `UploadSessionLifecycle.ComputeExpiresAt(FileUploadSession s, LargeUploadOptions o) -> DateTimeOffset` = `min(LastActivityAt + idle, AbsoluteExpiresAt, ProviderSessionExpiresAt ?? max)`.
  - `MultipartUploadService.HeartbeatAsync(Guid sessionId, long reportedUploadedBytes, CancellationToken ct) -> Task<DateTimeOffset>`: trả `ExpiresAt` mới.
  - Exception `UploadSessionExpiredException` ⇒ controller trả 410 `{ code: "UPLOAD_SESSION_EXPIRED", message: "Phiên upload đã hết hạn." }`.

- [ ] **Step 1: Viết test thất bại:**
  - `Expiry_IsMinOfIdleAbsoluteProvider` (3 trường hợp, mỗi trường hợp một mốc nhỏ nhất).
  - `Heartbeat_ExtendsIdleButNeverPastAbsolute`.
  - `Presign_CountsAsActivity`.
  - `Heartbeat_OnExpiredSession_Throws410` (Review Focus 4).
  - `Worker_DoesNotAbortS3UploadYoungerThanMaxLifetime`, bổ sung vào test tích hợp: upload S3 không có phiên DB, 3 giờ tuổi ⇒ **không** bị abort.
- [ ] **Step 2: Chạy test, kỳ vọng FAIL.**
- [ ] **Step 3: Hiện thực.**
  - Đường zip vẫn dùng `ExpiresAt = now + 1h` như cũ (không đặt `IsLargeFile`).
  - Worker giữ nguyên điều kiện `ExpiresAt <= now` vì `ExpiresAt` đã được tính lại mỗi lần có hoạt động.
- [ ] **Step 4: Chạy test, kỳ vọng PASS** (cả unit và integration nếu môi trường có DB).
- [ ] **Step 5: Commit** `feat(upload): vong doi phien truot theo hoat dong, heartbeat`.

---

### Task 7: Trạng thái phiên và danh sách phiên đang dở (nền cho tải tiếp)

**Files:**
- Modify: `MultipartUploadService`: thêm `GetSessionAsync`, `ListPendingAsync`
- Modify: `FilesController`: `GET upload-sessions/{id}`, `GET upload-sessions?status=Pending`
- Test: `tests/CleanArchCqrs.Tests/Files/LargeUpload/UploadSessionStatusTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record UploadSessionStatusDto(Guid SessionId, Guid FileId, string FileName, long SizeBytes, string Status, string Protocol, int PartSizeBytes, int? TotalParts, IReadOnlyList<int> CompletedPartNumbers, long ReceivedBytes, DateTimeOffset ExpiresAt, DateTimeOffset AbsoluteExpiresAt, Guid? FolderId)`
  - `ListPendingAsync` trả `IReadOnlyList<UploadSessionStatusDto>`. Chỉ phiên `IsLargeFile` của người gọi. Không gọi nhà cung cấp, nên `CompletedPartNumbers = []` và `ReceivedBytes = ReportedUploadedBytes`.
  - `GetSessionAsync` gọi `GetProgressAsync` (Task 1) để có tiến độ **thật**.
  - **Không** trả URL phiên resumable trong DTO này. FE đã có URL từ lúc mở phiên. Nếu FE mất URL (tải lại trang), FE gọi `POST upload-sessions/{id}/resume`, endpoint này trả lại `DirectUploadUrl` cho chủ phiên. Thêm endpoint này trong task này.

- [ ] **Step 1: Viết test thất bại:**
  - `GetSession_S3_ReturnsCompletedPartNumbersFromProvider`.
  - `GetSession_Google_ReturnsReceivedBytesFromProvider`.
  - `GetSession_OtherUsersSession_Unauthorized`.
  - `GetSession_Expired_ReturnsExpiredStatusNot500` (Review Focus 4).
  - `ListPending_OnlyLargeSessionsOfCaller`.
  - `Resume_ReturnsDirectUrlOnlyToOwner`.
- [ ] **Step 2: Chạy test, kỳ vọng FAIL.**
- [ ] **Step 3: Hiện thực.**
- [ ] **Step 4: Chạy test, kỳ vọng PASS.**
- [ ] **Step 5: Commit** `feat(upload): trang thai phien va danh sach upload dang do`.

---

### Task 8: Checksum từng phần với S3

**Files:**
- Modify: `S3StorageService.BeginAsync` (`ChecksumAlgorithm = ChecksumAlgorithm.SHA256`), `PresignPartAsync` (ký thêm header checksum)
- Modify: `IMultipartObjectStorage.PresignPartAsync` thêm tham số `string? checksumSha256Base64`
- Modify: `PresignMultipartPartCommand(Guid SessionId, int PartNumber, string? ChecksumSha256)` và controller nhận body `{ "checksumSha256": "…" }`
- Test: `tests/CleanArchCqrs.Tests/Files/LargeUpload/PartChecksumTests.cs`

*Lệch có chủ đích so với spec 5.5:* spec mặc định CRC32C. Plan chọn **SHA-256** vì trình duyệt tính sẵn bằng `crypto.subtle`, không cần thêm thư viện, và MinIO/S3 đều hỗ trợ. Spec cho phép SHA256 và để builder chọn thư viện. Vì checksum phải có lúc ký link, endpoint lô 50 link của spec 5.3 được **thay** bằng endpoint từng phần có checksum. Không thêm endpoint lô.

- [ ] **Step 1: Kiểm chứng sớm (không phải TDD).** Với MinIO local (`deploy/`), viết một console nhỏ trong `tools/` hoặc chạy bằng test `[Trait("Category","Manual")]`:
  - mở multipart có `ChecksumAlgorithm.SHA256`;
  - ký `UploadPart` có header `x-amz-checksum-sha256`;
  - `PUT` đúng checksum ⇒ 200;
  - `PUT` sai checksum ⇒ 400 `BadDigest`.

  Nếu SDK không ký được header này, dùng phương án dự phòng trong spec: ghi vào tài liệu triển khai, bỏ checksum (giữ `null`), và báo lại chủ dự án.
- [ ] **Step 2: Viết test thất bại:**
  - `Presign_S3_PassesChecksumToStorage`.
  - `Presign_S3_LargeSession_WithoutChecksum_Rejected` (phiên lớn S3 bắt buộc có checksum).
  - `Presign_ZipSession_ChecksumOptional`, để đường cũ không đổi.
- [ ] **Step 3: Chạy test, kỳ vọng FAIL.**
- [ ] **Step 4: Hiện thực.** Lưu `ChecksumAlgorithm = "SHA256"` vào phiên lớn S3.
- [ ] **Step 5: Chạy test, kỳ vọng PASS.**
- [ ] **Step 6: Commit** `feat(upload): checksum SHA-256 tung phan voi S3`.

---

### Task 9: Hoàn tất file lớn: soi chữ ký file, `TooLargeToScan`, bỏ qua hàng đợi quét

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/Files/LargeUpload/FileSignatureInspector.cs`
- Modify: `CompletedObjectVerifier` (đọc ≤ 65536 byte đầu qua `IRangeObjectStorage.OpenRangeAsync`)
- Modify: `MultipartUploadService.CompleteAsync`: với phiên lớn, đặt `FileEntry.ScanStatus = "TooLargeToScan"` và `FileContentVersion.ScanStatus = TooLargeToScan` khi `SizeBytes > SearchIndex:MaxScanBytes`. Vẫn ghi `DocumentOutboxMessage` để đánh chỉ mục theo tên.
- Modify: `src/CleanArchCqrs.Infrastructure/Search/DocumentIndexProcessor.cs`: phiên bản `TooLargeToScan` thì publish chỉ mục theo tên rồi `return`, không tải nội dung, không ném `SCAN_AWAITING_VERIFICATION`.
- Test: `tests/CleanArchCqrs.Tests/Files/LargeUpload/FileSignatureInspectorTests.cs`, `LargeCompletionTests.cs`

**Interfaces:**
- Produces: `FileSignatureInspector.Detect(ReadOnlySpan<byte> head) -> string?`. Trả tên nhóm bị chặn (`"PE"`, `"ELF"`, `"MachO"`, `"MSI"`, `"Shebang"`, `"WindowsShortcut"`, `"AndroidOrJava"`) hoặc `null`.

| Nhóm | Dấu hiệu ở đầu file |
|---|---|
| PE | `4D 5A` |
| ELF | `7F 45 4C 46` |
| Mach-O | `FE ED FA CE`, `FE ED FA CF`, `CE FA ED FE`, `CF FA ED FE`, `CA FE BA BE` |
| MSI (OLE) | `D0 CF 11 E0 A1 B1 1A E1` **và** trong 64 KiB đầu có chuỗi UTF-16LE `"SummaryInformation"` cùng một trong các tên bảng MSI `"!_StringData"` / `"!Property"` (ở dạng tên stream đã mã hoá). Nếu không chắc chắn được thì chặn mọi OLE có đuôi khác `.doc`/`.xls`/`.ppt`/`.msg`. |
| Shebang | `23 21` |
| Shortcut | `4C 00 00 00 01 14 02 00` |
| APK/JAR | `50 4B 03 04`, và trong 64 KiB đầu có tên mục `META-INF/MANIFEST.MF` hoặc `classes.dex` |

- [ ] **Step 1: Viết test thất bại:**
  - `FileSignatureInspectorTests`: mỗi nhóm một test với mảng byte tối thiểu.
  - `Mp4Header_NotBlocked` (`00 00 00 18 66 74 79 70`).
  - `PlainZipWithoutManifest_NotBlocked`.
  - `LargeComplete_ExeRenamedMp4_RejectedAndCleanedUp`: không có `FileEntry`, quota được hoàn, `DeleteFileAsync` được gọi, có `AuditLog "LargeUploadRejectedSignature"`, controller trả 422 `{ code: "BLOCKED_FILE_TYPE" }`.
  - `LargeComplete_OverScanLimit_IsTooLargeToScan`.
  - `LargeComplete_UnderScanLimit_IsPending` (vẫn đi quét như cũ).
  - `IndexProcessor_TooLargeToScan_DoesNotDownloadContent` (mock storage: `DownloadFileAsync` không được gọi).
  - `LargeComplete_DestinationPermissionRevoked_SessionFailedQuotaReleasedObjectDeleted` (Review Focus 5).
- [ ] **Step 2: Chạy test, kỳ vọng FAIL.**
- [ ] **Step 3: Hiện thực.**
  - Từ chối do chữ ký thì dùng lại đường dọn của `AbortAsync`: chuyển `Failed`, hoàn quota, xoá object.
  - Với Review Focus 5, nếu `AuthorizationChangedException` xảy ra sau khi đã claim thì cũng gọi cùng đường dọn đó, thay vì để lease tự hết hạn.
- [ ] **Step 4: Chạy test, kỳ vọng PASS.**
- [ ] **Step 5: Commit** `feat(upload): soi chu ky file va trang thai TooLargeToScan cho file lon`.

---

### Task 10: Cổng quét trong phân quyền đọc (spec 6.3)

**Files:**
- Create: `src/CleanArchCqrs.Application/Common/Authorization/FileScanGate.cs`: `public enum FileScanGate { CleanOnly, CleanOrTooLargeToScan, TooLargeToScanOnly }`
- Modify: `IFileAclQuery.cs`: `CurrentFileAcl` thêm `FileScanStatus? ScanStatus` (giữ `VerifiedClean` để code cũ dùng tiếp).
- Modify: `src/CleanArchCqrs.Infrastructure/Security/FileAclQuery.cs`:
  - `ResolveManyAsync` điền `ScanStatus` của phiên bản hiện tại.
  - `ReadScopeAsync` (dòng 157) chấp nhận `Clean || TooLargeToScan`.
- Modify: `src/CleanArchCqrs.Application/Common/Models/Files/FileContracts.cs`: `FileAccessGrant` thêm tham số cuối `FileScanGate Gate = FileScanGate.CleanOnly`.
- Modify: `FileAccessService.cs`:
  - `CheckBatchAsync(context, ids, action, gate)` thay điều kiện `!row.VerifiedClean` (dòng 30) bằng kiểm tra theo `gate`, chỉ áp cho `FileRead`.
  - `CheckManyAsync` (đang dùng cho danh sách/tìm kiếm) dùng `CleanOrTooLargeToScan`.
  - `CheckAsync` giữ `CleanOnly`.
  - Thêm `CheckUnscannedDownloadAsync`.
  - `AssertStillValidAsync` nhóm theo `(Action, Gate)` và kiểm tra lại với đúng `Gate`.
- Modify: `IFileAccessService.cs`: `Task<FileAccessGrant?> CheckUnscannedDownloadAsync(FileAccessContext context, Guid fileId, CancellationToken ct)`.
- Modify DTO danh sách để FE biết trạng thái: `DriveFileDto` (`Features/Drive/DTOs/FolderDto.cs`), DTO của `GetTenantFiles`, `SearchFiles`, `GetMyFiles`, file được chia sẻ. Thêm `string? ScanStatus` lấy từ `FileEntry.ScanStatus`.
- Test: `tests/CloudDms.UnitTests/Authorization/FileAccessServiceTests.cs` (bổ sung) và `tests/CleanArchCqrs.Tests/Files/LargeUpload/UnscannedVisibilityTests.cs`

- [ ] **Step 1: Viết test thất bại:**
  - `FileRead_TooLargeToScan_StillDenied` (CheckAsync + FileRead).
  - `List_TooLargeToScan_VisibleToSharedReader` (CheckManyAsync).
  - `List_Pending_StillHidden`.
  - `List_Infected_StillHidden`.
  - `UnscannedDownload_Clean_Denied` (cổng TooLargeToScanOnly).
  - `UnscannedDownload_NoReadGrant_Denied`.
  - `AssertStillValid_KeepsGate` (grant từ CheckManyAsync cho file TooLargeToScan không ném).
  - `Preview_TooLargeToScan_Denied`, `GetFileText_TooLargeToScan_Denied`, `ReadAccess_TooLargeToScan_Denied`: gọi qua handler thật.
  - `ReadScope_IncludesTooLargeToScan`.
  - `DriveChildren_Dto_HasScanStatus`.
- [ ] **Step 2: Chạy test, kỳ vọng FAIL.** Chạy cả `dotnet test tests/CloudDms.UnitTests --filter "FullyQualifiedName~FileAccessServiceTests"`.
- [ ] **Step 3: Hiện thực.** Rà các thao tác quản lý (đổi tên, di chuyển, xoá, chia sẻ, chia sẻ vào Kho chung). Chỗ nào gọi `CheckAsync(..., FileRead)` chỉ để xác nhận quyền mà không đọc nội dung thì đổi sang action phù hợp (`FileUpdate`/`FileDelete`/`FileShare`), hoặc dùng cổng `CleanOrTooLargeToScan`. Mỗi chỗ đổi phải có một test.
- [ ] **Step 4: Chạy test, kỳ vọng PASS.** Chạy **toàn bộ** `tests/CleanArchCqrs.Tests`, `tests/CloudDms.UnitTests` và `tests/CloudDms.SecurityTests` (bộ test bảo mật mới của main). Expected: không có test cũ nào phải sửa assertion.
- [ ] **Step 5: Commit** `feat(security): cong quet cho phep liet ke va tai co kiem soat file TooLargeToScan`.

---

### Task 11: Link tải về (`download-link`) và tải qua server cho Google

**Files:**
- Create: `src/CleanArchCqrs.Application/Common/Interfaces/IDirectDownloadStorage.cs`: `Task<ObjectReadAccess?> CreateDownloadUrlAsync(string key, string fileName, TimeSpan lifetime, CancellationToken ct)`.
  - S3: dùng `CreateReadUrlAsync` hiện có với `purpose = "download"`.
  - OneDrive: lấy `@microsoft.graph.downloadUrl`.
  - Google: không hiện thực.
- Create: `src/CleanArchCqrs.Application/Common/Interfaces/IDownloadTicketStore.cs`:
  - `string Issue(DownloadTicket ticket)`
  - `bool TryUse(string ticket, out DownloadTicket? value)`
  - `public sealed record DownloadTicket(Guid TenantId, Guid UserId, Guid FileId, long DocumentVersion, DateTimeOffset IssuedAt, DateTimeOffset? FirstUsedAt)`
- Create: `src/CleanArchCqrs.Infrastructure/Services/Downloads/DownloadTicketStore.cs` (`IMemoryCache`, lưu SHA-256 của vé; vé chưa dùng hết hạn sau 5 phút; sau lần dùng đầu còn hiệu lực 24 giờ cho các request `Range`).
- Create: `src/CleanArchCqrs.Application/Features/Files/Downloads/CreateDownloadLinkCommand.cs`:
  - `CreateDownloadLinkCommand(Guid FileId, bool AcknowledgeUnscanned) : IRequest<DownloadLinkDto>`
  - `DownloadLinkDto(Uri Url, DateTimeOffset ExpiresAt, string Mode)`
  - handler `CreateDownloadLinkHandler`.
- Create: `src/CleanArchCqrs.Infrastructure/Services/Downloads/ProxiedDownloadLimiter.cs`: đếm lượt tải qua server theo người dùng và tổ chức (`ConcurrentDictionary` + `SemaphoreSlim`).
- Modify: `FilesController`:
  - `POST {id}/download-link`.
  - `GET {id}/download` nhận thêm `?ticket=` với `[AllowAnonymous]` khi có vé: xác thực bằng vé, kiểm tra lại quyền bằng ngữ cảnh của người trong vé, hỗ trợ `Range`.
  - Khi không có vé, giữ nguyên hành vi cũ.
- Modify: `ObjectReadUrlService`: cho phép thời hạn đến `Download:LargeFileLinkLifetime` khi `purpose == "download"` và file là file lớn. Đường cũ vẫn ≤ 10 phút.
- Test: `tests/CleanArchCqrs.Tests/Files/LargeUpload/DownloadLinkTests.cs`, `DownloadTicketStoreTests.cs`

**Quy tắc của handler, theo thứ tự:**
0. File có `ArchiveKind != null` (đường zip) ⇒ 400 `{ code: "USE_PACKAGE_DOWNLOAD" }`. FE sẽ quay về cách tải cũ.
1. Quyền:
   - file `Clean` dùng `CheckAsync(FileRead)`;
   - file `TooLargeToScan` dùng `CheckUnscannedDownloadAsync`;
   - trạng thái khác ⇒ 404 như hiện tại.
2. Với file `TooLargeToScan`:
   - `Tenant.AllowUnscannedLargeFileDownload == false` ⇒ 403 `{ code: "UNSCANNED_DOWNLOAD_DISABLED", message: "Tổ chức của bạn không cho phép tải tệp chưa được quét virus." }`;
   - `AcknowledgeUnscanned == false` ⇒ 409 `{ code: "UNSCANNED_ACK_REQUIRED" }`;
   - ghi `AuditLog "UnscannedLargeFileDownload"` (`Details` có `DocumentVersion`, IP lấy từ `HttpContext`).
3. Chế độ:
   - storage là `IDirectDownloadStorage` và `!file.ProviderNameOutOfSync` ⇒ `direct`;
   - ngược lại ⇒ `proxied` (vé + URL `/api/files/{id}/download?ticket=…`).
4. `proxied` vượt `MaxProxiedPerUser`/`PerTenant` ⇒ 429 `{ code: "TOO_MANY_DOWNLOADS" }`.

- [ ] **Step 1: Viết test thất bại:**
  - `Link_Clean_S3_IsDirectWith60MinLifetime`.
  - `Link_Google_IsProxiedWithTicket`.
  - `Link_TooLarge_NoAck_409`.
  - `Link_TooLarge_PolicyOff_403`.
  - `Link_TooLarge_Ack_AuditLogged`.
  - `Link_NoPermission_404`.
  - `Link_PackageFile_400UsePackageDownload`.
  - `Ticket_WrongFileOrVersion_Rejected`.
  - `Ticket_UnusedAfter5Min_Rejected`.
  - `Ticket_ReusableForRangeWithin24h`.
  - `Ticket_PermissionRevokedAfterIssue_Rejected`.
  - `Proxied_ThirdConcurrentForUser_429`.
  - `ProxiedDownload_StreamsRangeWithoutBuffering` (handler trả `206` đúng `Content-Range`; storage giả trả luồng sinh dần).
- [ ] **Step 2: Chạy test, kỳ vọng FAIL.**
- [ ] **Step 3: Hiện thực.**
  - Proxied dùng `IRangeObjectStorage.OpenRangeAsync` khi có `Range`, `DownloadFileAsync` khi không.
  - Trả `FileStreamResult` với `EnableRangeProcessing = false` (tự xử lý Range).
  - Đặt `Content-Disposition: attachment` với tên file đã làm sạch.
- [ ] **Step 4: Chạy test, kỳ vọng PASS.**
- [ ] **Step 5: Commit** `feat(download): link tai ve truc tiep, tai qua server bang ve cho Google`.

---

### Task 12: OneDrive: item mang tên thật cho file lớn, đồng bộ khi đổi tên

**Files:**
- Create: `src/CleanArchCqrs.Infrastructure/Services/Storage/OneDriveNameSanitizer.cs`: `static string Sanitize(string fileName, int maxLength)`
- Modify: `MultipartUploadService.BeginAsync`: với phiên lớn trên OneDrive, `key = $"objects/{tenant:N}/{fileId:N}/{version}/{Guid:N}/{OneDriveNameSanitizer.Sanitize(FileName, 255)}"`
- Modify: handler đổi tên file (`src/CleanArchCqrs.Application/Features/Drive/Commands/RenameFile/RenameFileCommandHandler.cs`): file lớn trên OneDrive thì gọi `IStorageService` đổi tên item (thêm `Task RenameItemAsync(string key, string newName, CancellationToken ct)` cho `OneDriveStorageService`, dùng Graph `PATCH`). Lỗi thì đặt `ProviderNameOutOfSync = true`, không làm hỏng lệnh đổi tên. Thành công thì cập nhật `StorageKey` nếu item đổi đường dẫn (với Graph thì `id` không đổi).
- Test: `tests/CleanArchCqrs.Tests/Files/LargeUpload/OneDriveNamingTests.cs`

- [ ] **Step 1: Kiểm chứng sớm (không phải TDD)** với một tài khoản OneDrive thử: upload 1 file nhỏ ở đường dẫn có tên thật, lấy `@microsoft.graph.downloadUrl`, tải bằng trình duyệt và xem tên file. Nếu tên **không** theo tên item thì: bỏ Step 2–5 của task này; trong Task 11 cho OneDrive luôn `proxied` (không hiện thực `IDirectDownloadStorage` cho OneDrive); ghi kết luận vào spec mục 5.7 và báo chủ dự án.
- [ ] **Step 2: Viết test thất bại:**
  - `Sanitize_RemovesForbiddenChars` (`Báo cáo: Q3?.mp4` ⇒ `Báo cáo_ Q3_.mp4`).
  - `Sanitize_TrimsTrailingDotsAndSpaces`.
  - `Sanitize_TruncatesKeepingExtension` (300 ký tự ⇒ ≤ 255, vẫn đuôi `.mp4`).
  - `Begin_OneDriveLarge_KeyEndsWithSanitizedName` (Review Focus 3).
  - `Rename_ProviderFails_SetsOutOfSyncAndRenameStillSucceeds`.
  - `Link_OutOfSync_IsProxied`.
- [ ] **Step 3: Chạy test, kỳ vọng FAIL.**
- [ ] **Step 4: Hiện thực.**
- [ ] **Step 5: Chạy test, kỳ vọng PASS.**
- [ ] **Step 6: Commit** `feat(onedrive): file lon mang ten that de tai truc tiep dung ten`.

---

### Task 13: Cài đặt tổ chức "Cho phép tải tệp chưa quét" và xử lý giới hạn nhà cung cấp

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/SetUnscannedDownloadPolicy/SetUnscannedDownloadPolicyCommand.cs`: `(bool Allow) : IRequest<Result>`. TenantId lấy từ người gọi. Ghi `AuditLog "TenantUnscannedDownloadPolicyChanged"` với `Details = "Old=…;New=…"`.
- Modify: controller cài đặt của Tenant Admin (nơi đang có các endpoint `api/tenants/{id}/settings`):
  - `GET` trả thêm `allowUnscannedLargeFileDownload`;
  - thêm `PUT api/tenants/{tenantId}/settings/unscanned-download` với `[Authorize(Roles = "TenantAdmin")]`; tenantId trên route phải trùng tenant của người gọi.
- Modify: `MultipartUploadService` và `FilesController`: khi `BeginAsync`/`GetProgressAsync` nhận lỗi giới hạn từ Google (403/429 với reason `userRateLimitExceeded`, `rateLimitExceeded`, `storageQuotaExceeded`, `uploadLimitExceeded`) hoặc OneDrive (429/507), thì:
  - ném `ProviderUploadLimitedException(retryAfter)`;
  - controller trả 503 `{ code: "PROVIDER_LIMITED", retryAfterSeconds }`;
  - ghi `AuditLog "StorageProviderUploadLimited"` (gộp: tối đa 1 bản ghi/nhà cung cấp/giờ).
- Test: `tests/CleanArchCqrs.Tests/TenantAdmin/UnscannedDownloadPolicyTests.cs`, `tests/CleanArchCqrs.Tests/Files/LargeUpload/ProviderLimitTests.cs`

- [ ] **Step 1: Viết test thất bại:**
  - `TenantAdmin_CanToggle_AndAuditIsWritten`.
  - `OtherTenantAdmin_Forbidden`.
  - `Employee_Forbidden`.
  - `GoogleRateLimit_MapsTo503WithRetryAfter`.
  - `ProviderLimitAudit_IsThrottledPerHour`.
- [ ] **Step 2: Chạy test, kỳ vọng FAIL.**
- [ ] **Step 3: Hiện thực.**
- [ ] **Step 4: Chạy test, kỳ vọng PASS.** Chạy toàn bộ `tests/CleanArchCqrs.Tests` lần cuối.
- [ ] **Step 5: Commit** `feat(tenant): cai dat tai tep chua quet, xu ly gioi han nha cung cap`.

---

## Hợp đồng API cho frontend

Tất cả endpoint nằm dưới `/api`, xác thực Bearer, trừ `GET files/{id}/download?ticket=`.

| Endpoint | Body / Query | Trả về | Lỗi đáng chú ý |
|---|---|---|---|
| `POST files/upload-sessions` | `{ fileName, sizeBytes, folderId?, replaceFileId?, drive?, departmentId?, archiveKind }`. File lớn thì `archiveKind = null`. Header `Idempotency-Key`. | `MultipartUploadSessionDto`: `sessionId, fileId, documentVersion, expiresAt, reservedBytes, protocol ("S3Multipart"\|"ResumableUri"), directUploadUrl?, recommendedChunkSizeBytes, isLargeFile, partSizeBytes, totalParts?, maxConcurrency, idleExpiresAt, absoluteExpiresAt` | 400 `UPLOAD_ROUTE_MISMATCH`, `BLOCKED_EXTENSION`; 409 `TOO_MANY_ACTIVE_UPLOADS`; 400 quota; 503 `PROVIDER_LIMITED` |
| `POST files/upload-sessions/{id}/parts/{n}/url` | `{ checksumSha256? }`. Bắt buộc với phiên lớn S3. | `{ url, expiresAt }` | 410 `UPLOAD_SESSION_EXPIRED` |
| `POST files/upload-sessions/{id}/heartbeat` | `{ uploadedBytes }` | `{ expiresAt }` | 410 |
| `GET files/upload-sessions/{id}` | — | `UploadSessionStatusDto` (Task 7) | 404/401 nếu không phải chủ phiên |
| `GET files/upload-sessions?status=Pending` | — | `UploadSessionStatusDto[]` | — |
| `POST files/upload-sessions/{id}/resume` | — | `{ directUploadUrl?, partSizeBytes, protocol, maxConcurrency }` | 410 |
| `POST files/upload-sessions/{id}/complete` | `{ parts?, cloudFileId? }`. Cả hai đều tuỳ chọn với phiên lớn. | `MultipartCompletionDto` | 409 `UPLOAD_OBJECT_MISMATCH`; 422 `BLOCKED_FILE_TYPE`; 410 |
| `DELETE files/upload-sessions/{id}` | — | `true/false` | — |
| `POST files/{id}/download-link` | `{ acknowledgeUnscanned }` | `{ url, expiresAt, mode ("direct"\|"proxied") }` | 400 `USE_PACKAGE_DOWNLOAD`; 403 `UNSCANNED_DOWNLOAD_DISABLED`; 409 `UNSCANNED_ACK_REQUIRED`; 429 `TOO_MANY_DOWNLOADS` |
| `GET files/{id}/download?ticket=…` | header `Range` tuỳ chọn | luồng file, `206` khi có `Range` | 401/404 |
| `GET` / `PUT tenants/{tenantId}/settings/unscanned-download` | `{ allow }` | `Result` | 403 |

Các DTO danh sách file (`DriveFileDto` và các DTO khác ở Task 10) có thêm `scanStatus`: `"Pending" | "Clean" | "Infected" | "Failed" | "TooLargeToScan"`.
