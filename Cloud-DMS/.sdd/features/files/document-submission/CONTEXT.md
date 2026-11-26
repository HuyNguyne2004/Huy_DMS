# SDD Phase 0: Context Discovery — Single-Action Document Ingestion & Metadata Submission (Quy Trình Nộp Tài Liệu 1 Bước Nguyên Tử Kèm Siêu Dữ Liệu & Quản Lý Thời Hạn Lưu Trữ)

- **Feature Slug:** `document-submission`
- **Module:** `Core Document Management / Ingestion Subsystem`
- **Version:** `2.0.0`
- **Scope:** Khảo sát bối cảnh, ranh giới kiến trúc và quy trình nghiệp vụ nộp/tải lên tài liệu số hoàn chỉnh theo mô hình **1 API Nguyên tử (Atomic Single-Action Submission)**: Người dùng tải tài liệu vào Drive cá nhân (`Personal Drive`) qua 1 Form duy nhất, siêu dữ liệu (Metadata) tinh gọn (Tác giả tự động trích xuất từ JWT), bảo mật mặc định Riêng tư (Private) chuẩn Google Drive (chia sẻ qua tính năng Share sẵn có), cấu hình thời hạn lưu trữ chủ động (`RetentionDays`), và cơ chế bồi hoàn tự động (Compensating Transaction) chống tuyệt đối tình trạng tệp mồ côi (File rác). Thiết lập ranh giới phân công độc lập: một người phụ trách Dịch vụ Lưu trữ & Quét mã độc (Storage Service Engine), một người phụ trách Nghiệp vụ Siêu dữ liệu, Vòng đời & API (Metadata & Lifecycle).
- **Status:** `PENDING HUMAN REVIEW`
- **Spec Depth Baseline:** `DETAILED`
- **Risk Posture:** `MEDIUM`
- **Review Route:** `Architecture & Security Review Mandatory`
- **Decision Owner:** Tech Lead & Architecture Board (@arch-board)

---

## 1. Intent Packet (Mục tiêu Cốt lõi)

### WHAT (Hệ thống cần làm gì ở góc độ người dùng & nghiệp vụ)

Cung cấp quy trình nộp tài liệu trực quan, thao tác trong **1 bước duy nhất (Single-Form Submit)** thông qua **1 API duy nhất**, bảo đảm an toàn dữ liệu và trải nghiệm người dùng liền mạch:

1. **Giao diện Người dùng — Form Nộp Tài Liệu 1 Bước (Single Modal/Form):**
   - **Vị trí lưu trữ:** Người dùng tải vào **Drive cá nhân (`Personal Drive`)** của chính mình (chọn Thư mục gốc hoặc thư mục con cá nhân).
   - **Đính kèm tệp:** Chọn 1 tệp tài liệu từ máy tính (PDF, Word, Excel, ZIP...).
   - **Siêu dữ liệu mô tả (Metadata Entry):**
     - **Tác giả (Author):** **Tự động trích xuất 100% từ JWT Token đăng nhập** (`User.FullName` / `Email`), không bắt người dùng phải tự gõ lại thông tin bản thân.
     - **Tiêu đề (Title & Other Title):** Nhập tiêu đề chính của tài liệu và tiêu đề phụ / tên đề tài nghiên cứu liên quan.
     - **Ngày phát hành (Date of Issue):** Năm (*Year* - bắt buộc), Tháng (*Month*), Ngày (*Day*).
     - **Từ khóa & Tóm tắt:** 
       - Danh sách từ khóa (*Keywords* - phân cách bằng dấu phẩy).
       - Tóm tắt nội dung tài liệu (*Abstract*).
       - Mô tả ngắn (*Description*).
     - *(Đã loại bỏ hoàn toàn các trường hàn lâm rườm rà: Đơn vị tài trợ/Sponsors, Nhà xuất bản/Publisher, Thể loại/Document Type, Ngôn ngữ, Trích dẫn APA, Mã ISBN/ISSN/DOI).*
   - **Cấu hình thời hạn lưu trữ (Retention Policy):**
     - Người dùng được chủ động nhập **số ngày đến hạn (`RetentionDays`)** (ví dụ: 30 ngày, 90 ngày, 365 ngày). Nếu để trống, hệ thống tự động áp dụng thời hạn mặc định theo phòng ban/hệ thống.
   - **Bảo mật mặc định Riêng tư (Private by Default):**
     - Tài liệu sau khi đăng mặc định là Riêng tư — chỉ người dùng tải lên mới xem được (chuẩn Google Drive). Khi cần chia sẻ cho đồng nghiệp thì dùng nút *Share File* sẵn có.
   - **Nút hành động:** Người dùng bấm nút **"Đăng lên" (Submit)** -> Trình duyệt gửi **1 request `multipart/form-data` duy nhất** lên máy chủ.

