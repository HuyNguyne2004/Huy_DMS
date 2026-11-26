# Feature Specification: Uploader-Driven File Retention & Expiration Lifecycle (SPEC.md)

- **Feature Slug:** `file-retention-lifecycle`
- **Module:** `Core Document Management / Storage Subsystem`
- **Version:** `2.0.0`
- **Status:** `PENDING HUMAN REVIEW`
- **Spec Depth Baseline:** `DETAILED`
- **Risk Posture:** `HIGH`
- **Review Route:** `Architecture & Security Review Mandatory`
- **Decision Owner:** Tech Lead & Security Lead (@arch-board)

---

## 1. Context & Goal

### 1.1 Bối cảnh (Context)
Hệ thống Cloud-DMS quản lý tệp tin đa người thuê (Multi-Tenancy) với kiến trúc Clean Architecture & CQRS. Trong môi trường làm việc thực tế, nhu cầu lưu trữ tệp tin phụ thuộc trực tiếp vào mục đích của người sử dụng và tính chất của từng tệp tin cụ thể:
- Có tệp tin chỉ mang tính chất ngắn hạn (bản nháp, tệp xuất tạm, video xử lý thử nghiệm) chỉ cần lưu trữ trong vài ngày đến vài tuần.
- Có tài liệu nghiên cứu, hợp đồng, tài liệu chính thức cần lưu trữ trong nhiều tháng hoặc nhiều năm.

Trước đây, mô hình thời hạn lưu trữ áp đặt cứng nhắc theo phòng ban (`Department.RetentionDays`) gây ra nhiều hạn chế: Trưởng phòng không thể nắm rõ nhu cầu của từng nhân viên đối với từng tệp tin cá nhân, dẫn đến việc tệp quan trọng có thể bị xóa sớm hoặc tệp rác bị giữ quá lâu làm cạn kiệt Quota.

Do đó, theo chỉ đạo trực tiếp của Human Project Owner, hệ thống chuyển đổi triệt để sang mô hình **Chính Sách Thời Hạn Do Người Tải Lên Quyết Định (Uploader-Driven File Retention Policy)**:
- **Ai tải tệp lên (Uploader / Owner), người đó nắm toàn quyền quyết định thời hạn lưu trữ (`RetentionDays`) của tệp tin đó.**
- Loại bỏ hoàn toàn quyền áp đặt thời hạn lưu trữ của Trưởng phòng (`DepartmentAdmin`) và endpoint `PUT /api/department/retention-policy`.
- Người tải lên chủ động chọn số ngày lưu trữ phù hợp khi upload hoặc nộp tài liệu (ví dụ: 7, 30, 90, 180, 365... ngày). Nếu người dùng không nhập, hệ thống áp dụng giá trị mặc định (30 ngày).
- Người tải lên có quyền chủ động gia hạn thời hạn lưu trữ (`extend-retention`) bất kỳ lúc nào nếu cần giữ tệp lâu hơn.
- Quản trị viên (`TenantAdmin`) thuần túy giám sát Quota tổng thể và dọn dẹp sớm các tệp hết hạn trên toàn Tenant.

### 1.2 Mục tiêu (Goal)
1. **Trao quyền quyết định thời hạn cho Người tải lên (Uploader-Centric Ownership):** Người dùng khi tải tệp lên (qua Upload file thông thường, Multipart Upload, hoặc Nộp tài liệu kèm metadata) tự quyết định số ngày lưu trữ `RetentionDays >= 1`.
2. **Cơ chế giá trị mặc định thông minh (Sensible Default Fallback):** Nếu người tải lên không chọn số ngày lưu trữ, hệ thống tự động gán giá trị mặc định an toàn (mặc định 30 ngày cấu hình trong `appsettings.json`), bảo đảm 100% tệp tin đều có mốc hết hạn `ExpiresAt` cụ thể, không xảy ra rò rỉ dung lượng vô hạn.
3. **Quyền chủ động gia hạn của Chủ sở hữu (Retention Extension):** Cho phép người tải lên gia hạn thêm ngày lưu trữ bất kỳ lúc nào qua lệnh `POST /api/files/{id}/extend-retention`.
4. **Cảnh báo trước 7 ngày gửi trực tiếp tới Người tải lên:** Tác vụ quét nền `FileRetentionMonitoringWorker` gửi thông báo cá nhân nhắc nhở người tải lên tải về sao lưu (Download/Backup) hoặc gia hạn trước khi tệp đến hạn.
5. **Xóa vĩnh viễn tự động khi đến hạn (Zero-Waste Hard Purge):** Đối với tệp tin đã chạm mốc hết hạn (`ExpiresAt <= UtcNow`), hệ thống tự động xóa vĩnh viễn trên Cloud Storage (Google Drive / S3 / MinIO) và CSDL, hoàn trả Quota ngay lập tức, không đưa vào Thùng rác.
6. **Giám sát Quota & Dọn dẹp tập trung cho TenantAdmin:** TenantAdmin truy cập trang danh sách tệp tin sắp/đã hết hạn trên toàn Tenant (`GET /api/files/expiring`) để theo dõi tình trạng Quota và thực hiện xóa dọn dẹp sớm nếu cần.

