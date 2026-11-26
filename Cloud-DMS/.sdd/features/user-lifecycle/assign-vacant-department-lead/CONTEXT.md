# SDD Phase 0: Context Discovery — Assign Vacant Department Lead & Interim Data Transfer

- **Module:** `UserLifecycle`
- **Feature Slug:** `assign-vacant-department-lead`
- **Version:** `1.1.0`
- **Scope:** Bổ nhiệm Trưởng phòng cho Phòng ban đang khuyết Lead (`IsLeadVacant = true`) và Chuyển giao lại Kho Tài liệu Tạm giữ từ Quản trị viên Tổ chức (`TenantAdmin`) trong phân hệ Quản lý Vòng đời Người dùng (`UserLifecycle`).
- **Status:** `APPROVED`
- **Spec Depth Baseline:** `DETAILED`

---

## 1. Intent Packet (Mục tiêu Cốt lõi)

### WHAT (Hệ thống cần làm gì ở góc độ người dùng / nghiệp vụ)
Cung cấp giải pháp cho Quản trị viên Tổ chức (`TenantAdmin`) để khép kín chu trình quản trị nhân sự phòng ban sau khi Kịch bản 2 (TenantAdmin tạm giữ dữ liệu khi Trưởng phòng cũ nghỉ việc) của tính năng `offboard-department-admin` đã diễn ra:
1. **Bổ nhiệm Trưởng phòng mới cho phòng ban đang khuyết:**
   - **Hình thức 1 (Thăng chức Nhân sự Nội bộ - Internal Promotion):** Chọn 1 nhân viên hiện có trong phòng ban (`TargetUserId` thuộc `department.Id`) để thăng chức trực tiếp lên vai trò `DepartmentAdmin`. Hệ thống gỡ bỏ vai trò `Employee` cũ, gán duy nhất vai trò `DepartmentAdmin`, tăng `AuthorizationVersion` làm mới phiên đăng nhập tức thì và đưa nhân viên này lên nắm quyền điều hành phòng ban.
   - **Hình thức 2 (Mời Trưởng phòng Mới từ bên ngoài qua Gmail - External Invitation):** Nhập Email, Họ tên và Số điện thoại của nhân sự mới bên ngoài. Hệ thống khởi tạo tài khoản mới với vai trò `DepartmentAdmin`, liên kết với phòng ban, phát sinh liên kết kích hoạt an toàn (thời hạn 48 giờ) và gửi Gmail mời kích hoạt. Khi nhân sự kích hoạt xong sẽ chính thức tiếp quản quyền quản trị phòng ban.
2. **Chuyển giao lại Kho Tài liệu Tạm giữ (Interim Handover Transfer):**
   - Chuyển giao toàn bộ quyền sở hữu (`OwnerId`) của Thư mục Bàn giao (`[Bàn giao] {OldAdmin.FullName} - {yyyy-MM-dd}`) và các tệp tin/thư mục con bên trong từ kho của TenantAdmin sang cho Trưởng phòng mới tiếp quản (đưa về thư mục gốc cá nhân `ParentFolderId = null`).
3. **Kế thừa Trọn vẹn Hạn mức Quota & Bảo toàn Dung lượng (Full Quota Inheritance & Zero Leakage):**
   - Trưởng phòng mới sẽ **kế thừa trọn vẹn toàn bộ hạn mức Quota (`QuotaBytes`) ban đầu của Trưởng phòng cũ**.
   - **Đối với Thăng chức Nội bộ:** `NewLead.QuotaBytes = CurrentStaffQuota + OldAdminQuotaBytes`; `NewLead.UsedBytes = CurrentStaffUsedBytes + TransferredBytes`.
   - **Đối với Mời Mới qua Gmail:** `NewLead.QuotaBytes = OldAdminQuotaBytes`; `NewLead.UsedBytes = TransferredBytes`.
   - Tổng hạn mức trần của phòng ban (`department.StorageQuotaBytes`) **giữ nguyên cố định không thay đổi**; giải phóng dung lượng tạm gánh khỏi kho TenantAdmin (`tenantAdminQuota.UsedBytes -= TransferredBytes`), bảo toàn 100% dung lượng tổ chức.
4. **Cập nhật Trạng thái Điều hành Phòng ban:**
   - Gỡ bỏ trạng thái khuyết Trưởng phòng (`IsLeadVacant = false`), gắn `AdminId` của phòng ban với Trưởng phòng mới được bổ nhiệm.
   - Thẻ phòng ban trên giao diện Tenant Portal cập nhật thông tin Trưởng phòng mới theo thời gian thực và ghi nhận `AuditLog` chi tiết.

### WHY (Tại sao cần tính năng này)
- **Khép kín vòng đời quản trị phòng ban:** Kịch bản 2 của tính năng Offboarding chỉ là giải pháp tình thế tạm thời (TenantAdmin tạm giữ tài liệu trong thời gian khuyết Lead). Khi tổ chức đã tuyển dụng được Trưởng phòng mới hoặc tìm được nhân sự nội bộ xứng đáng, hệ thống bắt buộc phải có quy trình chính thức để chuyển giao quyền lực và bàn giao lại tài sản số.
- **Giải phóng tài sản số khỏi kho tạm giữ:** Tránh tình trạng tài liệu, hồ sơ quan trọng của phòng ban bị "mắc kẹt" vĩnh viễn trong kho riêng của TenantAdmin.
- **Tách bạch quyền hạn và bảo mật (RBAC):** Trả lại quyền quản trị phân cấp cho Trưởng phòng, giảm tải trách nhiệm điều hành vi mô cho Quản trị viên cấp Tenant.

### Definition of Done (DoD của Pha 0)
- [x] Xác định rõ 2 phương thức bổ nhiệm: Thăng chức nội bộ vs Mời bên ngoài qua Gmail.
- [x] Xác định rõ cơ chế chuyển giao Thư mục Bàn giao tạm giữ từ kho của TenantAdmin sang Trưởng phòng mới.
- [x] Đảm bảo nguyên tắc bảo toàn Quota không rò rỉ dung lượng (Zero Quota Leakage).
- [x] Làm rõ ranh giới nghiệp vụ (In-Scope / Out-of-Scope) và cơ chế cô lập dữ liệu Multi-Tenant.
- [x] Thu thập Domain Glossary và lập bảng phân loại giả định / câu hỏi mở.

### Decision Owner
- Product Owner & Tech Lead (`@architecture-team`).
