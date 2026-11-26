# SDD Phase 0: Context Discovery — Folder Creation Feature (Tạo Thư Mục Đồng Bộ Google Drive)

- **Feature Slug:** `file-create-folder`
- **Module:** `Core Document Management / Storage Subsystem`
- **Version:** `1.0.0`
- **Scope:** Khảo sát bối cảnh, ranh giới nghiệp vụ và các yêu cầu kỹ thuật cho tính năng tạo thư mục mới (Folder Creation) theo mô hình phân cấp Google Drive. Thư mục được tạo ra phải đồng thời xuất hiện nhất quán trong Cơ sở dữ liệu (`Folders` table) và trên Google Drive Cloud Storage (thông qua `IStorageService.CreateFolderAsync`), hỗ trợ cấu trúc cây thư mục lồng nhau đa cấp, phân quyền theo vai trò và cơ chế bồi hoàn chống thư mục rác (Compensating Transaction).
- **Status:** `PENDING HUMAN REVIEW`
- **Spec Depth Baseline:** `DETAILED`
- **Decision Owner:** Tech Lead & Security Lead (@arch-board)

---

## 1. Intent Packet (Mục tiêu Cốt lõi)

### WHAT (Hệ thống cần làm gì ở góc độ người dùng & nghiệp vụ)
1. **Khởi tạo thư mục phân cấp linh hoạt (Hierarchical Folder Creation):**
   - Cung cấp API `POST /api/files/folders` cho phép người dùng (`Employee`, `DepartmentAdmin`, `TenantAdmin`) tạo một thư mục mới trong hệ thống.
   - Nhận các tham số đầu vào: Tên thư mục (`name`), định danh thư mục cha (`parentFolderId`, tùy chọn).
   - Cho phép tạo thư mục con lồng nhau nhiều cấp (Nested Folders) tương tự trải nghiệm người dùng trên Google Drive.
2. **Đồng bộ song song hai phía (Dual-Storage Synchronization):**
   - **Phía Google Drive:** Tạo thư mục vật lý tương ứng trên Google Drive bằng Google Drive API v3 (MIME type `application/vnd.google-apps.folder`) đặt bên trong thư mục cha tương ứng trên Cloud (`parentCloudFolderId`), nhận về mã định danh `CloudFolderId` (Google Drive Folder ID).
   - **Phía Cơ sở dữ liệu:** Khởi tạo bản ghi trong bảng `Folders` liên kết đầy đủ `Id` (GUID), `TenantId`, `DepartmentId`, `OwnerId`, `ParentFolderId`, `Name`, và lưu trữ chính xác `CloudFolderId` từ Google Drive.
3. **Bảo đảm toàn vẹn dữ liệu & Giao dịch bồi hoàn (Compensating Transaction / Anti-Ghost):**
   - Nếu quá trình gọi Google Drive API thất bại: Hủy thao tác, không tạo bản ghi rác trong CSDL, thông báo lỗi rõ ràng cho người dùng.
   - Nếu Google Drive đã tạo thư mục thành công nhưng quá trình ghi CSDL gặp lỗi (xung đột tên, lỗi mạng DB, timeout): Tự động kích hoạt cơ chế bồi hoàn gọi `IStorageService.DeleteFileAsync(cloudFolderId)` để tiêu hủy thư mục vừa sinh trên Google Drive, ngăn chặn triệt để tình trạng thư mục mồ côi (Orphan / Ghost Folders).
4. **Cô lập tổ chức & Kiểm soát phân quyền nghiêm ngặt (Multi-Tenant & Anti-IDOR):**
   - Người dùng chỉ được phép tạo thư mục trong phạm vi Tenant và Department của mình.
   - Khi truyền `parentFolderId`, hệ thống bắt buộc kiểm tra thư mục cha phải tồn tại, thuộc cùng `TenantId` và người dùng có quyền ghi/cập nhật (`file.update` / `file.upload`) trên thư mục cha đó.
