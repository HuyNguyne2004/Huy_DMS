# SDD Phase 0: Context Discovery — Core Data Handover Engine (Cỗ máy Bàn giao Dữ liệu & Thu hồi Quyền Dùng chung)

- **Module:** `UserLifecycle`
- **Feature Slug:** `core-data-handover-engine`
- **Version:** `1.1.0`
- **Scope:** Xây dựng dịch vụ cốt lõi dùng chung (`IDataHandoverEngine`) trong tầng Application/Infrastructure để thực thi tập trung toàn bộ các nghiệp vụ kỹ thuật hạ tầng phức tạp: (1) Ngắt quyền truy cập tức thì (Zero-Day Access Revocation & Session Cleanup) — Đã hoàn thành ở Pha 1, và (2) Cỗ máy Chuyển giao Tài sản số Linh hoạt Đích đến (Destination-Flexible Asset Handover Engine) — Pha 2: gom và chuyển giao cây thư mục/tệp tin theo lô chống N+1, xử lý thùng rác, phát sinh outbox event, bảo lưu liên kết chia sẻ nội bộ và di chuyển vật lý cấp storage adapter. Phục vụ tái sử dụng 100% cho mọi use case offboarding trong hệ sinh thái Cloud-DMS.
- **Status:** `APPROVED`
- **Spec Depth Baseline:** `DETAILED`

---

## 1. Intent Packet (Mục tiêu Cốt lõi)

- **WHAT (Hệ thống cần làm gì ở góc độ kỹ thuật & kiến trúc):**
  Xây dựng một **Cỗ máy Bàn giao & Thu hồi Quyền hạn Cốt lõi (Core Data Handover Engine)** hoạt động như một Domain/Application Service nền tảng cho toàn bộ phân hệ `UserLifecycle`:
  1. **Đóng gói Cơ chế Ngắt quyền Tức thì & Dọn dẹp Phiên (Pha 1 — `RevokeUserAccessAsync` - COMPLETED):**
     - Khóa tài khoản (`IsActive = false`), tăng phiên cấp quyền (`AuthorizationVersion++`) để triệt tiêu hiệu lực của mọi JWT Access Token đang lưu hành với độ trễ 0 giây.
     - Xóa sạch toàn bộ `RefreshToken` và hủy các mã xác nhận email chưa dùng.
     - Tự động hủy (`Failed`) toàn bộ các phiên tải lên (`FileUploadSession`) đang ở trạng thái `Pending` hoặc `Completing`, đưa dung lượng giữ chỗ (`QuotaReservation`) về 0.
     - Thu hồi Quota cá nhân ban đầu đưa về 0 và trích xuất `ReclaimedQuotaBytes`.
  2. **Đóng gói Cỗ máy Bàn giao Tài sản số Linh hoạt Đích đến (Pha 2 — `TransferUserAssetsAsync`):**
     - Hỗ trợ **Mô hình Đích đến Linh hoạt (Destination Pattern)** phục vụ mọi vai trò:
       + **Đích đến 1 (Kho cá nhân):** Bàn giao cho đồng nghiệp hoặc Trưởng phòng trong kho riêng (`DriveKind = DriveKind.Personal`, `DriveOwnerId = TargetUserId`). Áp dụng cho use case `offboard-employee`.
       + **Đích đến 2 (Kho dùng chung phòng ban):** Bàn giao trực tiếp vào Kho chuyên môn chung của phòng ban (`DriveKind = DriveKind.DepartmentShared`, `DriveOwnerId = DepartmentId`). Áp dụng cho use case `offboard-department-admin` hoặc `offboard-employee` gom về kho chung.
     - **Tạo Thư mục Bàn giao Container:** Khởi tạo thư mục chuẩn cô lập `[Bàn giao] {Tên nhân sự} - {yyyy-MM-dd}` tại điểm đến tương ứng.
     - **Thuật toán Duyệt cây thư mục Level-by-Level (Batch Query chống N+1):**
       + Re-parent toàn bộ các Root Folders và Loose Root Files của người cũ vào Thư mục Bàn giao Container.
       + Duyệt các tầng folder con cháu theo lô bằng toán tử `IN (...)`, cập nhật `DriveKind`, `DriveOwnerId`, `OwningDepartmentId`.
     - **Bảo toàn Dấu vết Kiểm toán (`OwnerId`):** Giữ nguyên `OwnerId = sourceUserId` để lưu vết lịch sử ai là người tạo tệp tin ban đầu.
     - **Bảo toàn Toàn vẹn Thùng rác (Trashed Items Consistency):** Quét `.IgnoreQueryFilters()` để chuyển đổi `DriveKind` cho cả các folder và file bị xóa mềm (`IsDeleted == true`), giúp Quota pool phản ánh đúng thực tế, nhưng **không re-parent** các mục này nhằm bảo tồn phân cấp thùng rác.
     - **Bảo lưu & Thu hồi Chia sẻ (`FileShare`):** Giữ nguyên toàn bộ các chia sẻ nội bộ phòng ban mà người cũ đã tạo; thu hồi toàn bộ quyền truy cập đối với các file người khác chia sẻ cho người cũ.
     - **Đồng bộ Sự kiện Phân quyền qua Outbox:** Phát sinh bản ghi `DocumentOutboxMessage` với loại sự kiện `DocumentPermissionsChanged` cho mỗi tệp tin để các worker hạ tầng cập nhật chỉ mục tìm kiếm và phân quyền.
     - **Tích hợp Di chuyển Vật lý (Physical Move Alignment):** Trích xuất danh sách các node folder và file gốc để tầng Handler thực hiện di chuyển vật lý trên Storage Provider (Google Drive, S3, Local) ngoài transaction CSDL theo cơ chế best-effort.