---

## 2. Actors & Permissions

| Actor / Role | Policy / Permission | Quyền hạn đối với Vòng đời Thời hạn (Retention) |
| :--- | :--- | :--- |
| **Uploader / Owner (Người tải lên)** | `file.upload`, `file.read` | **Toàn quyền quyết định thời hạn lưu trữ của tệp mình tải lên:** Nhập hoặc chọn `RetentionDays` khi tải tệp; nhận thông báo nhắc nhở trước 7 ngày khi tệp sắp hết hạn; chủ động tải về sao lưu hoặc gửi lệnh gia hạn (`extend-retention`). Có quyền tra cứu danh sách tệp sắp hết hạn của chính mình (`GET /api/files/my-expiring`). Bị từ chối (HTTP `403 Forbidden`) khi truy cập trang quản lý của TenantAdmin. |
| **DepartmentAdmin** | `department.manage`, `file.upload` | Đóng vai trò như một Uploader thông thường đối với các tệp mình tải lên. **Không còn quyền quyết định hoặc ép buộc thời hạn lưu trữ cho các thành viên trong phòng ban.** |
| **TenantAdmin** | `tenant.admin`, `file.manage`, `storage.manage` | **Giám sát Quota & Dọn dẹp sớm:** Nhận thông báo Quota tổng hợp; truy cập trang quản trị `GET /api/files/expiring`; thực hiện xóa dọn dẹp các file hết hạn trên toàn Tenant để giải phóng dung lượng. Không can thiệp sửa thời hạn riêng lẻ của nhân viên. |
| **Background Worker** | Internal System Service | Thực thi quét định kỳ, gửi thông báo cảnh báo trước 7 ngày cho Uploader, gửi báo cáo Quota cho TenantAdmin, và tự động xóa vĩnh viễn (Permanent Purge) tệp khi chạm mốc `ExpiresAt <= UtcNow`. |

---

## 3. Functional Requirements (EARS Specifications)

### 3.1 Quyền Quyết Định Thời Hạn Của Người Tải Lên (Uploader-Decided Retention)

- **REQ-RET-01 (Event-driven):** `WHEN` người dùng thực hiện tải tệp tin lên hệ thống qua bất kỳ luồng upload nào (`UploadFileCommand`, `MultipartUploadService.CompleteAsync`, hoặc `UploadDocumentWithMetadataCommand`) kèm theo tham số `RetentionDays` (số nguyên dương >= 1), hệ thống `SHALL` tính toán và gán thời điểm hết hạn lưu trữ cho tệp tin:
  $$\text{fileEntry.ExpiresAt} = \text{DateTimeOffset.UtcNow.AddDays(retentionDays)}$$
- **REQ-RET-02 (Event-driven - Default Fallback):** `WHEN` người tải lên không truyền tham số `RetentionDays` hoặc truyền giá trị rỗng/null, hệ thống `SHALL` tự động áp dụng giá trị thời hạn mặc định của hệ thống (`RetentionSettings:DefaultRetentionDays`, mặc định 30 ngày):
  $$\text{fileEntry.ExpiresAt} = \text{DateTimeOffset.UtcNow.AddDays(defaultRetentionDays)}$$
  Đảm bảo 100% tệp tin trên hệ thống đều có `ExpiresAt` cụ thể, loại bỏ hoàn toàn tệp mồ côi chiếm dụng Quota vô hạn.