5. **Ghi nhật ký kiểm toán (Audit Logging):**
   - Ghi nhận hành vi tạo thư mục thành công hoặc thất bại vào bảng `AuditLogs` với các thông tin: `UserId`, `TenantId`, `Action = "CreateFolder"`, `FolderId`, `CloudFolderId`.

### WHY (Tại sao cần tính năng này & giải quyết vấn đề gì)
- **Tổ chức tài liệu khoa học & Thân thiện người dùng:** Thay vì lưu trữ tệp tin dưới dạng danh sách phẳng (Flat list), người dùng có thể gom nhóm tài liệu theo từng dự án, hợp đồng, phòng ban hoặc thư mục cá nhân theo mô hình cây thư mục quen thuộc như Google Drive / File Explorer.
- **Tính nhất quán giữa Hệ thống và Cloud Storage:** Đảm bảo khi Quản trị viên mở trực tiếp Google Drive của cơ quan/doanh nghiệp, cấu trúc cây thư mục phản ánh hoàn toàn chuẩn xác cấu trúc được hiển thị trên giao diện Cloud-DMS.
- **Bảo mật và an toàn dữ liệu:** Ngăn ngừa các lỗ hổng leo quyền IDOR/BOLA khi người dùng cố tình tạo thư mục lồng vào thư mục của tổ chức hoặc phòng ban khác.

### Definition of Done (DoD của Pha 0)
- [x] Làm rõ toàn bộ tác nhân (`Employee`, `DepartmentAdmin`, `TenantAdmin`) và quyền hạn tương ứng.
- [x] Lập từ điển thuật ngữ nghiệp vụ (`Domain Glossary`) chuẩn hóa.
- [x] Xác định rõ ràng các quy tắc kiểm tra hợp lệ dữ liệu (Validation Rules) cho tên thư mục và thư mục cha.
- [x] Thiết kế sơ đồ luồng dữ liệu (Data Flow) và ranh giới phân tầng Clean Architecture.
- [x] Định hình chiến lược xử lý lỗi hai pha và giao dịch bồi hoàn (Compensating Transaction) khi thao tác với Google Drive.
- [x] Ghi nhận đầy đủ Methodology Profile, Open Questions kèm disposition, và Describe-back record.

### Boundaries (Phạm vi bao gồm)
- Tiếp nhận yêu cầu tạo thư mục đơn lẻ thông qua API REST.
- Kiểm tra quyền hạn và tính hợp lệ của `parentFolderId`.
- Giao tiếp với `IStorageServiceFactory` và `GoogleDriveStorageService` để sinh thư mục trên Google Drive.
- Lưu trữ thực thể `Folder` vào CSDL và bồi hoàn nếu có sự cố.

### Exclusions (Phạm vi loại trừ / Tạm hoãn)
- **Đổi tên thư mục (Rename Folder):** Sẽ được triển khai trong tính năng quản lý thư mục nâng cao riêng.
- **Di chuyển thư mục (Move / Drag & Drop Folder):** Di chuyển cây thư mục giữa các cha khác nhau (yêu cầu cập nhật `ParentFolderId` trong DB và gọi update parents trên Google Drive) được hoãn sang pha sau.
- **Xóa thư mục đệ quy (Recursive Delete Folder):** Xóa toàn bộ tệp tin và thư mục con bên trong sẽ thuộc về luồng Delete Folder độc lập.
- **Chia sẻ phân quyền trên từng thư mục con (Subfolder ACL Granular Sharing):** Tạm thời thừa kế quyền từ thư mục cha / phòng ban.

---

## 2. Business Context & User Pain Points

