# SPEC: Assign Vacant Department Lead & Interim Data Transfer (Bổ nhiệm Trưởng phòng cho Phòng ban Khuyết Lead & Chuyển giao Kho Tạm giữ)

- **Feature Slug:** `assign-vacant-department-lead`
- **Module:** `UserLifecycle`
- **Version:** `1.2.0`
- **Status:** `PENDING HUMAN REVIEW`
- **Spec Depth:** `DETAILED`
- **Methodology Profile:**
  - Depth: `DETAILED`
  - Rationale: Nghiệp vụ phân quyền lãnh đạo phòng ban trong phân hệ Quản lý Vòng đời Người dùng (`UserLifecycle`), thăng chức nhân sự nội bộ hoặc mời qua Email, tiếp quản tài sản số (Files/Folders) trong Kho dùng chung của Phòng ban (`DepartmentShared`) hoặc kho tạm giữ của TenantAdmin, và tái cấu trúc hạn mức Quota bảo toàn trong kiến trúc Multi-Tenant.
  - Risk Posture: `HIGH` (Bảo mật tài khoản, quyền quản trị phòng ban, toàn vẹn Quota và tài sản số).
  - Review Route: `Architecture & Security Review Mandatory`

---

## 1. Context & Goal

Sau khi **Kịch bản 2** của quy trình Vô hiệu hóa Trưởng phòng (`offboard-department-admin`) diễn ra:
- Trưởng phòng cũ đã nghỉ việc, bị khóa tài khoản và tách hẳn khỏi phòng ban.
- Phòng ban rơi vào trạng thái **tạm khuyết Trưởng phòng** (`AdminId = null`, `IsLeadVacant = true`), lưu vết `InterimHandoverFolderId` (thư mục bàn giao trong Kho dùng chung của phòng ban) và Quota đã được chuyển vào Kho chung phòng ban (`DepartmentShared`).

Tính năng **`assign-vacant-department-lead`** nằm trong phân hệ `UserLifecycle` cung cấp giải pháp trọn vẹn để TenantAdmin kết thúc giai đoạn khuyết Lead, chính thức bổ nhiệm Trưởng phòng mới và chuyển giao lại quyền quản trị tài sản số cho Trưởng phòng mới:
1. **Bổ nhiệm Trưởng phòng mới chính thức:**
   - **Hình thức 1 (Thăng chức Nhân sự Nội bộ - Internal Promotion):** Chọn 1 nhân viên hiện có trong phòng ban (`TargetUserId` có `DepartmentId == department.Id`) lên làm Trưởng phòng mới (`DepartmentAdmin`). Thu hồi toàn bộ vai trò cũ (`Employee`), gán duy nhất vai trò `DepartmentAdmin`, tăng `AuthorizationVersion` để làm mới token tức thì.
   - **Hình thức 2 (Mời Trưởng phòng Mới bên ngoài qua Gmail - External Invitation):** Nhập Email, Họ tên, SĐT của nhân sự mới bên ngoài; hệ thống khởi tạo tài khoản mới với vai trò `DepartmentAdmin`, gán vào phòng ban, tạo mã kích hoạt 48 giờ và gửi Gmail mời kích hoạt tài khoản.
2. **Tiếp quản Kho Tài liệu Bàn giao:**
   - Đối với Thư mục Bàn giao đã nằm trong Kho dùng chung của Phòng ban (`DepartmentShared`, v1.3.0+): Trưởng phòng mới kế thừa toàn quyền quản lý Kho chung của phòng ban (bao gồm Thư mục Bàn giao), giữ nguyên vị trí trong Kho chung và bảo tồn `OwnerId` gốc của tác giả ban đầu làm Audit Trail.
   - Đối với Thư mục Bàn giao mô hình cũ (nằm trong kho cá nhân TenantAdmin): Chuyển giao quyền sở hữu sang Trưởng phòng mới.
3. **Kế thừa Hạn mức Quota Ban đầu (Zero Quota Leakage & Seamless Onboarding):**
   - Trưởng phòng mới sẽ **kế thừa trọn vẹn toàn bộ hạn mức Quota (`VacantLeadQuotaBytes`, ví dụ 10 GB)** được bảo lưu từ vị trí Trưởng phòng khuyết thông qua `IQuotaAllocationService.TransferOwnerAsync(QuotaOwnerKind.User, vacantLeadId, QuotaOwnerKind.User, newAdmin.Id)`.
   - Trưởng phòng mới vừa nhận các file cá nhân bàn giao, vừa sở hữu ngay dung lượng trống sẵn sàng làm việc mà không cần TenantAdmin phải cấp tay lại Quota thủ công.
   - Giải phóng trạng thái tạm giữ khuyết Lead: `department.VacantLeadQuotaBytes = null` và `department.VacantLeadUserId = null`.
4. **Cập nhật Trạng thái Phòng ban & Giao diện:**
   - Đánh dấu phòng ban không còn khuyết Trưởng phòng (`IsLeadVacant = false`), liên kết `AdminId` với Trưởng phòng mới, giải phóng `InterimHandoverFolderId = null` và ghi nhận `AuditLog`.

---

## 2. Actors & Roles