- **REQ-RET-03 (Unwanted):** `IF` người dùng gửi giá trị `RetentionDays` nhỏ hơn hoặc bằng 0 (`RetentionDays <= 0`), `THEN` hệ thống `SHALL` từ chối yêu cầu tải lên với mã lỗi HTTP `400 Bad Request` kèm thông báo: `"Số ngày lưu trữ tệp tin phải là số nguyên lớn hơn 0."`
- **REQ-RET-04 (Ubiquitous):** Khi tạo mới `FileEntry`, hệ thống `SHALL` khởi tạo `ExpiryWarningSentAt = null` và `ExpiryAction = FileExpiryAction.NotifyTenantOnly`.
- **REQ-RET-05 (Event-driven - Retention Extension):** `WHEN` chủ sở hữu tệp (`OwnerId == currentUserId`) gửi yêu cầu gia hạn qua `POST /api/files/{id}/extend-retention` kèm số ngày bổ sung `AdditionalDays > 0`, hệ thống `SHALL`:
  1. Tính lại mốc hết hạn: `ExpiresAt = (ExpiresAt > UtcNow ? ExpiresAt : UtcNow).AddDays(AdditionalDays)`;
  2. Đặt lại `ExpiryWarningSentAt = null` để tái kích hoạt chu kỳ cảnh báo;
  3. Ghi `AuditLog` với `Action = "ExtendFileRetention"`;
  4. Trả về kết quả HTTP `200 OK` kèm thời điểm hết hạn mới.

---

### 3.2 Tác Vụ Quét Nền, Cảnh Báo Kép & Tự Động Xóa Vĩnh Viễn Khi Đến Hạn

- **REQ-RET-06 (Ubiquitous):** Hệ thống `SHALL` duy trì background worker `FileRetentionMonitoringWorker` chạy định kỳ (mặc định mỗi giờ hoặc mỗi ngày theo cấu hình) để rà soát các tệp tin sắp hết hạn và các tệp tin đã đến hạn trên toàn hệ thống.
- **REQ-RET-07 (Event-driven):** `WHEN` worker tiến hành quét cảnh báo cho một Tenant, worker `SHALL` truy vấn các bản ghi `FileEntry` thỏa mãn đồng thời:
  1. `f.TenantId == tenant.Id`
  2. `f.Lifecycle == FileLifecycle.Active` (chưa bị xóa)
  3. `f.ExpiresAt.HasValue`
  4. `f.ExpiresAt.Value <= DateTimeOffset.UtcNow.AddDays(warningDays)` (mặc định 7 ngày đọc từ `appsettings.json`)
  5. `f.ExpiryWarningSentAt == null` (chưa từng được gửi cảnh báo đợt này).
- **REQ-RET-08 (Event-driven):** `WHEN` phát hiện danh sách tệp tin sắp hết hạn trong Tenant, worker `SHALL`:
  1. **Gửi thông báo nhắc sao lưu / gia hạn cho Người tải lên (Owner):** Tạo thông báo `Notification` riêng cho từng `f.OwnerId` với nội dung:
     > *"Tệp tin '{FileName}' của bạn sẽ hết hạn lưu trữ vào ngày {ExpiresAt:dd/MM/yyyy}. Vui lòng tải về sao lưu máy cá nhân hoặc bấm gia hạn nếu bạn muốn tiếp tục lưu trữ."*
  2. **Gửi thông báo Quota tổng hợp cho TenantAdmin:** Tạo duy nhất 01 thông báo `Notification` gửi tới tất cả người dùng có vai trò `TenantAdmin` thuộc Tenant với nội dung tóm tắt số lượng tệp sắp hết hạn để rà soát Quota.
  3. Cập nhật `f.ExpiryWarningSentAt = DateTimeOffset.UtcNow` trên các bản ghi `FileEntry` liên quan trong cùng transaction.