| Hiện trạng & Vấn đề (User Pain) | Kỳ vọng giải quyết (Desired Behavior) |
| :--- | :--- |
| **Không có khả năng tạo thư mục con (Flat Storage):** Hiện tại hệ thống chỉ tự động tạo một số thư mục cố định khi setup phòng ban/nhân viên, người dùng không thể tự tạo thêm thư mục để quản lý hồ sơ theo ý muốn. | Cung cấp nút "Tạo thư mục mới" trên giao diện (tương tự nút "New > New Folder" của Google Drive), cho phép đặt tên và tạo thư mục ngay tại vị trí người dùng đang duyệt. |
| **Lệch pha giữa Google Drive và CSDL (Out-of-Sync / Ghost Folders):** Nếu chỉ tạo thư mục trong CSDL mà không tạo trên Google Drive, file upload vào thư mục này sẽ bị đặt sai vị trí trên Google Drive. Nếu tạo trên Google Drive trước nhưng DB lỗi thì sinh thư mục rác chiếm dụng tài nguyên. | Đồng bộ hai chiều nguyên tử (Dual-Write Consistency): Tạo folder trên Google Drive để lấy `CloudFolderId`, sau đó lưu vào CSDL. Nếu lưu CSDL thất bại, tự động kích hoạt bồi hoàn xóa folder trên Google Drive. |
| **Trùng tên thư mục trong cùng một cấp:** Người dùng tạo nhiều thư mục cùng tên trong cùng một thư mục cha gây nhầm lẫn trên Google Drive và vi phạm ràng buộc Unique Index trong CSDL. | Kiểm tra tính duy nhất của tên thư mục trong cùng thư mục cha (`TenantId + ParentFolderId + Name`) trước khi gọi Google Drive API, trả về phản hồi lỗi xung đột dễ hiểu (`409 Conflict`). |
| **Tấn công leo quyền gán thư mục cha xuyên phòng ban (Cross-Tenant/Dept IDOR):** Kẻ tấn công gửi `parentFolderId` của phòng ban khác hoặc tổ chức khác để tạo thư mục trái phép vào cây tài liệu của nạn nhân. | Xác thực chặt chẽ quyền sở hữu của `parentFolderId`: Kiểm tra thư mục cha tồn tại, thuộc cùng `TenantId` và người dùng có quyền ghi/quản trị trên thư mục cha đó trước khi thực thi. |
| **Ký tự đặc biệt nguy hiểm trong tên thư mục:** Người dùng nhập các ký tự đặc biệt như `/`, `\`, `..`, gây lỗi đường dẫn hoặc không tương thích trên các hệ thống tệp tin. | Áp dụng bộ lọc và kiểm tra hợp lệ nghiêm ngặt: Độ dài 1-255 ký tự, cấm các ký tự đặc biệt của hệ thống tệp tin (`/`, `\`, `:`, `*`, `?`, `"`, `<`, `>`, `|`) và loại bỏ khoảng trắng thừa đầu/cuối (Trim). |

---

## 3. Domain Glossary (Thuật ngữ Nghiệp vụ)

- **Folder:** Thực thể đại diện cho thư mục tài liệu trong hệ thống Cloud-DMS (bảng `Folders`), gồm các thuộc tính: `Id` (GUID), `TenantId`, `DepartmentId`, `OwnerId`, `ParentFolderId`, `Name`, `CloudFolderId`, `AuthorizationVersion`, `CreatedAt`.
- **CloudFolderId:** Chuỗi định danh duy nhất của thư mục do Google Drive cấp phát (ví dụ: `1BxiMVs0XRA5nFMdKvBHKGo24xpVp375J`), dùng để xác định vị trí cha khi upload file hoặc tạo thư mục con trên Google Drive.
- **ParentFolderId:** Mã GUID định danh thư mục cha trong hệ thống Cloud-DMS. Nếu giá trị là `null`, thư mục được hiểu là nằm ở cấp gốc (Root level) tương ứng với vai trò của người dùng.
- **GoogleDriveStorageService:** Dịch vụ tầng Hạ tầng chịu trách nhiệm kết nối Google Drive API v3 thông qua Service Account hoặc OAuth token, cung cấp phương thức `CreateFolderAsync(folderName, parentFolderId)`.
- **Compensating Transaction (Giao dịch bồi hoàn):** Cơ chế khôi phục trạng thái bằng cách đảo ngược thao tác bên ngoài (xóa folder vật lý trên Google Drive) khi thao tác chính (ghi bản ghi vào CSDL) gặp lỗi không thể hoàn tất.
- **Folder Hierarchy (Cây thư mục phân cấp):** Quan hệ đệ quy 1-nhiều giữa `Folder` cha và các `Folder` con (`ParentFolder` - `Children`), tạo nên cấu trúc thư mục lồng nhau không giới hạn độ sâu.