- **Actor chính:** `TenantAdmin` (Sở hữu quyền quản trị nhân sự và phòng ban trong phạm vi Tenant của mình).
- **Target User (Người được bổ nhiệm làm Trưởng phòng mới):**
  - **Nhân viên nội bộ (`Employee`):** Đang hoạt động (`IsActive = true`) và thuộc cùng `DepartmentId` với phòng ban khuyết Lead. Khi được bổ nhiệm sẽ lập tức được thu hồi vai trò `Employee` cũ và thăng chức lên duy nhất vai trò `DepartmentAdmin`.
  - **Trưởng phòng mới từ bên ngoài:** Được mời qua Gmail (`NewAdminEmail`), tài khoản khởi tạo ở trạng thái chờ kích hoạt (`IsActive = false`, `EmailConfirmed = false`), nhận bàn giao dữ liệu và kế thừa Quota.
- **Interim Holder (Người đang tạm giữ dữ liệu):** `TenantAdmin` — đang nắm giữ quyền quản trị trong giai đoạn khuyết Lead.
- **Unauthorized:** Người dùng từ Tenant khác, hoặc nhân viên không có quyền quản trị Tenant (`403 Forbidden`).

---

## 3. Functional Requirements (EARS)

### Nhóm 1: Xác thực Tiền điều kiện & Phòng ban Khuyết Lead
- **EARS-01 (Precondition):** Hệ thống `SHALL` xác thực phòng ban tồn tại trong cùng `TenantId` với caller và đang ở trạng thái hoạt động (`IsActive = true`).
- **EARS-02 (State-driven):** `WHILE` phòng ban đã có Trưởng phòng đang hoạt động (`IsActive = true`), hệ thống `SHALL` từ chối yêu cầu bổ nhiệm với thông báo lỗi rõ ràng.

### Nhóm 2: Bổ nhiệm & Kế thừa Dữ liệu
- **EARS-03a (Internal Promotion):** `WHERE` TenantAdmin chỉ định nhân viên nội bộ (`TargetUserId`), hệ thống `SHALL` gỡ bỏ vai trò `Employee`, gán duy nhất `DepartmentAdmin` và tăng `AuthorizationVersion`.
- **EARS-03b (External Invitation):** `WHERE` TenantAdmin cung cấp `NewAdminEmail`, hệ thống `SHALL` khởi tạo tài khoản mới ở trạng thái chờ kích hoạt và gửi email mời trong vòng 48 giờ.
- **EARS-03c (Lead Quota Initialization):** `WHERE` Trưởng phòng mới được tạo từ bên ngoài (`NewAdminEmail`), hệ thống `SHALL` khởi tạo bản ghi `UserStorageQuota` với `DepartmentId = department.Id`, `QuotaBytes = 0` (UsedBytes = 0), bảo đảm sẵn sàng cho việc phân bổ QuotaAllocation cá nhân sau này mà không bị lỗi thiếu thực thể liên kết.
- **EARS-04 (Shared Handover Preservation):** `WHEN` hoàn tất bổ nhiệm, hệ thống `SHALL` gán quyền điều hành phòng ban cho Trưởng phòng mới; các tài liệu đã nằm trong `DepartmentShared` giữ nguyên trạng thái và cấu trúc phân cấp, đồng thời reset `department.InterimHandoverFolderId = null`.
- **EARS-05 (Quota Inheritance):** `WHEN` bổ nhiệm Trưởng phòng mới thành công cho phòng ban đang có `VacantLeadUserId`, hệ thống `SHALL` chuyển giao toàn bộ hạn mức Quota từ Lead khuyết sang Trưởng phòng mới qua `IQuotaAllocationService.TransferOwnerAsync(QuotaOwnerKind.User, vacantLeadId, QuotaOwnerKind.User, newAdmin.Id)`, bảo đảm Trưởng phòng mới kế thừa trọn vẹn hạn mức định mức (ví dụ 10 GB) và có ngay dung lượng trống để làm việc mà không yêu cầu TenantAdmin phải cấu hình quota thủ công.

---

## 4. Change Impact Record (v1.1.0)

- **Changed intent, requirement, architecture, or task assumption:** Đồng bộ với kiến trúc Multi-Drive của `offboard-department-admin` (v1.4.0): Khi bổ nhiệm Trưởng phòng mới, nếu Thư mục Bàn giao đã nằm trong Kho dùng chung của Phòng ban (`DepartmentShared`), hệ thống bảo tồn nguyên vị trí trong Kho chung và giữ nguyên `OwnerId` gốc của tác giả ban đầu làm Audit Trail, không giật về làm thư mục cá nhân.
- **Feature Lock boundary affected:** Locked scope (Data handover alignment).
- **Material state-change classification:** none (Spec-to-Code Alignment).
- **Downstream artifacts invalidated:** `PLAN.md`, `TASKS.md`.
- **Review follow-up:** PENDING HUMAN REVIEW (Minor release v1.1.0).

---

## 5. AI Recommendation và Human Final Review

### AI Recommendation
- **Methodology Profile:** `DETAILED`
- **Status:** `PENDING HUMAN REVIEW`
- **Đề xuất:** Cập nhật đặc tả SPEC.md cho tính năng `assign-vacant-department-lead` lên Version 1.1.0 đồng bộ với kiến trúc Kho dùng chung `DepartmentShared`. Kính trình Human Reviewer xem xét và phê duyệt.

### Human Final Review
- **Status:** `APPROVED`
- **Reviewer:** Authorized Human Reviewer (Project Owner)
- **Decision:** APPROVED
- **Reviewed At:** 2026-10-30T21:28:00+07:00
- **Notes / Adjustments:** Phê duyệt cập nhật đồng bộ kiến trúc Kho chung phòng ban v1.1.0.