2. **Cơ chế Giao dịch Nguyên tử & Chống File Rác (Zero Orphaned Files via Compensating Transaction):**
   - Xử lý All-or-Nothing trong 1 chu trình:
     1. Nhận luồng nhị phân tệp và gói siêu dữ liệu cùng lúc.
     2. Quét mã độc ClamAV thời gian thực (Fail-Closed).
     3. Tính toán mã băm SHA-256 bảo đảm toàn vẹn.
     4. Tải tệp lên Cloud Storage (MinIO / S3) và khấu trừ hạn mức Quota cá nhân.
     5. Lưu đồng thời bản ghi `FileEntry` và bản ghi `FileMetadata` vào CSDL trong cùng một Transaction, kích hoạt trạng thái hoạt động (`FileLifecycle.Active`).
   - **Cơ chế bồi hoàn (Rollback):** Nếu người dùng ngắt kết nối giữa chừng, bấm Hủy, hoặc CSDL gặp sự cố ở bước 5, hệ thống lập tức tự động kích hoạt lệnh bồi hoàn: **Xóa ngay tệp vừa tải lên Cloud Storage và hoàn trả Quota**. **Tuyệt đối không để lại bất kỳ tệp mồ côi (file rác) nào trên hệ thống**.

3. **Chu trình Cảnh báo & Tự động xóa vĩnh viễn (Post-Upload Retention Lifecycle):**
   - **Trước khi đến hạn (Warning - trước 7 ngày):** Background worker tự động gửi thông báo In-App nhắc nhở người dùng chủ động tải về sao lưu (backup) hoặc gia hạn thêm ngày. File hiển thị nổi bật trong mục *Tệp sắp hết hạn*.
   - **Khi đến hạn (`ExpiresAt <= Now`):** Hệ thống tự động **tiêu hủy vĩnh viễn tệp trên Cloud Storage/S3 và CSDL ngay lập tức**, hoàn trả 100% Quota, ghi `AuditLog` loại `FileExpiredPermanentlyDeleted` và gửi thông báo xác nhận tệp đã bị xóa vĩnh viễn để giải phóng dung lượng.
   - **Gia hạn thời gian (Extend Retention):** Người dùng có thể bấm nút gia hạn trong 7 ngày cảnh báo để cộng thêm số ngày lưu trữ bất kỳ lúc nào nếu muốn giữ lại tài liệu.

---

### WHY (Tại sao cần tính năng này & Giải quyết vấn đề gì)

1. **Giải quyết triệt để vấn đề Tệp rác (Orphan / Zombie Files):**
   - Nếu tách thành nhiều API riêng biệt (upload file trước, gửi metadata sau), việc người dùng hủy giữa chừng hoặc mất mạng sẽ biến file trên S3 thành file vô chủ, lãng phí dung lượng lưu trữ. Gộp thành 1 API nguyên tử có cơ chế bồi hoàn giải quyết triệt để rủi ro này.
2. **Trải nghiệm người dùng tinh giản tối đa (KISS Principle):**
   - Người dùng chỉ thao tác trên 1 Form duy nhất, điền thông tin và bấm "Đăng lên" 1 lần. Không có thủ tục chuyển bước phức tạp, không bắt nhập lại tác giả, không bắt tick bản quyền rườm rà.
3. **Tìm kiếm thông minh nhờ Siêu dữ liệu chuẩn hóa:**
   - Tài liệu có đầy đủ Tiêu đề, Tóm tắt, Từ khóa, phục vụ bộ máy tìm kiếm toàn văn và ngữ nghĩa (Hybrid Search RRF).
4. **Phân chia công việc độc lập, rõ ràng cho 2 lập trình viên:**
   - Người làm Up File: Viết Service hạ tầng lưu trữ vật lý (Storage & ClamAV Engine).
   - Bạn: Viết Controller, Command Handler, JWT Claims, Metadata, Retention Policy và chu trình cảnh báo. Hai người phối hợp qua Interface nội bộ, không xung đột mã nguồn.

---

### Definition of Done (DoD của Pha 0)

