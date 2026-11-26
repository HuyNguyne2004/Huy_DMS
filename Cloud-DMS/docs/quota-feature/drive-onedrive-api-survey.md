# Khảo sát Google Drive API và Microsoft Graph (OneDrive) cho tính năng quota

Mục đích: trả lời Q-11 trong `sdd/plan/plan_tang_quota_tasks.md` (cơ chế thực thi quota trên Drive/OneDrive).
Phạm vi: so sánh khả năng tạo folder bằng tài khoản dịch vụ, đếm dung lượng theo folder, và giới hạn API.

**Lưu ý phương pháp:** Không gọi API thật (không có credential). Nội dung dưới đây dựa trên kiến thức về tài liệu công khai
của hai nền tảng, chưa được kiểm chứng bằng test trên tài khoản thật. Mọi con số giới hạn là ước lượng.

Ký hiệu nhãn:
- **[Đã biết]**: khẳng định từ tài liệu công khai (chưa kiểm chứng lại trong môi trường này).
- **[Đã kiểm chứng trong code]**: chỉ xác nhận code hiện có gọi API đó như thế nào (không có nghĩa là đã chạy thật).
- **[Cần test]**: phải xác nhận bằng test thật trước khi dựa vào quyết định kiến trúc (gắn với T-42).

## 1. Tạo folder bằng tài khoản dịch vụ (service account / app-only)

| Tiêu chí | Google Drive API v3 | Microsoft Graph (OneDrive / SharePoint) |
|---|---|---|
| Cách gọi | `files.create` với `mimeType = application/vnd.google-apps.folder` | `POST /drives/{drive-id}/items/{parent-id}/children` với body `{ "name": ..., "folder": {} }` |
| Danh tính app-only | Service account (JSON key), cấp quyền cho từng file/folder hoặc Shared Drive | Azure AD app registration, client credentials (app-only token) |
| Vùng lưu | **My Drive của service account**: không hiển thị cho người dùng, thường không có quota dùng được (lỗi `storageQuotaExceeded` khi upload) **[Đã biết]**. **Shared Drive** (yêu cầu Google Workspace) là mô hình khuyến nghị. | Drive của tenant/site (OneDrive for Business, SharePoint). Cần `driveId` hợp lệ. |
| Cấp quyền | Chia sẻ folder/Shared Drive cho email service account; hoặc Domain-Wide Delegation (DWD) để thay mặt user trong Workspace **[Đã biết]** | Quyền application: `Files.ReadWrite.All` (cần admin consent) hoặc `Sites.Selected` để giới hạn theo site **[Đã biết]** |
| Tham số bắt buộc khi làm việc với Shared Drive | `supportsAllDrives=true` (và `includeItemsFromAllDrives=true` khi list) **[Đã biết]** | Không cần tham số riêng; dùng đúng `driveId` |
| Tạo folder trùng tên | Drive cho phép nhiều item trùng tên; ứng dụng phải tự kiểm tra bằng `files.list` với `q` | Có `@microsoft.graph.conflictBehavior` (`fail`/`rename`/`replace`) **[Đã biết]** |
| Khả năng Domain/Tenant | DWD cần Google Workspace admin | Cần Azure AD admin consent |

**Đã kiểm chứng trong code [Đã kiểm chứng trong code]:**
- `src/CleanArchCqrs.Infrastructure/Services/Storage/GoogleDriveStorageService.cs` dùng `DriveService.Scope.Drive`, tạo folder bằng `Files.Create` với MIME folder (khoảng dòng 161–165).
- `src/CleanArchCqrs.Infrastructure/Services/Storage/OneDriveStorageService.cs` dùng `GraphServiceClient` với hai nhánh: refresh token (delegated) và client secret (daemon). Tạo folder qua `Drives[driveId].Items[...].Children` (khoảng dòng 348).

**Cần test [Cần test]:** hành vi quota của service account My Drive so với Shared Drive; có cần DWD cho dự án hay không.

## 2. Đếm dung lượng theo folder

| Tiêu chí | Google Drive API v3 | Microsoft Graph (OneDrive) |
|---|---|---|
| API đếm tổng theo folder con | **Không có** lệnh native. Phải `files.list` đệ quy với `q = "'{folderId}' in parents and trashed = false"`, phân trang, cộng `size` **[Đã biết]** | Resource `driveItem` của folder có trường `size`. Theo hiểu biết, với OneDrive/SharePoint `size` của folder có thể đã là **tổng đệ quy** của nội dung. |
| Trường `size` | Chỉ có trên file binary. Folder không có `size`. File Google Docs/Sheets/Slides (native) **không có `size`** — phải xử lý riêng **[Đã biết]** | Có trên mọi `driveItem`, kể cả folder **[Đã biết]** |
| Quota toàn tài khoản | `about.get` với `fields = storageQuota` trả `limit`, `usage`, `usageInDrive`, `usageInDriveTrash`. Service account có thể trả limit = 0 **[Đã biết]** | Resource `drive` có `quota` (`total`, `used`, `remaining`, `deleted`, `state`) **[Đã biết]** |
| Cần chú ý | Shortcut (`application/vnd.google-apps.shortcut`) không tính dung lượng và có thể gây đếm trùng nếu đi theo đường dẫn **[Đã biết]** | Item có thể đang ở trạng thái đồng bộ/chưa hoàn tất; `size` có thể lệch tạm thời **[Cần test]** |
| Độ chính xác / trễ | Có thể lệch do eventual consistency và do file native không có size **[Đã biết]** | Trễ cập nhật size sau khi upload/xóa **[Cần test]** |