- **REQ-RET-09 (State-driven - Automated Hard Purge):** `WHILE` tệp tin ở trạng thái hoạt động (`FileLifecycle.Active`) và đã chạm mốc hết hạn (`ExpiresAt <= DateTimeOffset.UtcNow`), tiến trình quét nền `FileRetentionMonitoringWorker` `SHALL` tự động thực hiện **xóa vĩnh viễn trực tiếp (Permanent Purge)**:
  1. Chuyển trạng thái tệp tin sang `FileLifecycle.Purging`.
  2. Tiêu hủy tệp tin vật lý trên Cloud Storage (Google Drive / S3 / MinIO).
  3. Lập tức gọi `UploadQuota.ReleaseAsync` để hoàn trả đúng số bytes dung lượng cho Tenant, Phòng ban và Người dùng.
  4. Xóa bản ghi CSDL liên quan (`FileEntry`, `FileMetadata` nếu có).
  5. Ghi nhật ký hệ thống `AuditLog` với `Action = "FileExpiredAutoPurged"`.
  Hệ thống `SHALL NOT` chuyển tệp tin vào Thùng rác (Binned) để đảm bảo giải phóng ngay dung lượng Quota.
- **REQ-RET-10 (Ubiquitous):** Quá trình quét nền `SHALL` xử lý theo từng lô (Batching, tối đa 500 file/batch) để tránh gây nghẽn bộ nhớ RAM hoặc khóa bảng CSDL trong thời gian dài.

---

### 3.3 Truy Vấn Danh Sách Tệp Sắp Hết Hạn (Expiring Files Query - TenantAdmin Only)

- **REQ-RET-11 (Event-driven):** `WHEN` TenantAdmin gửi yêu cầu `GET /api/files/expiring` (`GetExpiringFilesQuery`), hệ thống `SHALL` trích xuất `TenantId` của người gọi từ `ICurrentUserService` để cô lập dữ liệu và chỉ trả về danh sách các tệp tin thuộc Tenant của họ.
- **REQ-RET-12 (Unwanted):** `IF` người gọi không có vai trò `TenantAdmin` (ví dụ: `Employee`, `DepartmentAdmin`), `THEN` hệ thống `SHALL` từ chối yêu cầu với HTTP `403 Forbidden` kèm thông báo: `"Chỉ Quản trị viên tổ chức (TenantAdmin) mới có quyền truy cập phân hệ quản lý tệp tin sắp hết hạn."`
- **REQ-RET-13 (Event-driven):** Hệ thống `SHALL` hỗ trợ lọc theo:
  - `DepartmentId`: Lọc theo phòng ban của người sở hữu.
  - `DaysThreshold` (mặc định 7 ngày): Lọc các file hết hạn trong vòng $X$ ngày tới.
  - `IsExpired`: Lọc riêng các file đã chính thức quá hạn (`ExpiresAt < UtcNow`).
  - Phân trang (`PageNumber`, `PageSize`) và sắp xếp tăng dần theo `ExpiresAt`.

---

### 3.4 Thao Tác Xóa Cứng Tệp Tin Hết Hạn Sớm (Permanent Deletion — TenantAdmin)

- **REQ-RET-14 (Event-driven):** `WHEN` TenantAdmin rà soát danh sách tệp tin hết hạn tại `GET /api/files/expiring` và quyết định dọn dẹp sớm giải phóng Quota, hệ thống `SHALL` cho phép thực thi lệnh xóa vĩnh viễn thông qua endpoint sẵn có `DELETE /api/files/{id}/permanent` (`PermanentDeleteFileCommand`).
- **REQ-RET-15 (Event-driven):** `WHEN` lệnh xóa vĩnh viễn được thực thi thành công, hệ thống `SHALL`:
  1. Chuyển trạng thái tệp tin sang `FileLifecycle.Purging`.
  2. Tiêu hủy tệp tin vật lý trên Cloud Storage (Google Drive / OneDrive / S3 / Local).
  3. Lập tức gọi `UploadQuota.ReleaseAsync` để hoàn trả đúng số bytes dung lượng cho Tenant, Phòng ban và Người dùng.
  4. Ghi `AuditLog` với `Action = "PermanentDelete"`.

---

### 3.5 Truy Vấn Tệp Sắp Hết Hạn Của Cá Nhân (My Expiring Files Query - Uploader / Owner)

