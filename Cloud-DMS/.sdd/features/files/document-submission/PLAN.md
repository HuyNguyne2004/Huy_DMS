# SDD Phase 2: Architecture Planning — Document Submission with Metadata (PLAN.md)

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

## 1. Architecture Profile Reference & Bindings

- **Backend Runtime & Framework:** .NET 8.0, C# 12, ASP.NET Core Web API
- **Persistence:** Entity Framework Core 8.0, Pomelo MySQL Provider
- **Design Pattern:** Clean Architecture, CQRS (MediatR In-Process Composition), Compensating Transaction Pattern, Outbox Pattern, Result Pattern
- **Frontend Workspace:** React 19, TypeScript 5.7, Vite 8.3, Tailwind CSS v4, Lucide React, Axios, Motion (`Cloud-DMS-FE/`)
- **Solution & Assemblies:**
  - `Cloud-DMS/dotnet-clean-architecture-cqrs-starter.sln`
  - `src/CleanArchCqrs.Domain/` (Enterprise Entities & Value Objects: `FileMetadata`, `FileEntry`, `DocumentOutboxMessage`)
  - `src/CleanArchCqrs.Application/` (CQRS Commands, Handlers, FluentValidation, MediatR Composition)
  - `src/CleanArchCqrs.Infrastructure/` (EF Core Migrations, DB Configurations, MinIO/S3 Storage Adapters, Background Workers)
  - `src/CleanArchCqrs.API/` (Controllers, Multipart/Form-Data Handling, Route Policies)
  - `Cloud-DMS-FE/src/` (Views, Modals, API Clients, Type Definitions, Component Hierarchy)
- **Gate Status:** `PASSED` (Toàn bộ binding về HTTP, Persistence, Validation, Storage Adapters, Frontend Tools và Test harness đã được xác thực trong Architecture Profile).

---

## 2. Architectural Approach