**Đã kiểm chứng trong code [Đã kiểm chứng trong code]:**
- `GoogleDriveStorageService.GetProviderQuotaAsync` gọi `About.Get()` với `Fields = "storageQuota"`. Code có fallback 15 GB khi limit = 0 (giả định của code, chưa xác nhận lại).
- `OneDriveStorageService.GetProviderQuotaAsync` đọc `drive.Quota` (total/used/remaining), fallback 1 TB.
- Cả hai đều là dung lượng **toàn provider/tài khoản**, không phải theo folder. Chưa có code nào đếm theo folder.

**Kết luận so với giả định trong brief:** Brief giả định cả hai API đều phải cộng đệ quy. Điều này đúng với Drive
**[Đã biết]**. Với Graph, giả định này **chưa chắc đúng** vì `size` của folder có thể đã là tổng đệ quy **[Cần test]**.
Nếu đúng, phương án Graph rẻ hơn đáng kể, nhưng vẫn cần xác nhận sai lệch và độ trễ.

## 3. Giới hạn API (rate limit)

| Tiêu chí | Google Drive API v3 | Microsoft Graph |
|---|---|---|
| Đơn vị giới hạn | Theo project (queries/100 giây/user và queries/phút/project) **[Đã biết, con số cần xác nhận]** | Theo app và theo tenant/mailbox (throttling theo tài nguyên) **[Đã biết]** |
| Phản hồi khi vượt | HTTP 403 (`userRateLimitExceeded`, `rateLimitExceeded`) hoặc 429 **[Đã biết]** | HTTP 429 kèm header `Retry-After` **[Đã biết]** |
| Ảnh hưởng tới đếm đệ quy | Đếm đệ quy nhiều folder sẽ tốn nhiều query, dễ chạm giới hạn; cần phân trang và backoff | Nếu dùng `size` của folder thì gần như 1 request/folder; nếu đệ quy thì tốn tương tự Drive |
| Số liệu cụ thể cho tài khoản dự án | **Không có.** Cần xác nhận trong Google Cloud Console và tài khoản thật | **Không có.** Cần xác nhận với tenant thật |

Ghi chú: các con số giới hạn ở đây là ước lượng từ tài liệu công khai và không được dùng làm ngưỡng thiết kế.
Phải xác nhận lại với tài khoản thật trước khi lên production (việc này thuộc Phase 9, T-42).

## 4. Tóm tắt so sánh

| Câu hỏi | Google Drive | Microsoft Graph |
|---|---|---|
| Tạo folder bằng app-only | Khả thi, nên dùng Shared Drive | Khả thi, cần admin consent |
| Lấy dung lượng folder một lệnh | Không | Có khả năng (cần test) |
| Lấy dung lượng toàn tài khoản | Có (`about.get`) | Có (`drive.quota`) |
| Rủi ro lớn nhất | My Drive của service account không dùng được quota; file native không có size | Hành vi `size` của folder chưa kiểm chứng; throttling theo tenant |
| Hướng đề xuất (chưa quyết định) | Ứng dụng tự đếm đệ quy, cache kết quả | Thử đọc `size` folder trước, đối chiếu với đếm đệ quy |

## 5. Phân loại: đã biết vs cần xác nhận

**Đã biết từ tài liệu công khai (chưa test lại):**
- Drive: `files.create` tạo folder; không có size cho folder; file native không có size; cần `supportsAllDrives` cho Shared Drive; DWD cần Workspace.
- Graph: endpoint `children` tạo folder; app-only cần admin consent; `drive.quota` tồn tại; 429 + `Retry-After`.
- Cả hai đều có throttling; không có số liệu cụ thể cho dự án.

**Đã kiểm chứng trong code (chỉ đọc code, không gọi API):**
- Hai adapter tồn tại và dùng các API nêu trên; dung lượng hiện chỉ lấy ở mức provider.

**Cần xác nhận bằng test thật (T-42):**
- Hành vi quota của service account My Drive so với Shared Drive.
- Giá trị `size` của folder driveItem trên OneDrive/SharePoint có phải tổng đệ quy không, và độ trễ cập nhật.
- Số liệu rate limit thực tế cho tài khoản và tenant của dự án.
- Xử lý file Google Docs native (không có size) trong bài toán tính quota.

Không khẳng định mục nào ở phần "cần xác nhận" là đã kiểm chứng.
