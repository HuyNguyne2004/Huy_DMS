# Frontend: Tenant Admin tạm quản lý, báo cáo và chi tiết phòng — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:**
- Tenant Admin có báo cáo dung lượng từng phòng và trang chi tiết phòng (thông tin TP và nhân viên, không có dung lượng từng người).
- Với phòng khuyết, Tenant Admin có khu "Đang tạm quản lý" để làm việc như TP.

**Architecture:**
- Trang chi tiết mới gọi `GET api/tenant/{tenantId}/departments/{id}`.
- Khu tạm quản lý dùng lại các màn hình của TP (`SharedStoreView`, `StaffManagementView`, `DepartmentQuotaView`, `RequestApprovalsView`). Các màn hình này được bọc trong `DepartmentProvider` có `departmentIdOverride`, nên không phải viết lại.

**Tech Stack:** React + TypeScript + Vite + Tailwind, axios, `lucide-react`.

**Spec:** `Cloud-DMS/docs/superpowers/specs/2026-11-01-tenant-admin-interim-and-department-report-design.md` (mục 7).
**Phụ thuộc:**
- Plan backend `2026-11-01-tenant-admin-interim-backend.md` (dùng bảng hợp đồng API ở cuối plan đó).
- Plan frontend Spec 1 đã xong (`folderApi.getDriveChildren`, `DriveView` có `isReadOnly`).

## Global Constraints