---

## 4. System Boundaries & Clean Architecture Mapping

```mermaid
graph TD
    Client[Web Browser / User Portal] -->|POST /api/files/folders| Controller[FilesController - Interface Layer]
    Controller -->|Send CreateFolderCommand| Mediator[MediatR Pipeline]
    Mediator -->|Validate| Validator[CreateFolderCommandValidator - FluentValidation]
    Mediator -->|Handle| Handler[CreateFolderCommandHandler - Application Layer]
    
    Handler -->|Get Current User & Tenant| CurrentUser[ICurrentUserService]
    Handler -->|Check Parent Folder & Duplicate Name| DbContext[IApplicationDbContext - EF Core]
    Handler -->|Resolve Storage Provider| Factory[IStorageServiceFactory]
    Factory -->|Get Provider Service| Storage[GoogleDriveStorageService - Infrastructure]
    
    Handler -->|1. Create Folder on Cloud| Storage
    Storage -->|Google Drive API v3| GDrive[(Google Drive Cloud Storage)]
    GDrive -->|Return CloudFolderId| Storage
    Storage -->|Return CloudFolderId| Handler
    
    Handler -->|2. Save Folder Entity to DB| DbContext
    DbContext -->|Commit Transaction| DB[(MySQL Database)]
    
    Handler -.->|Compensate: Delete Cloud Folder if DB Fails| Storage
    Handler -->|3. Write Audit Log| DbContext
    Handler -->|Return FolderDto| Controller
```

### Phân tầng trách nhiệm kiến trúc (Clean Architecture):
1. **Interface Layer (`CleanArchCqrs.API`):**
   - Tiếp nhận HTTP Request `POST /api/files/folders`.
   - Xác thực danh tính người dùng `[Authorize]` và chính sách quyền hạn `file.upload` hoặc `file.update`.
   - Áp dụng giới hạn tần suất gọi `[EnableRateLimiting("upload")]`.
   - Chuyển tiếp command tới MediatR pipeline và định dạng HTTP status (`201 Created`, `400 Bad Request`, `409 Conflict`).
2. **Application Layer (`CleanArchCqrs.Application`):**
   - **Command & DTO:** `CreateFolderCommand` (`Name`, `ParentFolderId`, `DepartmentId`), `FolderDto`.
   - **Validator:** `CreateFolderCommandValidator` kiểm tra tính hợp lệ của tên thư mục (không rỗng, <= 255 ký tự, không chứa ký tự cấm, trim whitespace).
   - **Handler (`CreateFolderCommandHandler`):**
     - Trích xuất thông tin người dùng hiện tại (`UserId`, `TenantId`, `Role`, `DepartmentId`).
     - Kiểm tra tính tồn tại và quyền sở hữu đối với `ParentFolderId` (nếu có).
     - Kiểm tra trùng tên thư mục trong cùng cấp (`TenantId + ParentFolderId + Name`).
     - Xác định đúng `parentCloudFolderId` trên Google Drive (từ `ParentFolder.CloudFolderId`, hoặc thư mục gốc tương ứng của Tenant/Department/User).
     - Gọi `IStorageService.CreateFolderAsync` để tạo thư mục vật lý trên Google Drive.
     - Thực hiện lưu trữ bản ghi `Folder` vào CSDL trong Execution Strategy của EF Core.
     - Bắt ngoại lệ và kích hoạt bồi hoàn xóa folder Cloud nếu lưu CSDL thất bại.
     - Ghi nhận `AuditLog`.
