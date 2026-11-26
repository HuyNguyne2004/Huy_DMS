# SDD Phase 0: Context Discovery — Offboard Employee & Data Transfer (Vô hiệu hóa Nhân viên & Bàn giao Dữ liệu Phòng ban)

- **Module:** `UserLifecycle`
- **Feature Slug:** `offboard-employee`
- **Version:** `1.2.0`
- **Scope:** Nghiệp vụ vô hiệu hóa tài khoản nhân viên phòng ban (`Employee`) khi nghỉ việc, thu hồi quyền truy cập tức thì (Zero-Day Access Revocation), bàn giao toàn bộ tài sản số (Files & Folders) về Kho chung phòng ban (`DriveKind.DepartmentShared`, `DriveOwnerId = DepartmentId`) trong Thư mục Bàn giao cô lập `[Bàn giao] {Tên nhân sự} - {yyyy-MM-dd}` dưới dạng **Bản chụp Chỉ đọc (Read-Only Snapshot Policy)**, thu hồi 100% Quota cá nhân về Quỹ phòng ban, dọn dẹp các phiên upload dở dang, hỗ trợ 3 kịch bản quản lý và khả năng tái bàn giao tài liệu sau này.
- **Status:** `APPROVED`
- **Spec Depth Baseline:** `DETAILED`

---

## 1. Intent Packet (Mục tiêu Cốt lõi)

- **WHAT:**
  Cung cấp chức năng cho `DepartmentAdmin` (Trưởng phòng) hoặc `TenantAdmin` (Quản trị viên Tổ chức) thực hiện quy trình nghỉ việc an toàn cho một Nhân viên (`Employee`) trong phòng ban:
  1. **Khóa quyền tức thì (Zero-Day Revocation):** Đặt `IsActive = false`, tăng `AuthorizationVersion++`, thu hồi toàn bộ Refresh Tokens và hủy upload sessions pending qua `IDataHandoverEngine.RevokeUserAccessAsync`.
  2. **Bàn giao tài liệu số về Kho chung phòng ban dưới dạng Chỉ đọc (Read-Only Snapshot):** Chuyển giao toàn bộ Files và Folders của nhân viên nghỉ việc vào Thư mục Bàn giao cô lập `[Bàn giao] {Tên nhân sự} - {yyyy-MM-dd}` đặt tại Kho chung của phòng ban (`DriveKind.DepartmentShared`, `DriveOwnerId = DepartmentId`) qua `IDataHandoverEngine.TransferUserAssetsAsync`.
  3. **Chính sách Chỉ đọc & Chống Lạm dụng Dung lượng (Phương án A):**
     - Người tiếp nhận chỉ có quyền **Xem, Đọc và Tải về (Viewer/Read-only)** trên Thư mục Bàn giao.
     - Chặn tuyệt đối hành vi tải tệp mới lên (Upload) trực tiếp vào Thư mục Bàn giao để ngăn chặn 100% việc nhân viên lợi dụng Kho chung để đẩy file rác/file cá nhân nặng làm cạn kiệt Quota phòng ban.
     - Khi cần tiếp tục phát triển tài liệu cũ, người tiếp nhận thực hiện **Sao chép (Copy)** tệp tin sang Kho cá nhân (`DriveKind.Personal`) của mình (lúc này dung lượng tính vào Quota cá nhân của họ).
  4. **3 Kịch bản tiếp nhận:**
     - *Kịch bản 1:* Đồng nghiệp cùng phòng tiếp quản công việc đang chạy, giữ nguyên vai trò `Employee` (không thăng chức), nhận quyền truy cập chỉ đọc vào thư mục bàn giao.
     - *Kịch bản 2:* Trưởng phòng (`DepartmentAdmin Custody`) quản lý gom về kho chuyên môn khi chưa phân công được người nhận cụ thể.
     - *Kịch bản 3:* Mời nhân sự mới qua Gmail (48 giờ) và kế thừa tài liệu chỉ đọc.
  5. **Cơ chế tái bàn giao linh hoạt:** Trưởng phòng có toàn quyền phân công, di chuyển hoặc tái bàn giao lại thư mục tài liệu từ Kho chung cho nhân viên mới tuyển dụng sau này hoặc cho đồng nghiệp khác khi phát sinh nhu cầu.
  6. **Bảo toàn Hạn mức Quota (Zero Quota Leakage):** Thu hồi hoàn trả 100% Quota cá nhân người cũ về Quỹ chung của phòng ban (`Department.StorageQuotaBytes`); kho cá nhân người nhận không bị xáo trộn hay thâm hụt dung lượng.
- **WHY:**
  - Ngăn chặn nguy cơ nhân viên sắp nghỉ việc lấy cắp hoặc phá hoại tài liệu mật.
  - Bảo toàn tài sản số của phòng ban, không để file bị mồ côi (Orphaned Files).
  - Ngăn ngừa triệt để tình trạng lạm dụng Kho chung để tải file giải trí / file rác cá nhân.
  - Tối ưu hóa tài nguyên lưu trữ của phòng ban, tái sử dụng Quota cho nhân sự khác.
- **Definition of Done:**
  - Xác lập rõ ranh giới thẩm quyền (`TenantAdmin` hoặc `DepartmentAdmin` trực tiếp).
  - Định nghĩa rõ các kịch bản bàn giao và lưu trữ tại Kho chung phòng ban với quyền Read-only Snapshot.
  - Không rò rỉ dữ liệu chéo phòng ban (Department Isolation) và chéo tổ chức (Multi-Tenant).
- **Decision Owner:** Tech Lead & Product Owner.