- **REQ-RET-16 (Event-driven):** `WHEN` người dùng gửi yêu cầu `GET /api/files/my-expiring` (`GetMyExpiringFilesQuery`), hệ thống `SHALL` trích xuất `currentUserId` và `currentTenantId` từ token qua `ICurrentUserService`, và chỉ trả về danh sách các tệp tin `Active` sắp/đã hết hạn do chính người dùng đó sở hữu (`OwnerId == currentUserId`).
- **REQ-RET-17 (Ubiquitous):** Hệ thống `SHALL NOT` cho phép người dùng xem tệp tin sắp hết hạn của người dùng khác qua endpoint này (Anti-BOLA/IDOR 100%). Người dùng được quyền tải xuống trực tiếp, gửi lệnh gia hạn (`extend-retention`), hoặc xóa vào Thùng rác.

---

## 4. Non-Functional Requirements (NFR)

- **NFR-SEC-01 (Security - Multi-Tenant Isolation):** Toàn bộ truy vấn danh sách file sắp hết hạn và lệnh xóa hàng loạt bắt buộc phải kiểm tra điều kiện `TenantId == currentTenantId`. Tuyệt đối không cho phép TenantAdmin của tổ chức này xem hoặc xóa file của tổ chức khác (Anti-BOLA/IDOR).
- **NFR-PERF-01 (Performance - Batch Processing & Throttling):** Worker quét nền phải chia lô (Chunk size 500 records), sử dụng truy vấn `AsNoTracking()` có chỉ mục (`Index`) phù hợp trên CSDL (`TenantId`, `Lifecycle`, `ExpiresAt`, `ExpiryWarningSentAt`) để thời gian thực thi không vượt quá 5 giây trên 100,000 bản ghi.
- **NFR-DATA-01 (Data Lifecycle & Quota Guarantee - Hard Purge on Expiry):** Người tải lên đã nhận được cảnh báo trước 7 ngày đầy đủ. Khi chạm mốc `ExpiresAt <= UtcNow`, tệp tin được xóa vĩnh viễn trực tiếp trên Cloud Storage và CSDL, hoàn trả Quota 100% không rò rỉ (Zero-Quota-Leakage). Không lưu trữ kéo dài trong Thùng rác.
- **NFR-REL-01 (Reliability - Idempotent Notifications):** Đảm bảo tính lũy thỏa (Idempotency) của thông báo: Sử dụng cờ `ExpiryWarningSentAt` để một tệp tin sắp hết hạn chỉ phát sinh duy nhất 01 thông báo trong mỗi chu kỳ cảnh báo.

---

## 5. Data Model & Schema Changes

### 5.1 Thực thể `FileEntry`
```csharp
public class FileEntry : BaseEntity
{
    // ... các trường hiện có ...

    // CÁC TRƯỜNG RETENTION DO NGƯỜI TẢI LÊN QUYẾT ĐỊNH:
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset? ExpiryWarningSentAt { get; set; }
    public FileExpiryAction ExpiryAction { get; set; } = FileExpiryAction.NotifyTenantOnly;
}
```

### 5.2 Cấu Hình Hệ Thống (appsettings.json)
```json
"RetentionSettings": {
  "DefaultRetentionDays": 30,
  "WarningDaysBeforeExpiry": 7
}
```

### 5.3 Chỉ mục CSDL Đề xuất (Database Index Optimization)
```sql
CREATE INDEX IX_FileEntries_RetentionCheck 
ON FileEntries (TenantId, Lifecycle, ExpiresAt, ExpiryWarningSentAt)
WHERE IsDeleted = 0;
```

---

## 6. Data Contracts, Commands & Queries

### 6.1 Command: Gia hạn thời gian lưu trữ tệp (Uploader / Owner)
```csharp
public record ExtendFileRetentionCommand(Guid FileId, int AdditionalDays) : IRequest<Result<DateTimeOffset>>;
// HTTP Endpoint: POST /api/files/{id}/extend-retention
```