3. **Infrastructure Layer (`CleanArchCqrs.Infrastructure`):**
   - `GoogleDriveStorageService`: Đã hiện thực `CreateFolderAsync(string folderName, string? parentFolderId = null, CancellationToken ct)`, sử dụng `_driveService.Files.Create(folderMetadata)`.
   - `IApplicationDbContext`: Đã cấu hình `DbSet<Folder> Folders` và ràng buộc Unique Index trong `FolderConfiguration.cs`.
4. **Domain Layer (`CleanArchCqrs.Domain`):**
   - Thực thể `Folder.cs`: Đã sẵn sàng các thuộc tính `Id`, `TenantId`, `DepartmentId`, `OwnerId`, `ParentFolderId`, `Name`, `CloudFolderId`, `AuthorizationVersion`.

---

## 5. Target Components & Source Files

- **API Controller:** [`FilesController.cs`](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.API/Controllers/FilesController.cs) (Bổ sung endpoint `POST /api/files/folders`)
- **Application Command & Handler:**
  - `CreateFolderCommand.cs` trong [`Features/Files/Commands/CreateFolder/`](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Application/Features/Files/Commands/)
  - `CreateFolderCommandHandler.cs`
  - `CreateFolderCommandValidator.cs`
- **DTOs:**
  - `CreateFolderRequestDto.cs` hoặc sử dụng trực tiếp Command.
  - `FolderDto.cs` trong [`Features/Files/DTOs/`](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Application/Features/Files/DTOs/) (chứa `Id`, `Name`, `ParentFolderId`, `DepartmentId`, `OwnerId`, `CloudFolderId`, `CreatedAt`)