- **WHY (Tại sao cần gom thành Engine dùng chung thay vì để mỗi Role tự viết):**
  - **Triệt tiêu Trùng lặp Mã nguồn (DRY 100%):** Logic duyệt cây thư mục, cập nhật DB, xử lý thùng rác, bảo lưu chia sẻ và sinh outbox chiếm hơn 150 dòng code phức tạp. Gom vào một Engine dùng chung giúp loại bỏ hoàn toàn việc copy-paste giữa `offboard-employee`, `offboard-department-admin`, `assign-vacant-department-lead`.
  - **Chuẩn hóa An toàn Thông tin & Chống Lỗi Ngầm:** Đảm bảo bất kỳ quy trình bàn giao nào cũng tuân thủ cùng một quy chuẩn an toàn cao nhất (bảo toàn `OwnerId`, không làm mất liên kết thùng rác, phát sinh outbox event đầy đủ), tránh tình trạng tính năng này làm đúng còn tính năng khác làm thiếu.
  - **Triết lý "Vỏ riêng — Ruột chung" (Separation of Concerns):**
    + *Ruột chung:* `IDataHandoverEngine` lo trọn vẹn thuật toán kỹ thuật hạ tầng (Revoke access + Transfer files/folders).
    + *Vỏ riêng:* Các CQRS Command Handlers chỉ lo xác thực thẩm quyền theo role (TenantAdmin / DepartmentAdmin), kiểm tra phân cấp tổ chức và điều chuyển hạn mức Quota.

- **Definition of Done:**
  - `IDataHandoverEngine` mở rộng thêm phương thức `TransferUserAssetsAsync(TransferAssetsRequest request, ...)`.
  - Đảm bảo tính nguyên tử (Database Transaction) và khả năng hoạt động trơn tru trong Execution Strategy của EF Core.
  - Bộ kiểm thử tự động độc lập đạt 100% PASS cho cả 2 kịch bản điểm đến (Kho cá nhân & Kho chung).

- **Decision Owner:** Tech Lead & Core Architecture Team (`@architecture-team`).

---

## 2. Business Context & Role Applications