- [x] Quy định rõ ràng quy trình nộp tài liệu 1 bước nguyên tử qua 1 API duy nhất `POST /api/documents/upload-with-metadata`.
- [x] Thiết lập cơ chế bồi hoàn (Compensating Transaction) đảm bảo không sinh ra tệp rác trên S3/MinIO.
- [x] Tác giả tự động trích xuất 100% từ JWT Token.
- [x] Lược bỏ toàn bộ các trường không cần thiết (Sponsors, Publisher, Document Type, Citation...).
- [x] Mặc định Riêng tư (Private) chuẩn Google Drive.
- [x] Ranh giới Interface giữa Service lưu trữ và Handler nghiệp vụ được định nghĩa cụ thể.
- [x] Làm rõ quy trình cảnh báo sao lưu trước 7 ngày và tự chuyển `Binned` khi đến hạn.

---

## 2. Business Context & User Pain Points

| Hiện trạng & Vấn đề (User Pain) | Kỳ vọng giải quyết (Desired Behavior) |
| :--- | :--- |
| **Quy trình nhiều API sinh ra file rác khi người dùng hủy dở:** Nếu upload file trước rồi mới điền metadata, người dùng đóng tab giữa chừng sẽ để lại file rác chiếm dụng Quota. | **1 API Nguyên tử + Bồi hoàn (Compensating Transaction):** Gửi cả file và metadata trong 1 request. Nếu có sự cố, hệ thống tự động xóa file trên S3 và hoàn trả Quota ngay lập tức. |
| **Bắt người dùng nhập lại thông tin bản thân:** | **Tự động trích xuất từ JWT:** Hệ thống tự gán `Author = CurrentUser.FullName` từ token đăng nhập. |
| **Quá nhiều trường dữ liệu hàn lâm gây nản lòng:** | **Chắt lọc siêu dữ liệu cốt lõi:** Chỉ giữ Tiêu đề, Ngày phát hành, Từ khóa, Tóm tắt và Mô tả ngắn. |
| **Phân quyền truy cập rối rắm (Open Access, Embargo...):** | **Mô hình Google Drive (Private by Default):** Tệp tải lên mặc định là Riêng tư. Khi cần cho người khác xem thì dùng nút "Chia sẻ" (Share) trực tiếp. |
| **Mất dữ liệu đột ngột khi hết hạn lưu trữ:** | **Chủ động chọn hạn dùng + Cảnh báo backup:** Người dùng tự đặt số ngày hết hạn; nhận thông báo nhắc sao lưu trước 7 ngày và giữ trong mục Chuẩn bị xóa thêm 30 ngày trước khi tiêu hủy. |

---

## 3. Team Collaboration & Architecture Contract (Ranh Giới Phân Chia Công Việc)

Hai người hợp tác thông qua một **Interface Dịch vụ Lưu trữ Vật lý (`IPhysicalFileStorageService`)** chuẩn Clean Architecture:

```mermaid
sequenceDiagram
    autonumber
    actor User as Người dùng (Form Nộp 1 Bước)
    participant Ctrl as BẠN (DocumentsController)
    participant Handler as BẠN (UploadDocumentWithMetadataCommandHandler)
    participant Engine as CODE CÓ SẴN (UploadFileCommandHandler)
    participant DB as CSDL (FileEntry + FileMetadata)
    participant S3 as MinIO / AWS S3

    User->>Ctrl: 1. POST /api/documents/upload-with-metadata (File + Metadata JSON)
    Ctrl->>Handler: 2. Gửi Command qua MediatR
    
    rect rgb(240, 248, 255)
    Note over Handler, Engine: GIAI ĐOẠN 1: Vận dụng 100% code Features/Files có sẵn (Người kia quản lý)
    Handler->>Engine: 3. await _mediator.Send(new UploadFileCommand(...))
    Engine->>Engine: Quét mã độc ClamAV (Fail-Closed)
    Engine->>S3: Tải file lên Cloud Storage & Tính SHA-256
    Engine->>DB: Trừ Quota dung lượng cá nhân & Tạo FileEntry
    Engine-->>Handler: 4. Trả về FileEntryDto (có FileId vừa tạo)
    end

    rect rgb(255, 250, 240)
    Note over Handler, DB: GIAI ĐOẠN 2: Lưu nghiệp vụ & Siêu dữ liệu (Bạn phụ trách)
    Handler->>Handler: 5. Trích xuất Author từ JWT, tính ExpiresAt = Now + retentionDays
    Handler->>DB: 6. Ghi CSDL: FileMetadata & Cập nhật ExpiresAt
    
    alt Nếu ghi CSDL Thất bại / Lỗi
        Handler->>Engine: 6a. Gọi lệnh có sẵn: await _mediator.Send(new PermanentDeleteFileCommand(fileId))
        Engine->>S3: Xóa file vừa upload
        Engine->>DB: Hoàn trả lại Quota
        Handler-->>User: 6b. Trả về lỗi (Không bao giờ có file rác!)
    else Ghi CSDL Thành công
        Handler-->>User: 7. Báo thành công (DocumentId, Title, ExpiresAt)
    end
    end
```