- **Storage Infrastructure Services:**
  - [`IStorageService.cs`](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Application/Common/Interfaces/IStorageService.cs#L28-L31)
  - [`GoogleDriveStorageService.cs`](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Infrastructure/Services/Storage/GoogleDriveStorageService.cs#L158-L172)
  - [`StorageServiceFactory.cs`](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Infrastructure/Services/Storage/StorageServiceFactory.cs)
- **Domain & Database Entities:**
  - [`Folder.cs`](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Domain/Entities/Folder.cs)
  - [`FolderConfiguration.cs`](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Infrastructure/Persistence/Configurations/FolderConfiguration.cs)

---

## 6. Open Questions, Assumptions & Dispositions

| STT | Vấn đề / Câu hỏi cốt lõi (Material Question) | Phân tích & Tác động (Impact) | Quyết định đề xuất (Disposition) |
| :--- | :--- | :--- | :--- |
| **Q1** | **Xác định vị trí thư mục cha khi `ParentFolderId == null`:** Khi người dùng không truyền thư mục cha, thư mục mới sẽ nằm ở đâu trên Google Drive? | Nếu không chỉ định, thư mục có thể bị ném ra ngoài thư mục `root` của tài khoản Google Drive thay vì nằm gọn trong cây thư mục của tổ chức. | **Clarified / Approved Assumption:**<br>- Nếu người dùng là `Employee`: Tạo bên trong Thư mục cá nhân của nhân viên (`personalFolder.CloudFolderId`), hoặc thư mục phòng ban nếu chưa có thư mục cá nhân.<br>- Nếu là `DepartmentAdmin`: Tạo bên trong Thư mục phòng ban (`deptFolder.CloudFolderId`).<br>- Nếu là `TenantAdmin`: Tạo bên trong Thư mục tổ chức (`tenantFolder.CloudFolderId`). |
| **Q2** | **Xử lý trùng tên thư mục trong cùng cấp:** Khi người dùng nhập tên thư mục đã tồn tại trong cùng `ParentFolderId`? | CSDL có ràng buộc Unique Index `[TenantId, ParentFolderId, Name]`. Nếu không kiểm tra trước, lệnh DB sẽ throw `DbUpdateException` sau khi đã tạo folder trên Google Drive, gây lãng phí tài nguyên và rủi ro sinh rác. | **Clarified:** Kiểm tra trước qua `_context.Folders.AnyAsync(...)`. Nếu trùng, trả về ngay kết quả thất bại `409 Conflict`: `"Thư mục '{Name}' đã tồn tại trong thư mục hiện tại."` mà **không gọi** Google Drive API. |
| **Q3** | **Ký tự cấm trong tên thư mục:** Google Drive cho phép gần như mọi ký tự (kể cả `/`), nhưng hệ thống web và tệp tin xuất ra sẽ bị lỗi nếu có ký tự nhạy cảm. | Có thể gây lỗi khi download dạng ZIP hoặc hiển thị Breadcrumb đường dẫn thư mục. | **Clarified:** Validator từ chối các ký tự cấm: `/ \ : * ? " < > |` và giới hạn tối đa 255 ký tự. Đồng thời tự động cắt bỏ khoảng trắng ở đầu và cuối chuỗi (`Trim()`). |
| **Q4** | **Chiến lược phục hồi khi DB lưu thất bại sau khi đã tạo trên Cloud (Two-Phase Failure):** Làm gì khi Google Drive đã trả về `folder.Id` nhưng `SaveChangesAsync` bị lỗi? | Thư mục rác tồn tại vĩnh viễn trên Google Drive của tổ chức mà không có bản ghi tương ứng trong CSDL. | **Clarified:** Triển khai khối `try / catch` bọc quanh thao tác lưu CSDL. Trong khối `catch`, gọi `await storageService.DeleteFileAsync(cloudFolderId)` để xóa thư mục vừa tạo trên Google Drive trước khi ném ra lỗi hoặc trả về `Result.Failure`. |
| **Q5** | **Thư mục cha có trong CSDL nhưng bị mất `CloudFolderId` hoặc bị xóa ngoài Google Drive:** Nếu `parentFolder.CloudFolderId` rỗng thì tạo ở đâu? | Google Drive API sẽ báo lỗi 404 nếu `parentFolderId` không tồn tại, hoặc ném vào root nếu để null. | **Clarified:** Nếu `parentFolder.CloudFolderId` bị khuyết, tự động fallback về thư mục cấp trên gần nhất có `CloudFolderId` (hoặc thư mục gốc của phòng ban/Tenant) và ghi cảnh báo vào hệ thống log để bảo toàn tính hoạt động. |

---

## 7. Methodology Profile

- **Depth:** `DETAILED`
- **Rationale:** Tính năng tạo thư mục can thiệp trực tiếp vào cấu trúc cây dữ liệu, đòi hỏi cơ chế đồng bộ phân tán hai phía (Distributed Dual-Write) giữa Google Drive Cloud Storage và MySQL Database, đồng thời yêu cầu phân quyền đa người thuê (Multi-Tenancy) và cơ chế bồi hoàn nghiêm ngặt để chống thư mục rác.
- **Risk posture:** `elevated`
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Unresolved-decision owner:** Tech Lead & Security Lead (@arch-board)

---

## 8. Describe-Back Record

- **WHAT understood:** Hệ thống cung cấp tính năng cho phép người dùng tạo thư mục tài liệu mới theo cấu trúc cây phân cấp như Google Drive. Mỗi thư mục khi tạo thành công phải xuất hiện đồng thời cả trên Google Drive (thư mục vật lý) và trong CSDL (bản ghi `Folders` lưu `CloudFolderId`).
- **WHY understood:** Người dùng cần công cụ tổ chức, phân loại tài liệu khoa học theo thư mục lồng nhau; hệ thống cần duy trì sự đồng bộ hoàn hảo giữa Cloud Storage và dữ liệu quản lý nội bộ; ngăn chặn rác tài nguyên và lỗi bảo mật phân quyền chéo.
- **Definition of Done understood:** Có API tiếp nhận; có validation hợp lệ cho tên và vị trí cha; kiểm tra quyền và chống trùng lặp; gọi Google Drive API tạo folder; lưu bản ghi vào CSDL; có cơ chế bồi hoàn tự động xóa folder Google Drive nếu CSDL lỗi; ghi Audit Log đầy đủ.
- **Boundaries and exclusions understood:** Chỉ tập trung vào luồng tạo thư mục (Create Folder). Chưa bao gồm đổi tên, di chuyển kéo thả hoặc xóa đệ quy cả cây thư mục.
- **Assumptions and unknowns:** Giả định Tenant luôn được cấu hình Storage Provider hợp lệ (mặc định Google Drive trong bối cảnh yêu cầu); các câu hỏi về vị trí mặc định khi `ParentFolderId == null`, xử lý trùng tên và bồi hoàn đã được phân tích và làm rõ trong bảng Dispositions.
- **Material questions and disposition:** Tất cả 5 câu hỏi cốt lõi (Q1 - Q5) đều đã đạt trạng thái `Clarified` / `Approved Assumption`, không còn câu hỏi bị treo (blocking).
- **Consistency check:** Cấu trúc kế thừa trọn vẹn từ entity `Folder.cs`, interface `IStorageService.CreateFolderAsync` và cấu hình `FolderConfiguration.cs` đã có sẵn trong dự án. Khớp hoàn toàn với các quy chuẩn Clean Architecture và SDD Master của phân hệ `files`.

---

## 9. AI Agent Recommendation & Human Final Review

### AI Agent Recommendation
- **Status:** `PENDING HUMAN REVIEW`
- **Scope:** Feature Context Discovery cho tính năng tạo thư mục đồng bộ Google Drive (`.sdd/features/files/create-folder/CONTEXT.md`).
- **Recommendation:** Phê duyệt tài liệu CONTEXT làm tiền đề để tiến hành Pha 1 (SPEC.md) với các kịch bản kiểm thử EARS và hợp đồng API chi tiết.
- **Evidence:** 
  - Thực thể [`Folder.cs`](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Domain/Entities/Folder.cs) đã có trường `CloudFolderId`.
  - [`GoogleDriveStorageService.cs`](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Infrastructure/Services/Storage/GoogleDriveStorageService.cs#L158-L172) đã hỗ trợ sẵn `CreateFolderAsync`.
  - Phân tích chi tiết rủi ro Dual-Write và giải pháp bồi hoàn (Compensating Transaction) loại trừ rủi ro Orphan Folders.
- **Risks and assumptions:** Rủi ro mạng chập chờn khi gọi Google Drive API được xử lý bằng cơ chế bồi hoàn và validation trước khi gọi.
- **Alternatives considered:**
  - *Phương án chỉ tạo trong CSDL:* Bị loại bỏ vì không đáp ứng yêu cầu của người dùng về việc thư mục phải hiển thị trực quan cả trên Google Drive.
  - *Phương án Outbox Pattern bất đồng bộ:* Tạo trong CSDL trước rồi background worker tạo trên Google Drive sau. Bị loại bỏ vì người dùng cần nhận ngay kết quả và `CloudFolderId` tức thời (đồng bộ) để có thể upload file ngay vào thư mục vừa tạo.
- **Required human decision:** Lead Architect & PO xem xét và phê duyệt các giả định về vị trí mặc định khi `ParentFolderId == null` và chiến lược bồi hoàn hai pha.

### Human Final Review
- **Status:** `PENDING`
- **Decision:** 
- **Reviewer:** 
- **Reviewed at:** 
- **Follow-up:** 