```mermaid
flowchart TD
    subgraph Consumers ["Các Vỏ Nghiệp vụ Tiêu thụ (Feature Handlers)"]
        H1["OffboardDepartmentAdminCommandHandler<br/>- Kiểm tra quyền TenantAdmin<br/>- Bàn giao vào Kho chung phòng ban<br/>- Xử lý kịch bản: Mời Gmail / Thăng chức Lead / Kiêm nhiệm"]
        H2["OffboardEmployeeCommandHandler<br/>- Kiểm tra quyền DepartmentAdmin<br/>- Bàn giao vào Kho cá nhân người nhận HOẶC Kho chung<br/>- Kế thừa hạn mức Quota cá nhân"]
        H3["AssignVacantDepartmentLeadCommandHandler<br/>- Bổ nhiệm Lead mới<br/>- Bàn giao Thư mục tạm giữ sang Lead mới"]
    end

    subgraph CoreEngine ["CORE DATA HANDOVER ENGINE (IDataHandoverEngine)"]
        Interface["IDataHandoverEngine Contract"]
        
        M1["RevokeUserAccessAsync()<br/>[Đã hoàn thành ở Pha 1 - 5/5 Tests PASS]<br/>- IsActive = false, AuthVersion++<br/>- Xóa RefreshTokens, hủy EmailTokens<br/>- Abort FileUploadSessions & QuotaReservations<br/>- Thu hồi Quota cá nhân ban đầu"]
        
        M2["TransferUserAssetsAsync()<br/>[Pha 2: Dùng chung 100%]<br/>- Nhận TransferAssetsRequest (Điểm đến: Personal HOẶC DepartmentShared)<br/>- Tạo Folder [Bàn giao] {FullName} - {Date}<br/>- Level-by-Level BFS Batch Re-parenting (Chống N+1)<br/>- Bảo toàn OwnerId gốc cho Audit Trail<br/>- Đồng bộ Trashed Items (IgnoreQueryFilters)<br/>- Bảo lưu & Thu hồi FileShares<br/>- Bắn Outbox DocumentPermissionsChanged<br/>- Trả về danh sách nodes cho Physical Move"]
    end

    H1 -->|Gọi dùng chung| Interface
    H2 -->|Gọi dùng chung| Interface
    H3 -->|Gọi dùng chung| Interface
    Interface --> M1
    Interface --> M2
```

---

## 3. Comparative Architecture: Role-Specific Handlers vs. Core Engine

| Thành phần | Trước khi có Core Handover Engine | Sau khi có Core Handover Engine |
| :--- | :--- | :--- |
| **`OffboardDepartmentAdmin`** | Tự viết inline 60 dòng Revoke + 120 dòng duyệt files/folders. Tổng handler > 600 dòng. | Tiêm `IDataHandoverEngine`. Gọi `RevokeUserAccessAsync` (1 dòng) + `TransferUserAssetsAsync` (1 dòng). Handler gọn nhẹ, tập trung nghiệp vụ thăng chức/mời lead. |
| **`OffboardEmployee`** | Chuẩn bị copy lại 180 dòng từ DeptAdmin sang để chỉnh sửa `TargetUserId`. | Tiêm `IDataHandoverEngine`. Gọi `RevokeUserAccessAsync` + `TransferUserAssetsAsync` với điểm đến `DriveKind.Personal`. Handler chỉ khoảng 60 dòng. |
| **Bảo trì & Tối ưu SQL** | Phải sửa ở nhiều nơi khi schema `Folder`/`FileEntry` hoặc cấu trúc Drive thay đổi. | Chỉ cần tối ưu một hàm `TransferUserAssetsAsync` duy nhất trong `DataHandoverEngine.cs`. |
| **Kiểm thử tự động** | Khó cô lập test cho thuật toán cây thư mục vì bị phụ thuộc vào phân quyền Role. | Có bộ unit test chuyên biệt `DataHandoverEngineTransferTests` kiểm chứng độc lập cây thư mục mọi cấp độ. |