### 6.2 Query: Danh Sách Tệp Tin Sắp Hết Hạn (TenantAdmin Only)
```csharp
public record GetExpiringFilesQuery : IRequest<Result<PaginatedList<ExpiringFileDto>>>
{
    public Guid? DepartmentId { get; init; }
    public int DaysThreshold { get; init; } = 7;
    public bool OnlyExpired { get; init; } = false;
    public int PageNumber { get; init; } = 1;
    public int PageSize { get; init; } = 20;
}
```

### 6.3 Query: Tệp Sắp Hết Hạn Của Cá Nhân (Uploader / Owner)
```csharp
public record GetMyExpiringFilesQuery : IRequest<Result<List<MyExpiringFileDto>>>;
// HTTP Endpoint: GET /api/files/my-expiring
```

### 6.4 Thao Tác Xóa Tệp Tin Hết Hạn Sớm (TenantAdmin)
```csharp
public record PermanentDeleteFileCommand(Guid FileId, string IdempotencyKey) : IRequest<MutationReceipt>;
// HTTP Endpoint: DELETE /api/files/{id}/permanent
```

---

## 7. Acceptance Criteria (BDD / Gherkin)

### Scenario 1: Người dùng tải tệp tin và chủ động chọn thời hạn lưu trữ
- **Given** người dùng `NguyenVanA` đăng nhập vào hệ thống.
- **When** người dùng tải lên tệp `TaiLieuNghienCuu.pdf` kèm tham số `RetentionDays = 180`.
- **Then** tệp tin được lưu thành công vào CSDL.
- **And** trường `FileEntry.ExpiresAt` được gán bằng `UtcNow + 180 ngày`.
- **And** trường `FileEntry.ExpiryWarningSentAt` có giá trị `null`.

### Scenario 2: Người dùng tải tệp tin không chọn thời hạn (Áp dụng mặc định)
- **Given** người dùng `NguyenVanA` tải lên tệp `BaoCaoNhanh.xlsx` không truyền `RetentionDays`.
- **When** yêu cầu tải lên được xử lý thành công.
- **Then** hệ thống tự động gán `RetentionDays = 30` (từ cấu hình hệ thống).
- **And** `FileEntry.ExpiresAt` được gán bằng `UtcNow + 30 ngày`.

### Scenario 3: Người dùng chủ động gia hạn thời hạn lưu trữ
- **Given** tệp tin `TaiLieuNghienCuu.pdf` của `NguyenVanA` có hạn đến ngày mai.
- **When** `NguyenVanA` gửi yêu cầu gia hạn qua `POST /api/files/{id}/extend-retention` với `AdditionalDays = 90`.
- **Then** hệ thống cộng thêm 90 ngày vào `ExpiresAt`.
- **And** trường `ExpiryWarningSentAt` được đặt lại về `null`.
- **And** nhật ký `AuditLog` ghi nhận hành động `ExtendFileRetention`.

### Scenario 4: Quét nền phát hiện file sắp hết hạn và gửi cảnh báo trước 7 ngày
- **Given** tệp tin `BaoCaoNhanh.xlsx` còn 5 ngày nữa là hết hạn.
- **And** `ExpiryWarningSentAt == null`.
- **When** `FileRetentionMonitoringWorker` thực thi chu kỳ quét định kỳ.
- **Then** hệ thống tạo 01 thông báo In-App nhắc nhở gửi riêng cho `NguyenVanA` (kèm nút tải backup và nút gia hạn).
- **And** hệ thống tạo 01 thông báo Quota tổng hợp gửi cho `TenantAdmin`.
- **And** trường `ExpiryWarningSentAt` được cập nhật thời điểm quét.

### Scenario 5: Tự động xóa vĩnh viễn tệp tin khi chạm mốc hết hạn
- **Given** tệp tin `BaoCaoNhanh.xlsx` đã quá ngày hết hạn (`ExpiresAt <= UtcNow`).
- **When** `FileRetentionMonitoringWorker` thực thi chu kỳ quét định kỳ.
- **Then** tệp tin vật lý trên Cloud Storage (Google Drive / S3 / MinIO) bị xóa vĩnh viễn.
- **And** dung lượng Quota được hoàn trả ngay lập tức qua `UploadQuota.ReleaseAsync`.
- **And** bản ghi `FileEntry` và `FileMetadata` (nếu có) bị xóa khỏi CSDL.
- **And** nhật ký `AuditLog` ghi nhận hành động `FileExpiredAutoPurged`.

