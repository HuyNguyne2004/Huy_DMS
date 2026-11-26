# SDD Phase 0: Context Discovery — Offboard Department Admin & Data Transfer

- **Module:** `UserLifecycle`
- **Feature Slug:** `offboard-department-admin`
- **Version:** `1.3.0`
- **Scope:** Nghiệp vụ vô hiệu hóa tài khoản Trưởng phòng nghỉ việc trong phân hệ Vòng đời Người dùng (`UserLifecycle`), thu hồi quyền truy cập tức thì (Zero-Day Access Revocation), và chuyển giao toàn bộ dữ liệu (Files, Folders, Storage Quota) vào Kho dùng chung của Phòng ban (`DepartmentShared`) dưới Thư mục Bàn giao chuyên biệt, đồng thời điều phối vai trò điều hành phòng ban.
- **Status:** `APPROVED`
- **Spec Depth Baseline:** `DETAILED`

---

## 1. Intent Packet (Mục tiêu Cốt lõi)

- **WHAT (Hệ thống cần làm gì ở góc độ người dùng/nghiệp vụ):**
  Cung cấp cho Quản trị viên Tổ chức (`TenantAdmin`) một quy trình hoàn chỉnh và an toàn để thực hiện **Nghỉ việc & Chuyển giao dữ liệu (Offboarding & Data Transfer)** khi một Trưởng phòng (`DepartmentAdmin`) rời khỏi tổ chức:
  1. **Vô hiệu hóa tài khoản & Ngắt quyền truy cập tức thì (Zero-Day Access Revocation):** Khóa trạng thái tài khoản (`IsActive = false`), tăng phiên cấp quyền (`AuthorizationVersion`) để vô hiệu hóa ngay lập tức mọi JWT Access Token đang lưu hành, thu hồi toàn bộ Refresh Tokens và hủy các mã mời chưa sử dụng qua `IDataHandoverEngine`.
  2. **Bàn giao toàn bộ dữ liệu số vào Kho dùng chung của Phòng ban (Department-Shared Data Transfer):**
     - Gom toàn bộ files và folders cá nhân của Trưởng phòng cũ vào thư mục `[Bàn giao] {FullName} - {yyyy-MM-dd}` trong **Kho dùng chung của Phòng ban (`DriveKind = DriveKind.DepartmentShared`, `DriveOwnerId = DepartmentId`)**.
     - **Bảo toàn Audit Trail (`OwnerId`):** Giữ nguyên `OwnerId = oldAdmin.Id` để lưu vết tác giả ban đầu; chuyển `DriveKind` sang `DepartmentShared` và `OwningDepartmentId = DepartmentId`.
     - **Xử lý Tệp tin Thùng rác (Trashed Items):** Đổi `DriveKind` sang `DepartmentShared` cho cả các mục bị xóa mềm (`IsDeleted == true`) để bảo đảm toàn vẹn Quota pool, nhưng không re-parent các mục này.
     - **Di chuyển vật lý cấp Storage Adapter (Physical Move):** Kích hoạt di chuyển vật lý thực tế trên các Storage Provider (Google Drive, S3, Local Disk) đối với các thư mục và tệp tin gốc ngoài transaction CSDL theo cơ chế best-effort.
     - **Đồng bộ sự kiện Outbox:** Bắn sự kiện `DocumentPermissionsChanged` trong bảng `DocumentOutboxMessages` cho từng tệp tin chuyển drive.
  3. **Kế thừa & Điều hành phòng ban (Leadership Continuity) với 3 kịch bản chỉ định linh hoạt:**
     - *Kịch bản 1 (Mời Trưởng phòng Mới qua Gmail):* Nhập Email người mới bên ngoài, tạo tài khoản chờ kích hoạt (48h), gửi Gmail mời. Trưởng phòng mới khi kích hoạt sẽ quản lý phòng ban và tiếp quản Kho chung (chứa Thư mục Bàn giao).
     - *Kịch bản 2 (Tạm giữ khuyết Lead / InterimHold):* Bàn giao vào Kho chung phòng ban và lưu vết thư mục bàn giao vào `Department.InterimHandoverFolderId` khi phòng ban tạm thời khuyết Lead (`IsNewDepartmentLeadAssigned = false`). Bảo lưu trọn vẹn toàn bộ hạn mức định mức của vị trí Trưởng phòng (ví dụ 10 GB) vào `Department.VacantLeadQuotaBytes` và `UserStorageQuotas` của Lead khuyết, sẵn sàng chuyển tiếp tự động sang cho Trưởng phòng mới khi bổ nhiệm.
     - *Kịch bản 3 (Chỉ định Nhân sự trong Phòng ban & Thăng chức lên Trưởng phòng):* Nhân viên được chỉ định nhận bàn giao lập tức được gỡ bỏ vai trò `Employee` cũ và thăng chức lên duy nhất vai trò `DepartmentAdmin`, kế thừa quyền quản trị Kho chung.
  4. **Bảo toàn Hạn mức Lưu trữ (Zero Quota Leakage via Quota Allocation):** Chuyển giao toàn bộ hạn mức Quota từ chủ sở hữu cá nhân sang Kho dùng chung phòng ban (`_quotaAllocationService.TransferOwnerAsync(QuotaOwnerKind.User, oldAdmin.Id, QuotaOwnerKind.DepartmentShared, deptId)`), đảm bảo Kho chung có đủ hạn mức chứa tài liệu bàn giao mà không làm rò rỉ dung lượng.
  5. **Xử lý tệp tin dở dang & Liên kết chia sẻ (In-flight Uploads & File Shares):** Hủy bỏ các phiên tải lên chưa hoàn tất (`FileUploadSession`, `QuotaReservation`); bảo lưu các liên kết chia sẻ nội bộ phòng ban.
- **WHY:**
  - Ngăn ngừa rò rỉ dữ liệu & Rủi ro an ninh khi nhân sự rời tổ chức.
  - Bảo toàn tài sản số của doanh nghiệp, đưa tài liệu chuyên môn của Trưởng phòng về Kho chung phòng ban để không bị thất thoát.
  - Đảm bảo tính liên tục trong vận hành của phòng ban.
  - Tuân thủ quy chuẩn kiểm toán doanh nghiệp (Audit Trail & Compliance).
- **Definition of Done:**
  - Đồng bộ 100% tài liệu SPEC.md và CONTEXT.md với mã nguồn và bộ kiểm thử tự động (8/8 tests PASS).
  - Tái sử dụng `IDataHandoverEngine` cho pha Revoke Access.
- **Decision Owner:** Product Owner & Tech Lead (`@architecture-team`).