### Phân công trách nhiệm cụ thể:

| Thành viên | Trách nhiệm & Thành phần mã nguồn |
| :--- | :--- |
| **Người làm Up File** | **Quản lý & Hoàn thiện code có sẵn trong `Features/Files`:**<br>- Quản lý thư mục `Features/Files/Commands/UploadFile` và `BeginMultipartUpload`.<br>- Tối ưu tốc độ tải, cấu hình ClamAV, MinIO/S3, và quản lý Quota.<br>- Đảm bảo `UploadFileCommand` và `PermanentDeleteFileCommand` luôn hoạt động chuẩn xác. |
| **BẠN (Chủ trì Feature)** | **Xây dựng Toàn bộ API, CQRS Command, Metadata & Vòng đời:**<br>- Controller: `POST /api/documents/upload-with-metadata`<br>- Command Handler: `UploadDocumentWithMetadataCommandHandler`<br>- Tự động trích xuất Tác giả từ JWT Claims (`CurrentUser.FullName`).<br>- Xử lý tính toán ngày hết hạn (`ExpiresAt = Now + retentionDays`).<br>- Lưu thực thể `FileMetadata`.<br>- Điều phối gọi bồi hoàn (`PermanentDeleteFileCommand`) nếu lỗi CSDL để diệt file rác.<br>- API Gia hạn: `POST /api/files/{id}/extend-retention`.<br>- Nâng cấp Background Worker cảnh báo sao lưu trước 7 ngày và tự chuyển `Binned` khi đến hạn. |

---

## 4. Danh Mục API Endpoints Tinh Gọn (Chỉ 2 API Toàn Luồng)

Toàn bộ phân hệ chỉ cần **đúng 2 API** cực kỳ trong sáng:

### 1. `POST /api/documents/upload-with-metadata` — Nộp tài liệu nguyên tử (API Chính)
- **Phương thức:** `POST (multipart/form-data)`
- **Request Form Fields:**
  - `file`: Tệp nhị phân đính kèm (bắt buộc).
  - `folderId`: Guid (tùy chọn, nếu để trống lưu vào thư mục gốc cá nhân).
  - `title`: string (tiêu đề chính, bắt buộc).
  - `otherTitle`: string (tiêu đề phụ / đề tài, tùy chọn).
  - `issueYear`: int (năm phát hành, bắt buộc).
  - `issueMonth`: int? (tháng phát hành).
  - `issueDay`: int? (ngày phát hành).
  - `keywords`: string (từ khóa phân cách bằng dấu phẩy).
  - `abstract`: string (tóm tắt nội dung tài liệu).
  - `description`: string (mô tả ngắn).
  - `retentionDays`: int? (số ngày lưu trữ trước khi hết hạn, tùy chọn).
- **Xử lý ngầm phía máy chủ:**
  - Tác giả tự động trích xuất: `Author = CurrentUser.FullName`.
  - Quyền truy cập: Mặc định là `Private` (thuộc Drive cá nhân của người dùng).
  - Tự động gọi cơ chế bồi hoàn dọn file rác nếu có bất kỳ lỗi nào xảy ra.

### 2. `POST /api/files/{id}/extend-retention` — Gia hạn lưu trữ khi sắp hết hạn (Hậu kỳ)
- **Phương thức:** `POST (application/json)`
- **Payload:** `{ "additionalDays": 30 }`
- **Tác dụng:** Dành cho người dùng khi nhận được thông báo *"Tệp sắp hết hạn sau 7 ngày"*. Bấm nút gia hạn để cộng thêm số ngày vào `ExpiresAt` và đặt lại `ExpiryWarningSentAt = null` để thiết lập chu kỳ cảnh báo mới.

---

## 5. Cấu Trúc Dữ Liệu Bảng `FileMetadata` (Domain Entity)

Bảng `FileMetadata` được tạo riêng biệt, quan hệ 1-1 với `FileEntry` để giữ cấu trúc Clean Architecture:

```csharp
public class FileMetadata : BaseEntity
{
    // Khóa chính đồng thời là Khóa ngoại tới FileEntry
    public Guid FileEntryId { get; set; }
    public FileEntry FileEntry { get; set; } = null!;

    // Tác giả trích xuất từ JWT
    public string Author { get; set; } = string.Empty;

    // Siêu dữ liệu mô tả tinh gọn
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

## 6. Quy Trình Vòng Đời Tự Động Hóa (Retention & Auto-Trash)

```mermaid
flowchart TD
    Submit[Người dùng nộp tài liệu: POST /upload-with-metadata] --> Store[Lưu trữ S3 + Metadata + Quota]
    Store --> ActiveState[File hoạt động trong Personal Drive<br/>ExpiresAt = Now + retentionDays]
    
    ActiveState --> Worker[FileRetentionMonitoringWorker giám sát hàng giờ]
    
    Worker -->|ExpiresAt <= Now + 7 days| WarnUser[Gửi In-App Notification:<br/>'Tệp sắp hết hạn, vui lòng tải về sao lưu']
    WarnUser --> Decision{Người dùng hành động?}
    
    Decision -->|Bấm Gia hạn: POST /extend-retention| Extend[Cộng thêm ngày vào ExpiresAt<br/>Tiếp tục duy trì trạng thái Active]
    
    Decision -->|Không gia hạn & Đến ngày: ExpiresAt <= Now| AutoBin[Tự động chuyển sang FileLifecycle.Binned<br/>Đưa vào mục Chuẩn bị xóa / Thùng rác]
    AutoBin --> AlertUrgent[Gửi Notification khẩn cấp:<br/>'Tệp đã hết hạn, bạn có 30 ngày để tải backup trước khi tiêu hủy']
    
    AlertUrgent -->|Sau 30 ngày trong Binned| Purge[TrashPurgeWorker tiêu hủy vĩnh viễn trên S3<br/>Hoàn trả dung lượng Quota]
```

---

## 7. Methodology Profile & Risk Assessment

- **Depth Baseline:** `DETAILED`
- **Rationale:** Giải pháp giải quyết triệt để bài toán tệp mồ côi (file rác) qua cơ chế bồi hoàn, bảo đảm tính toàn vẹn giao dịch trên hệ thống phân tán đa đám mây (Multi-Cloud Storage).
- **Risk Posture:** `LOW-MEDIUM` (Rủi ro giảm mạnh do quy trình đã được thu gọn thành 1 API duy nhất, không có phân quyền rườm rà, bảo mật Private chuẩn Google Drive).
- **Review Route:** Architecture & Security Review.
- **Unresolved Decision Owner:** Tech Lead (@architecture-team).

---

## 8. Describe-Back Record (Bản Tường Thuật Nhất Quán)

- **WHAT:** Xây dựng tính năng nộp tài liệu vào Drive cá nhân trong 1 bước duy nhất qua 1 API `POST /api/documents/upload-with-metadata`. Nhập Tiêu đề, Ngày phát hành, Từ khóa, Tóm tắt, Mô tả; Tác giả tự lấy từ JWT; bảo mật mặc định Private; cấu hình số ngày hết hạn; cơ chế bồi hoàn xóa ngay file rác trên S3 nếu lỗi CSDL; worker cảnh báo sao lưu trước 7 ngày và tự chuyển thùng rác khi đến hạn; API gia hạn thêm ngày.
- **WHY:** Trải nghiệm người dùng tinh giản tuyệt đối; loại bỏ 100% nguy cơ sinh ra file rác; chia việc cho 2 lập trình viên cực kỳ mạch lạc qua Interface lưu trữ.
- **BOUNDARY:** Người làm Up File phụ trách `IPhysicalFileStorageService` (S3/MinIO, ClamAV, Quota, Rollback); Bạn phụ trách API Controller, Command Handler, JWT Claims, Metadata, Retention và Worker cảnh báo.

---

## 9. AI Recommendation & Human Final Review

### AI Agent Recommendation
- **Recommendation Status:** `PENDING HUMAN REVIEW`
- **Recommended Action:** Phê duyệt tài liệu CONTEXT.md phiên bản 2.0.0 (Mô hình 1 API Nguyên tử tinh gọn, chống file rác tuyệt đối). Sau khi phê duyệt, tiến hành Pha 1 (SPEC.md) và triển khai mã nguồn.
- **Review Protocol Reference:** Tuân thủ `.claude/skills/_shared/ai-review-protocol.md`.

### Human Final Review
- **Review Status:** `APPROVED`
- **Reviewer:** `@user` (Human Project Owner)
- **Decision:** `APPROVED` — Chốt phương án 1 API nguyên tử có cơ chế bồi hoàn chống file rác, metadata tinh gọn, lấy tác giả từ JWT, mặc định Private, cấu hình retention days cảnh báo backup.
- **Timestamp:** 2026-11-03T13:24:00Z
- **Comments:** Tiến hành viết SPEC.md theo chuẩn SDD skill.