---

## 8. Out of Scope (Các Hạng Mục Ngoài Phạm Vi)

- Trưởng phòng (`DepartmentAdmin`) áp đặt thời hạn lưu trữ chung cho cả phòng ban (đã bị loại bỏ theo chỉ đạo).
- Tự động nhận diện nội dung văn bản (OCR / AI) để tự đề xuất thời gian hết hạn lưu trữ.
- Khôi phục tệp tin sau khi đã bị xóa vĩnh viễn khi hết hạn.

---

## 9. Feature Lock

```markdown
- Locked scope: Uploader-Driven File Retention & Expiration Lifecycle (Người tải lên tự quyết định RetentionDays khi upload; giá trị mặc định 30 ngày nếu không nhập; chủ sở hữu có quyền gia hạn; quét nền gửi thông báo trước 7 ngày nhắc backup/gia hạn; tự động xóa vĩnh viễn khi hết hạn hoàn Quota ngay lập tức; TenantAdmin quản trị danh sách file hết hạn và dọn dẹp sớm).
- Deferred work: AI Auto-Classification for Retention, Email Delivery Dispatcher.
- Change path: /sdd-update --feature=file-retention-lifecycle --artifact=spec --bump=major --reason="Switch from Department-Based to Uploader-Driven Retention per Human Owner direction"
- Lock boundary: Feature-level retention subsystem; không phá vỡ logic Storage & Quota của luồng Upload hiện có.
```

---

## 10. Change Impact Record

```markdown
- Changed intent, requirement, architecture, or task assumption: 
  1. Loại bỏ 100% quyền cấu hình thời hạn phòng ban của Trưởng phòng (bỏ REQ-RET-01 -> REQ-RET-05 cũ, bỏ PUT /api/department/retention-policy).
  2. Trao toàn quyền quyết định RetentionDays cho Người tải tệp lên (Uploader / Owner) khi upload (REQ-RET-01 mới).
  3. Cung cấp cơ chế giá trị mặc định fallback (30 ngày) khi người dùng không chọn (REQ-RET-02 mới).
  4. Bổ sung quyền gia hạn lưu trữ cho Chủ sở hữu (REQ-RET-05 mới).
  5. Giữ nguyên cảnh báo trước 7 ngày và Hard Purge tự động khi đến hạn (REQ-RET-08, REQ-RET-09).
- Feature Lock boundary affected: Chuyển đổi mô hình cốt lõi từ Department-Based sang Uploader-Driven.
- Material state-change classification: Major business rule change & Contract deprecation.
- Downstream artifacts invalidated: CONTEXT.md (cập nhật v2.0.0), PLAN.md, TASKS.md.
- Required trace, test, and sync actions: Cập nhật UploadFileCommandHandler, bỏ endpoint department retention policy.
- Review follow-up: Architecture & Security Review Mandatory.
```

---

## 11. AI Recommendation & Human Final Review

### AI Agent Recommendation
- **Status:** `PENDING HUMAN REVIEW`
- **Assessment:** SPEC.md phiên bản 2.0.0 đã chuyển đổi triệt để theo chỉ đạo của Human Project Owner:
  1. Loại bỏ hoàn toàn sự can thiệp của Trưởng phòng vào thời hạn lưu trữ của người khác.
  2. Trao 100% quyền tự quyết số ngày lưu trữ (`RetentionDays`) cho chính người tải tệp lên (Uploader / Owner).
  3. Duy trì giá trị mặc định an toàn (30 ngày) để bảo đảm không rò rỉ Quota vô hạn.
  4. Cung cấp API gia hạn (`extend-retention`) cho người dùng.
  5. Bảo đảm nguyên tắc cảnh báo trước 7 ngày và Xóa vĩnh viễn khi đến hạn để hoàn Quota ngay lập tức.
- **Next Step:** Human Reviewer phê duyệt `SPEC.md` v2.0.0.

### Human Final Review
- **Reviewer:** PENDING HUMAN REVIEW
- **Decision:** PENDING HUMAN REVIEW
- **Timestamp:** PENDING HUMAN REVIEW