Kế hoạch kiến trúc được xây dựng bám sát chỉ đạo của Human Project Owner theo nguyên tắc **KISS (Keep It Simple, Stupid)**, **DRY (Don't Repeat Yourself)**, **Zero-Waste Storage** và **Clean Architecture**:

### 2.1. Atomic Single-Action Submission qua MediatR In-Process Composition
- **Một bước duy nhất (Single Endpoint):** Cung cấp API `POST /api/documents/upload-with-metadata` tiếp nhận `multipart/form-data` chứa tệp nhị phân và đầy đủ siêu dữ liệu ngữ nghĩa.
- **Tái sử dụng 100% hạ tầng tải tệp hiện có:**
  - Handler `UploadDocumentWithMetadataCommandHandler` trong `Features/DocumentSubmission` không viết lại bất kỳ logic tải tệp, quét virus hay trừ Quota nào.
  - Handler đóng vai trò **Orchestrator** gọi lệnh nội bộ qua MediatR:
    $$\text{_mediator.Send}(\text{new UploadFileCommand} \{ \text{FileStream} = \text{stream}, \text{Drive} = \text{DriveKind.Personal}, \dots \})$$
  - Luồng tệp tự động đi xuyên qua máy quét mã độc ClamAV (`IVirusScannerService`), tính mã băm SHA-256, đẩy lên MinIO/S3 (`IStorageServiceFactory`), và khấu trừ Quota cá nhân (`UploadQuota.TryAcquireAsync`).

### 2.2. Compensating Transaction (Giao Dịch Bồi Hoàn Tuyệt Đối 0% File Rác)
- **Rủi ro:** Khi tệp đã đẩy thành công lên Cloud Storage nhưng bước ghi thông tin `FileMetadata` hoặc CSDL bị gián đoạn/mất kết nối, tệp vật lý sẽ trở thành tệp mồ côi (orphan file) chiếm dụng Quota của người dùng.
- **Giải pháp bồi hoàn:** Toàn bộ khối ghi `FileMetadata` được bao bọc trong khối `try-catch`. Nếu có lỗi xảy ra, Handler lập tức kích hoạt lệnh hủy bồi hoàn:
  $$\text{_mediator.Send}(\text{new PermanentDeleteFileCommand}(fileEntryDto.Id, \text{idempotencyKey}))$$
  Lệnh này xóa ngay lập tức tệp vừa tải trên Cloud Storage và hoàn trả 100% Quota đã trừ.

### 2.3. Tự Động Trích Xuất Tác Giả & Bảo Mật Mặc Định Riêng Tư (Private by Default)
- **Tác giả (Author):** Không nhận từ form input nhằm tránh mạo danh. Hệ thống trích xuất trực tiếp từ Claims của JWT Token qua `ICurrentUserService` (`FullName` hoặc `Email`).
- **Phân quyền mặc định:** Tệp nộp được lưu trữ vào Personal Drive (`DriveKind.Personal`) với trạng thái Riêng tư (`IsPrivate = true`), chỉ chủ sở hữu và TenantAdmin mới có quyền truy cập.

### 2.4. Chỉnh Sửa Tệp & Thay Thế Vật Lý (Zero-Version Waste)
- **Thay thế File mới (`PUT /api/documents/{id}/replace-file`):**
  - Tải file mới lên S3 và kiểm tra mã độc.
  - Cập nhật thông tin vật lý mới (`StorageKey`, `SizeBytes`, `Hash`, `ContentType`) vào `FileEntry`.
  - **Xóa vĩnh viễn tệp cũ ngay lập tức trên Cloud S3** để giải phóng Quota (không lưu phiên bản cũ theo yêu cầu người dùng).
  - Bù trừ dung lượng Quota: $\Delta\text{Quota} = \text{NewSizeBytes} - \text{OldSizeBytes}$.
  - **Giữ nguyên 100% dữ liệu mô tả** trong `FileMetadata` (Tiêu đề, Tác giả, Ngày phát hành, Tóm tắt, Từ khóa).
  - **Chống rò rỉ S3 khi mất mạng (Outbox Fallback):** Nếu lệnh xóa tệp cũ trên S3 gặp sự cố, hệ thống ghi bản ghi vào `DocumentOutboxMessage` với sự kiện `FileReplacedS3Cleanup` để tiến trình `DocumentReconciliationWorker` quét và xóa bù.
- **Chỉnh sửa Siêu dữ liệu (`PUT /api/documents/{id}/metadata`):**
  - Cập nhật thông tin mô tả trong bảng `FileMetadata`.
  - **Giữ nguyên 100% tệp vật lý trên S3**, không ảnh hưởng Quota, không đổi mã băm SHA-256.

### 2.5. Uploader-Driven Retention & Vòng Đời Xóa Vĩnh Viễn
- **Người tải lên tự quyết định thời hạn:** Người dùng chủ động chọn `RetentionDays` khi nộp (ví dụ: 30, 90, 180, 365... ngày; mặc định 30 ngày nếu bỏ trống).
- **Cảnh báo trước 7 ngày & Hard Purge:**
  - `FileRetentionMonitoringWorker` quét các tài liệu có `ExpiresAt <= UtcNow + 7 ngày` để gửi thông báo nhắc sao lưu In-App cho chủ sở hữu.
  - Khi chạm mốc `ExpiresAt <= UtcNow`, worker tự động thực hiện **xóa vĩnh viễn (Permanent Purge)** trên Cloud Storage và CSDL, hoàn Quota 100% ngay lập tức.
- **Gia hạn lưu trữ (`POST /api/files/{id}/extend-retention`):**
  - Chủ sở hữu được phép cộng thêm số ngày lưu trữ (`additionalDays`), cập nhật lại `ExpiresAt` và reset cờ cảnh báo.

---

### 2.6. Thiết Kế Kiến Trúc Frontend & Trải Nghiệm Người Dùng (Frontend Architecture & UX)

Để người dùng có trải nghiệm nộp và quản lý tài liệu mượt mà, trực quan chuẩn Google Drive / DSpace, tầng Frontend trong `Cloud-DMS-FE` được thiết kế đồng bộ với các module sau:

```mermaid
graph TD
    subgraph DriveView_Container [DriveView.tsx - Giao diện chính Drive]
        BTN_SUBMIT["Nút: Nộp tài liệu mới\n(Upload with Metadata)"]
        FILE_LIST["Danh sách tệp tin (File Table / Grid)"]
    end

    subgraph Modals_Layer [Thành phần Modal & Drawer]
        M_SUBMIT["DocumentSubmissionModal.tsx\n- Kéo thả tệp tin\n- Nhập Title, Year, Month, Day\n- Author Auto-Badge\n- Keywords, Abstract, Description\n- Dropdown RetentionDays\n- Progress & ClamAV Status"]
        M_DETAILS["DocumentDetailsModal.tsx\n- Xem đầy đủ metadata & file info\n- Tab Thông tin tệp & Siêu dữ liệu"]
        M_REPLACE["ReplaceDocumentFileModal.tsx\n- Chọn file mới thay thế\n- Cảnh báo xóa vĩnh viễn file cũ\n- Bảo toàn 100% metadata"]
        M_EDIT_META["EditDocumentMetadataModal.tsx\n- Sửa Title, Abstract, Keywords...\n- Giữ nguyên file vật lý"]
        M_EXTEND["ExtendRetentionModal.tsx\n- Chọn thêm số ngày gia hạn\n- Xem ngày hết hạn mới dự kiến"]
    end

    subgraph Shared_Layer [SharedFilesView.tsx - Tệp được chia sẻ]
        M_PREVIEW["MetadataPreviewDrawer.tsx\n- Xem bản tóm tắt (Abstract)\n- Xem từ khóa & tác giả trước khi tải"]
    end

    subgraph API_Client_Layer [API Service & Types]
        API_DOC["src/features/user/api/documentApi.ts\n(Axios Calls với Token Interceptor)"]
        TYPES_DOC["src/features/user/types/document.types.ts"]
    end

    BTN_SUBMIT -->|Mở modal| M_SUBMIT
    FILE_LIST -->|Click Context Menu| M_DETAILS
    M_DETAILS -->|Bấm Thay thế file| M_REPLACE
    M_DETAILS -->|Bấm Sửa metadata| M_EDIT_META
    M_DETAILS -->|Bấm Gia hạn| M_EXTEND
    
    M_SUBMIT --> API_DOC
    M_REPLACE --> API_DOC
    M_EDIT_META --> API_DOC
    M_EXTEND --> API_DOC
    M_DETAILS --> API_DOC
    Shared_Layer --> API_DOC
    API_DOC --> TYPES_DOC
```

#### 2.6.1. Modal Nộp Tài Liệu 1 Bước (`DocumentSubmissionModal.tsx`)
- **Điểm kích hoạt:** Nút bấm **"Nộp tài liệu"** (Document Submission) với icon văn bản nổi bật trên thanh công cụ `DriveView.tsx`.
- **Cấu trúc Form 2 cột trực quan:**
  - **Cột trái (File Ingestion):**
    - Vùng kéo thả tệp tin (Drag & Drop Zone), hỗ trợ chọn tệp từ máy tính.
    - Hiển thị thông tin tệp đã chọn: Tên file, dung lượng (format KB/MB), loại định dạng.
    - Thanh tiến trình tải lên (Progress Bar) kèm chỉ báo quét an toàn ClamAV ("Đang kiểm tra an toàn...").
  - **Cột phải (Metadata Specification):**
    - **Tiêu đề tài liệu (`Title`)\*:** Ô nhập liệu bắt buộc (tối đa 255 ký tự).
    - **Tiêu đề phụ (`OtherTitle`):** Ô nhập liệu tùy chọn.
    - **Ngày phát hành:** Nhóm 3 ô: Năm (`IssueYear`)\* bắt buộc, Tháng (`IssueMonth`: 1-12), Ngày (`IssueDay`: 1-31).
    - **Tác giả (`Author`):** Badge read-only tự động điền tên người dùng hiện tại kèm tooltip: *"Tác giả được trích xuất tự động từ tài khoản của bạn"*.
    - **Từ khóa (`Keywords`):** Nhập từ khóa phân cách bằng dấu phẩy, hiển thị thẻ Tag sinh động.
    - **Tóm tắt nội dung (`Abstract`):** Khung nhập văn bản đa dòng (đếm ký tự, tối đa 4000 ký tự).
    - **Mô tả bổ sung (`Description`):** Khung nhập ghi chú thêm.
    - **Thời hạn lưu trữ (`RetentionDays`):** Dropdown lựa chọn nhanh: *30 ngày (Mặc định)*, *90 ngày (1 Quý)*, *180 ngày (Nửa năm)*, *365 ngày (1 Năm)*, *3 Năm*, hoặc *Tự nhập số ngày*.
- **Cơ chế bồi hoàn hiển thị:** Nếu upload gặp sự cố, hiển thị Toast cảnh báo chi tiết, tự động reset trạng thái để người dùng thử lại mà không bị trừ Quota.

#### 2.6.2. Modal / Drawer Chi Tiết Tài Liệu (`DocumentDetailsModal.tsx`)
- Mở khi người dùng click vào tài liệu hoặc chọn "Chi tiết siêu dữ liệu" trên Menu thao tác.
- Giao diện chia 2 Tab:
  - **Tab 1: Siêu dữ liệu mô tả (Metadata):** Tiêu đề, Tiêu đề phụ, Tác giả, Ngày phát hành, Từ khóa, Bản tóm tắt nội dung (`Abstract`), Ghi chú mô tả.
  - **Tab 2: Thông số kỹ thuật (File Specs):** Dung lượng file, định dạng Content-Type, mã băm SHA-256 (kèm nút Copy), ngày tạo, ngày hết hạn lưu trữ (`ExpiresAt`), số ngày còn lại (kèm màu cảnh báo: Xanh > 7 ngày, Vàng <= 7 ngày, Đỏ sắp hết hạn).
- **Thanh tác vụ tích hợp:**
  - Nút **"Thay thế tệp mới"** (Replace File).
  - Nút **"Sửa siêu dữ liệu"** (Edit Metadata).
  - Nút **"Gia hạn lưu trữ"** (Extend Retention).
  - Nút **"Tải về"** (Download).

#### 2.6.3. Modal Thay Thế Tệp Mới (`ReplaceDocumentFileModal.tsx`)
- Cho phép chọn tệp mới từ máy tính để ghi đè lên tài liệu hiện tại.
- Hiển thị hộp thông báo màu hổ phách (Amber Warning):
  > *"Chú ý: Tệp tin cũ trên Cloud Storage sẽ bị xóa vĩnh viễn ngay lập tức để tiết kiệm Quota. Toàn bộ thông tin mô tả (Tiêu đề, Tác giả, Ngày phát hành, Tóm tắt...) của tài liệu vẫn được giữ nguyên 100%."*
- Bấm "Xác nhận thay thế" -> gọi API `PUT /api/documents/{id}/replace-file`.

#### 2.6.4. Modal Chỉnh Sửa Siêu Dữ Liệu (`EditDocumentMetadataModal.tsx`)
- Form cho phép cập nhật lại Tiêu đề, Năm phát hành, Từ khóa, Tóm tắt, Mô tả.
- Có nhãn ghi chú: *"Thao tác này chỉ cập nhật thông tin mô tả, không làm thay đổi tệp vật lý trên Cloud Storage và không thay đổi hạn mức Quota."*
- Bấm "Lưu thay đổi" -> gọi API `PUT /api/documents/{id}/metadata`.

#### 2.6.5. Modal Gia Hạn Thời Gian Lưu Trữ (`ExtendRetentionModal.tsx`)
- Cung cấp các nút bấm nhanh: `+30 ngày`, `+90 ngày`, `+180 ngày`, `+365 ngày`, hoặc tự nhập số ngày.
- Tự động hiển thị mốc thời gian hết hạn mới dự kiến ngay khi người dùng chọn.
- Bấm "Xác nhận gia hạn" -> gọi API `POST /api/files/{id}/extend-retention`.

#### 2.6.6. Tích Hợp Luồng Chia Sẻ (`SharedFilesView.tsx`)
- Bổ sung nút "Xem tóm tắt tài liệu" trên danh sách tệp được chia sẻ.
- Người nhận có thể đọc bản tóm tắt (`Abstract`), Tác giả và Từ khóa trước khi quyết định bấm tải tệp về máy tính.

---

## 3. REQ-to-Component Mapping (Full-Stack Backend & Frontend)

| Mã Requirement | Nội dung yêu cầu nghiệp vụ | Layer kiến trúc | Backend Component / File | Frontend Component / View | Checkpoint |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **REQ-001, 002, 003** | Xác thực JWT, tự động trích xuất Tác giả | Application / UI | `UploadDocumentWithMetadataCommandHandler.cs` | `DocumentSubmissionModal.tsx` *(Readonly Author Badge)* | Identity claim check |
| **REQ-004, 005** | Nộp tài liệu 1 bước, form metadata | Application / UI | `UploadDocumentWithMetadataCommand.cs`<br/>`DocumentsController.cs` | `DocumentSubmissionModal.tsx`<br/>`documentApi.ts` (`uploadWithMetadata`) | Form validation & Progress bar |
| **REQ-006, 007, 008** | ClamAV fail-closed, Quota, Personal Drive | Application / Infra | `UploadFileCommandHandler.cs`<br/>`UploadQuota.cs` | `DocumentSubmissionModal.tsx` *(Virus & Quota error toast)* | Virus & Quota check |
| **REQ-009, 010** | Compensating transaction bồi hoàn | Application / UI | `UploadDocumentWithMetadataCommandHandler.cs`<br/>`PermanentDeleteFileCommandHandler.cs` | `DocumentSubmissionModal.tsx` *(Error rollback banner)* | Rollback verification |
| **REQ-011, 012** | Private by default, chia sẻ kèm metadata | Domain / UI | `FileMetadata.cs`<br/>`SharedFileItemDto.cs` | `DocumentDetailsModal.tsx`<br/>`SharedFilesView.tsx` *(Metadata drawer)* | Metadata projection |
| **REQ-013** | Thay thế File mới, xóa sạch S3 cũ, giữ metadata | Application / UI | `ReplaceDocumentFileCommandHandler.cs`<br/>`DocumentsController.cs` | `ReplaceDocumentFileModal.tsx`<br/>`documentApi.ts` (`replaceFile`) | Old file purge warning |
| **REQ-014** | Sửa siêu dữ liệu giữ nguyên file vật lý | Application / UI | `UpdateDocumentMetadataCommandHandler.cs`<br/>`DocumentsController.cs` | `EditDocumentMetadataModal.tsx`<br/>`documentApi.ts` (`updateMetadata`) | Physical file untouched |
| **REQ-015, 016** | Cảnh báo trước 7 ngày, Hard Purge khi quá hạn | Infrastructure / UI | `FileRetentionMonitoringWorker.cs`<br/>`AppDbContext.cs` | `NotificationDrawer.tsx`<br/>`StorageView.tsx` *(Expiring badges)* | Expiry alerts |
| **REQ-017, 018** | Gia hạn thời hạn lưu trữ tài liệu | Application / UI | `ExtendDocumentRetentionCommandHandler.cs`<br/>`DocumentsController.cs` | `ExtendRetentionModal.tsx`<br/>`documentApi.ts` (`extendRetention`) | Date recalculation |

---

## 4. Frontend Component Hierarchy & State Flow

```mermaid
graph TD
    UserPortal[UserPortal.tsx] --> DriveView[DriveView.tsx]
    UserPortal --> SharedFilesView[SharedFilesView.tsx]

    DriveView --> Toolbar[Drive Toolbar: Nút 'Nộp tài liệu' & 'Tải lên']
    DriveView --> FileGrid[File Table / Grid View]
    
    Toolbar -->|Bấm Nộp tài liệu| SubModal[DocumentSubmissionModal.tsx]
    FileGrid -->|Bấm chi tiết| DetailsModal[DocumentDetailsModal.tsx]
    
    DetailsModal --> ReplaceModal[ReplaceDocumentFileModal.tsx]
    DetailsModal --> EditMetaModal[EditDocumentMetadataModal.tsx]
    DetailsModal --> ExtendModal[ExtendRetentionModal.tsx]

    SharedFilesView --> SharedDrawer[SharedMetadataDrawer.tsx]

    SubModal -.->|call| DocApi[documentApi.ts]
    ReplaceModal -.->|call| DocApi
    EditMetaModal -.->|call| DocApi
    ExtendModal -.->|call| DocApi
    DetailsModal -.->|call| DocApi
    SharedDrawer -.->|call| DocApi

    DocApi -.-> Axios[(Axios HTTP Client -> Backend API)]
```

---

## 5. Thiết Kế Cơ Sở Dữ Liệu & API Contracts

*(Toàn bộ schema thực thể `FileMetadata`, `FileEntry`, `FileMetadataConfiguration`, và các CQRS Contracts đã được phê duyệt và hoàn thành triển khai trong Backend C#).*

---

## 6. Frontend Type Definitions & API Client Interface

### 6.1. Type Definitions (`Cloud-DMS-FE/src/features/user/types/document.types.ts`)
```typescript
export interface DocumentMetadata {
  id: string;
  fileEntryId: string;
  author: string;
  title: string;
  otherTitle?: string | null;
  issueYear: number;
  issueMonth?: number | null;
  issueDay?: number | null;
  keywords?: string | null;
  abstract?: string | null;
  description?: string | null;
  createdAt: string;
  updatedAt?: string | null;
}

export interface DocumentSubmissionPayload {
  file: File;
  title: string;
  otherTitle?: string;
  issueYear: number;
  issueMonth?: number;
  issueDay?: number;
  keywords?: string;
  abstract?: string;
  description?: string;
  retentionDays?: number;
  folderId?: string;
}

export interface DocumentSubmissionResult {
  documentId: string;
  fileEntryId: string;
  title: string;
  author: string;
  sizeBytes: number;
  contentType: string;
  createdAt: string;
  expiresAt: string;
  retentionDays: number;
}

export interface DocumentDetails {
  fileId: string;
  name: string;
  sizeBytes: number;
  contentType: string;
  hash?: string | null;
  createdAt: string;
  expiresAt?: string | null;
  ownerId: string;
  ownerName?: string | null;
  metadataId?: string | null;
  author?: string | null;
  title?: string | null;
  otherTitle?: string | null;
  issueYear?: number | null;
  issueMonth?: number | null;
  issueDay?: number | null;
  keywords?: string | null;
  abstract?: string | null;
  description?: string | null;
}

export interface UpdateMetadataPayload {
  title: string;
  otherTitle?: string;
  issueYear: number;
  issueMonth?: number;
  issueDay?: number;
  keywords?: string;
  abstract?: string;
  description?: string;
}
```

### 6.2. API Client Functions (`Cloud-DMS-FE/src/features/user/api/documentApi.ts`)
```typescript
import { api } from '../../../api/apiClient';
import {
  DocumentDetails,
  DocumentSubmissionPayload,
  DocumentSubmissionResult,
  UpdateMetadataPayload,
} from '../types/document.types';

export const documentApi = {
  // Nộp tài liệu 1 bước kèm metadata
  uploadWithMetadata: async (payload: DocumentSubmissionPayload): Promise<DocumentSubmissionResult> => {
    const formData = new FormData();
    formData.append('file', payload.file);
    formData.append('title', payload.title);
    if (payload.otherTitle) formData.append('otherTitle', payload.otherTitle);
    formData.append('issueYear', payload.issueYear.toString());
    if (payload.issueMonth) formData.append('issueMonth', payload.issueMonth.toString());
    if (payload.issueDay) formData.append('issueDay', payload.issueDay.toString());
    if (payload.keywords) formData.append('keywords', payload.keywords);
    if (payload.abstract) formData.append('abstract', payload.abstract);
    if (payload.description) formData.append('description', payload.description);
    if (payload.retentionDays) formData.append('retentionDays', payload.retentionDays.toString());
    if (payload.folderId) formData.append('folderId', payload.folderId);

    const response = await api.post('/documents/upload-with-metadata', formData, {
      headers: { 'Content-Type': 'multipart/form-data' },
    });
    return response.data.value;
  },

  // Lấy chi tiết tài liệu kèm siêu dữ liệu
  getDetails: async (fileId: string): Promise<DocumentDetails> => {
    const response = await api.get(`/documents/${fileId}`);
    return response.data.value;
  },

  // Thay thế tệp mới (xóa S3 cũ, giữ metadata)
  replaceFile: async (fileId: string, newFile: File): Promise<any> => {
    const formData = new FormData();
    formData.append('newFile', newFile);

    const response = await api.put(`/documents/${fileId}/replace-file`, formData, {
      headers: { 'Content-Type': 'multipart/form-data' },
    });
    return response.data.value;
  },

  // Chỉnh sửa siêu dữ liệu mô tả
  updateMetadata: async (fileId: string, payload: UpdateMetadataPayload): Promise<void> => {
    await api.put(`/documents/${fileId}/metadata`, payload);
  },

  // Gia hạn thời gian lưu trữ
  extendRetention: async (fileId: string, additionalDays: number): Promise<string> => {
    const response = await api.post(`/files/${fileId}/extend-retention`, { additionalDays });
    return response.data.value;
  },
};
```

---

## 7. Performance & Security Assessment (Frontend & API)

| Rule / Tiêu chuẩn | Thành phần Frontend | Rủi ro tiềm tàng | Giải pháp kiến trúc phòng ngừa |
| :--- | :--- | :--- | :--- |
| **XSS Prevention** | `DocumentSubmissionModal.tsx`<br/>`DocumentDetailsModal.tsx` | Người dùng nhập chuỗi chứa mã độc HTML/JavaScript vào `Title` hoặc `Abstract`. | React JSX tự động escape ký tự HTML khi render. Tuyệt đối không dùng `dangerouslySetInnerHTML`. |
| **Large File OOM** | Drag & Drop Zone | Người dùng chọn file quá lớn (> 100MB) gây đơ trình duyệt. | Client-side validation: Chặn ngay lập tức nếu `file.size > 100 * 1024 * 1024` trước khi gửi lên API. |
| **Idempotency** | Nút bấm "Nộp tài liệu" | Người dùng click đúp (Double-Click) làm gửi trùng lặp 2 request upload. | Disable nút nộp ngay khi bắt đầu upload (`isSubmitting = true`) kèm icon spinner loading. |
| **JWT Token Sync** | Axios Interceptors | Token hết hạn khi đang tải file. | Sử dụng Axios Interceptor tự động refresh token hoặc chuyển hướng về trang đăng nhập với thông báo rõ ràng. |

---

## 8. Consistency Map & Verification Commands

| Hạng mục | Thành phần Kế hoạch | Task Dự kiến | Exact Verification Command | Checkpoint |
| :--- | :--- | :--- | :--- | :--- |
| **Backend Core** | C# CQRS Commands, Handlers, Controllers | T001 -> T010 | `dotnet test tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj` | Passed (12/12) |
| **Frontend Types & API** | `document.types.ts`, `documentApi.ts` | T011 | `cd Cloud-DMS-FE && npm run lint` | TypeScript build check |
| **Frontend Modals** | `DocumentSubmissionModal.tsx`, `DocumentDetailsModal.tsx` | T012, T013 | `cd Cloud-DMS-FE && npm run build` | Vite build verification |
| **Frontend Management** | `ReplaceDocumentFileModal.tsx`, `ExtendRetentionModal.tsx` | T014, T015 | `cd Cloud-DMS-FE && npm run build` | Vite build verification |
| **Drive Integration** | Tích hợp nút vào `DriveView.tsx` & `SharedFilesView.tsx` | T016 | `cd Cloud-DMS-FE && npm run build` | End-to-end UI check |

---

## 9. Dependencies & Implementation Order (Full-Stack)

1. **Pha 1 -> 5 (Backend C# Core):** ĐÃ HOÀN THÀNH 100% (T001 -> T010).
2. **Pha 6 (Frontend Types & API Client):**
   - Tạo `src/features/user/types/document.types.ts`.
   - Tạo `src/features/user/api/documentApi.ts`.
3. **Pha 7 (Frontend Submission & Details Components):**
   - Tạo component `DocumentSubmissionModal.tsx`.
   - Tạo component `DocumentDetailsModal.tsx`.
4. **Pha 8 (Frontend File Management Modals):**
   - Tạo component `ReplaceDocumentFileModal.tsx`.
   - Tạo component `EditDocumentMetadataModal.tsx`.
   - Tạo component `ExtendRetentionModal.tsx`.
5. **Pha 9 (Frontend Integration & UI Verification):**
   - Gắn nút "Nộp tài liệu" vào thanh công cụ `DriveView.tsx`.
   - Gắn menu "Xem siêu dữ liệu" vào Context Menu của file trong `DriveView.tsx`.
   - Bổ sung xem tóm tắt siêu dữ liệu trong `SharedFilesView.tsx`.
   - Chạy `npm run lint` và `npm run build` xác nhận không có lỗi biên dịch.

---

## 10. AI Recommendation & Human Final Review

### AI Agent Recommendation
- **Status:** `APPROVED`
- **Assessment:** Kế hoạch kiến trúc (PLAN.md) phiên bản 1.3.0 đã bổ sung toàn diện thiết kế kiến trúc Frontend (React 19, TypeScript, Tailwind CSS v4, Lucide React), bảo đảm:
  1. Quy trình nộp tài liệu 1 bước trên giao diện đẹp mắt, trực quan, hỗ trợ kéo thả tệp và nhập siêu dữ liệu tinh gọn.
  2. Tác giả tự động hiển thị dạng badge readonly từ JWT Token tài khoản đăng nhập.
  3. Cung cấp đầy đủ các modal chức năng: Chi tiết tài liệu, Thay thế file (cảnh báo xóa S3 cũ), Sửa metadata, và Gia hạn lưu trữ.
  4. Tích hợp trơn tru vào `DriveView.tsx` và `SharedFilesView.tsx` của `Cloud-DMS-FE`.
- **Next Step:** Bổ sung các tasks Frontend (T011 -> T016) vào `TASKS.md` và tiến hành triển khai mã nguồn Frontend.

### Human Final Review
- **Reviewer:** Human Project Owner (@arch-board)
- **Decision:** APPROVED — Phê duyệt bổ sung phần Frontend cho PLAN.md v1.3.0 của phân hệ files/document-submission.
- **Timestamp:** 2026-11-03T17:06:00+07:00