- Như plan frontend Spec 1: kiểm chứng bằng `npm run lint`, `npm run build` và kiểm tay; chuỗi tiếng Việt; không thêm thư viện. Commit theo câu trả lời của chủ dự án, message kết thúc bằng `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- **Chuỗi cố định:**
  - nhãn `"Khuyết Trưởng phòng"`;
  - tiêu đề khu `"Đang tạm quản lý"`, mô tả `"Phòng ban chưa có Trưởng phòng. Bạn đang tạm thời quản lý phòng này."`;
  - TP trống `"Chưa có Trưởng phòng"`, TP chờ kích hoạt `"Chờ kích hoạt"`;
  - tab `"Kho chung"`, `"Nhân viên & Quota"`, `"Tệp của Trưởng phòng cũ"`, `"Yêu cầu quota"`;
  - banner tệp TP cũ `"Tệp của Trưởng phòng cũ chỉ được xem và tải."`.

## Review Focus

1. **Phòng vừa hết khuyết khi Tenant Admin đang mở khu tạm quản lý:** API trả lỗi `NotVacant`. Màn hình hiện lỗi đó và tự nạp lại trang chi tiết (lúc này không còn khu tạm quản lý), không treo.
2. **`currentQuotaBytes == null`** trong `PendingQuotaTable` và `DecideQuotaModal`: hiện `"—"`, không ra `NaN GB`.
3. **Phòng không có nhân viên:** bảng nhân viên hiện `"Phòng chưa có nhân viên."`.
4. **Không có tệp TP cũ** (`hasHeldLeadFiles == false`): tab "Tệp của Trưởng phòng cũ" không hiện.
5. **Tên phòng dài:** link không làm vỡ thẻ phòng trên màn hình hẹp (dùng `truncate`).

---

### Task T1: API, kiểu dữ liệu, `DepartmentProvider` nhận `departmentIdOverride`

**Files:**
- Modify: `src/api/endpoints.ts`: `TENANT.DEPARTMENT_DETAIL(tenantId, deptId)` và `TENANT.HELD_LEAD_DRIVE(tenantId, deptId)`.
- Modify: `src/features/tenants/api/tenantQueries.ts`: `getDepartmentDetail(tenantId, deptId)` và `getHeldLeadDriveChildren(tenantId, deptId, folderId?)`.
- Modify: `src/features/tenants/types/tenantUser.dto.ts`: thêm `DepartmentDetail`, `DepartmentMember` đúng DTO backend Task 5; `Department` thêm `isVacant: boolean`.
- Modify: `src/features/quota/types/quota.types.ts`: `currentQuotaBytes: number | null`. Sửa `PendingQuotaTable.tsx:124` và `DecideQuotaModal.tsx:73` để hiện `"—"` khi `null`.
- Modify: `src/features/department-admin/context/DepartmentContext.tsx`: `DepartmentProvider` nhận prop tuỳ chọn `departmentIdOverride?: string`. Có prop thì dùng thay `user.departmentId` và bỏ qua nhánh tự đồng bộ của DepartmentAdmin.

- [ ] **Step 1:** Sửa các file trên.
- [ ] **Step 2:** `npm run lint`. Expected: 0 lỗi.
- [ ] **Step 3: Commit** `feat(tenant-api): API chi tiết phòng, tệp TP cũ, quota ẩn theo người`.

---

### Task T2: Danh sách phòng ban có báo cáo, và trang chi tiết

**Files:**
- Modify: `src/features/tenants/views/TenantDepartmentsView.tsx`:
  - mỗi thẻ phòng có thanh `đã dùng / tổng` (GB, %) từ `storageUsedBytes` / `storageQuotaBytes`;
  - tên phòng (khoảng dòng 141) thành nút link, gọi prop mới `onOpenDepartment(deptId)`;
  - nhãn `"Khuyết Trưởng phòng"` khi `isVacant`.
- Create: `src/features/tenants/views/TenantDepartmentDetailView.tsx`:
  - phần đầu: tên, mã, mô tả, thanh dung lượng phòng;
  - thẻ TP (họ tên, email, số điện thoại, trạng thái);
  - bảng nhân viên với 4 cột: Họ tên, Email, Số điện thoại, Trạng thái. **Không** có cột dung lượng;
  - nút quay lại danh sách.
- Modify: nơi render `TenantDepartmentsView` (portal của Tenant Admin, tìm bằng `grep -rn "TenantDepartmentsView" src`): giữ state `openedDepartmentId`, và render view chi tiết khi có.
- Modify: `src/features/tenants/views/TenantUsersView.tsx` và mọi bảng người dùng của Tenant Admin: bỏ cột dung lượng theo người nếu có (rà bằng `grep -n "quota\|Bytes" src/features/tenants/views/*.tsx`).

- [ ] **Step 1:** Cài đặt.
- [ ] **Step 2:** `npm run lint` và `npm run build`. Expected: thành công.
- [ ] **Step 3: Kiểm tay.**
  - Danh sách hiện thanh dung lượng.
  - Bấm tên phòng mở trang chi tiết đúng thông tin.
  - Không thấy dung lượng từng người ở đâu cả.
  - Phòng khuyết có nhãn.
- [ ] **Step 4: Commit** `feat(tenant-ui): báo cáo dung lượng và trang chi tiết phòng ban`.

---

### Task T3: Khu "Đang tạm quản lý"

**Files:**
- Create: `src/features/tenants/components/InterimManagementPanel.tsx`. Panel được render trong `TenantDepartmentDetailView` khi `detail.isVacant`. Toàn bộ nội dung bọc trong `<DepartmentProvider departmentIdOverride={detail.id}>`.

  Các tab:
  - **Kho chung:** `SharedStoreView`, đầy đủ thao tác.
  - **Nhân viên & Quota:** `StaffManagementView` và `DepartmentQuotaView`.
  - **Tệp của Trưởng phòng cũ:** chỉ hiện khi `detail.hasHeldLeadFiles`. Dùng `DriveView` với `isReadOnly`, nạp qua `getHeldLeadDriveChildren`, chỉ có xem trước và tải, kèm banner chỉ đọc.
  - **Yêu cầu quota:** `RequestApprovalsView`.
- Modify: những view trên nếu đang lấy `departmentId` từ `useAuth()` thay vì `useDepartment()`, thì đổi sang `useDepartment()`.
- Lỗi `NotVacant` từ bất kỳ API nào trong panel: hiện toast lỗi, rồi gọi lại `getDepartmentDetail` (Review Focus 1).

- [ ] **Step 1:** Cài đặt.
- [ ] **Step 2:** `npm run lint` và `npm run build`. Expected: thành công.
- [ ] **Step 3: Kiểm tay** với một phòng vừa offboard TP theo kịch bản tạm giữ:
  - Tenant Admin upload và xoá được ở Kho chung;
  - tạo được nhân viên và cấp quota, thấy dung lượng từng nhân viên **trong panel**;
  - tải được tệp của TP cũ, không có nút sửa;
  - duyệt được yêu cầu quota.

  Sau đó bổ nhiệm TP mới và nạp lại: panel biến mất, trang chi tiết không còn dung lượng từng người.
- [ ] **Step 4: Commit** `feat(tenant-ui): khu tạm quản lý phòng khuyết Trưởng phòng`.

---

### Task T4: Kiểm chứng cuối

- [ ] **Step 1:** `npm run lint` và `npm run build`. Expected: 0 lỗi.
- [ ] **Step 2:** Kiểm tay từng mục ở spec mục 8 trên trình duyệt. Báo mục nào chưa kiểm được.
