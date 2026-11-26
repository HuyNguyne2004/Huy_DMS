# Frontend: Chia sẻ file vào Kho chung, đổi phòng cho nhân viên — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:**
- Nhân viên và TP chia sẻ hoặc gỡ file cá nhân vào thư mục Kho chung.
- Kho chung hiện tên tác giả và dấu chia sẻ.
- Tenant Admin đổi phòng được cho nhân viên.

**Architecture:** Gọi API theo bảng hợp đồng ở cuối plan backend Spec 3. Dùng lại `DriveView`, `MoveFolderModal` và trang chi tiết phòng của plan frontend Spec 2.

**Tech Stack:** React + TypeScript + Vite + Tailwind, axios, `lucide-react`.

**Spec:** `Cloud-DMS/docs/superpowers/specs/2026-11-01-share-to-department-shared-design.md` (mục 6).
**Phụ thuộc:**
- Plan backend `2026-11-01-share-to-department-shared-backend.md`.
- Plan frontend Spec 1.
- Task S3 cần trang chi tiết phòng của plan frontend Spec 2 (Task T2).

## Global Constraints

- Như plan frontend Spec 1: kiểm chứng bằng `npm run lint`, `npm run build` và kiểm tay. Commit message kết thúc bằng `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- **Chuỗi cố định:**
  - menu `"Chia sẻ vào Kho chung"`, `"Gỡ khỏi Kho chung"`;
  - dấu `"Đã chia sẻ vào Kho chung"`;
  - tiêu đề hộp chọn `"Chọn thư mục trong Kho chung"`;
  - toast `"Đã chia sẻ vào Kho chung."` và `"Đã gỡ khỏi Kho chung."`;
  - thao tác `"Đổi phòng"`;
  - cảnh báo đổi phòng `"Toàn bộ tệp của nhân viên sẽ được bàn giao vào Kho chung phòng hiện tại. Nhân viên sang phòng mới với kho trống và hạn mức 0."`.

## Review Focus

1. **Nhân viên chưa có `departmentId`:** menu "Chia sẻ vào Kho chung" không hiện.
2. **Kho chung trống** (không có thư mục nào): hộp chọn vẫn cho chọn "Kho chung (thư mục gốc)".
3. **Backend trả `AlreadyShared`**, ví dụ hai tab cùng chia sẻ: hiện lỗi, nạp lại danh sách để nút đổi thành "Gỡ khỏi Kho chung".
4. **Danh sách phòng đích khi đổi phòng:** không có phòng hiện tại và phòng không hoạt động. Tenant chỉ có một phòng thì nút "Đổi phòng" bị vô hiệu kèm tooltip `"Không có phòng ban khác để chuyển."`.
5. **File liên kết trong Kho chung:** TP **không** thấy "Đổi tên" hay "Xoá" trên file của người khác, chỉ có "Gỡ khỏi Kho chung".

---

### Task S1: API và kiểu dữ liệu

**Files:**
- Modify: `src/api/endpoints.ts`:
  - `FILES.DEPARTMENT_SHARE(id) = /files/${id}/department-share`;
  - `TENANT.TRANSFER_DEPARTMENT(tenantId, userId) = /tenant/${tenantId}/users/${userId}/transfer-department`.
- Modify: `src/features/user/api/driveApi.ts`: `shareToDepartment(fileId, targetFolderId: string | null)` và `unshareFromDepartment(fileId)`.
- Modify: `src/features/tenants/api/tenantCommands.ts`: `transferEmployeeDepartment(tenantId, userId, targetDepartmentId)` và kiểu `EmployeeDepartmentTransferResult`.
- Modify: `src/features/user/types/folder.types.ts` (`DriveFileDto`) và `DriveItem`: thêm `authorName?: string`, `isSharedLink?: boolean`, `isSharedToDepartment?: boolean`. Map ở nơi đang chuyển response thành `DriveItem` (`UserPortal`, `SharedStoreView`, `EmployeeSharedStoreView`).

- [ ] **Step 1:** Sửa. **Step 2:** `npm run lint`, Expected: 0 lỗi. **Step 3: Commit** `feat(api): API chia sẻ Kho chung và đổi phòng`.

---

### Task S2: Chia sẻ và gỡ trong "Tài liệu của tôi" và Kho chung

**Files:**
- Modify: `src/features/user/views/DriveView.tsx`:
  - thêm prop `onShareToDepartment?: (item: DriveItem) => void` và `onUnshareFromDepartment?: (item: DriveItem) => Promise<void>`;
  - **"Tài liệu của tôi":** file `isSharedToDepartment` có dấu và menu "Gỡ khỏi Kho chung". File chưa chia sẻ có "Chia sẻ vào Kho chung". Ẩn cả hai khi `isReadOnly`;
  - **Kho chung:** file `isSharedLink` có dấu và dòng tác giả `authorName`. Mọi file Kho chung hiện `authorName` nếu có. Với file `isSharedLink`, chỉ hiện xem trước, tải, và (khi có `onUnshareFromDepartment`) "Gỡ khỏi Kho chung".
- Create: `src/features/user/components/SelectSharedFolderModal.tsx`:
  - cây thư mục Kho chung nạp bằng `folderApi.getDriveChildren('shared', { departmentId, folderId })`;
  - mục đầu `"Kho chung (thư mục gốc)"`;
  - trả `folderId | null`.
- Modify: `src/features/user/UserPortal.tsx` (nhân viên) và các view "Tài liệu & Upload" của TP: nối `onShareToDepartment`. Hàm mở modal, gọi `driveApi.shareToDepartment`, hiện toast, rồi nạp lại.
- Modify: `src/features/department-admin/views/SharedStoreView.tsx` (TP, và Tenant Admin tạm quản lý qua Spec 2): nối `onUnshareFromDepartment`.
- `EmployeeSharedStoreView` **không** truyền `onUnshareFromDepartment`.

- [ ] **Step 1:** Cài đặt.
- [ ] **Step 2:** `npm run lint` và `npm run build`. Expected: thành công.
- [ ] **Step 3: Kiểm tay.**
  - Nhân viên chia sẻ một file vào một thư mục Kho chung.
  - Đồng nghiệp thấy file đó ở Kho chung với tên tác giả, tải được, không có nút sửa.
  - TP gỡ được, file vẫn còn trong kho của nhân viên.
  - Nhân viên xoá file thì file biến mất khỏi Kho chung.
- [ ] **Step 4: Commit** `feat(drive-ui): chia sẻ tệp vào Kho chung`.

---

### Task S3: Đổi phòng cho nhân viên (Tenant Admin)

**Files:**
- Create: `src/features/tenants/components/TransferEmployeeDepartmentModal.tsx`:
  - chọn phòng đích từ danh sách phòng của tenant (trừ phòng hiện tại và phòng không hoạt động);
  - hiện cảnh báo cố định;
  - bấm xác nhận thì gọi API, rồi hiện kết quả: số tệp và dung lượng đã bàn giao, kèm tên phòng mới.
- Modify: `src/features/tenants/views/TenantDepartmentDetailView.tsx` (plan Spec 2): mỗi dòng nhân viên có nút `"Đổi phòng"`. Thành công thì nạp lại chi tiết phòng.

- [ ] **Step 1:** Cài đặt.
- [ ] **Step 2:** `npm run lint` và `npm run build`. Expected: thành công.
- [ ] **Step 3: Kiểm tay.**
  - Đổi phòng một nhân viên có file và có file liên kết.
  - Ở phòng cũ: file vào Kho chung, file liên kết nằm đúng chỗ.
  - Nhân viên đăng nhập lại thấy kho trống và hạn mức 0.
  - Trang chi tiết phòng mới có nhân viên đó.
- [ ] **Step 4: Commit** `feat(tenant-ui): đổi phòng cho nhân viên`.

---

### Task S4: Kiểm chứng cuối

- [ ] **Step 1:** `npm run lint` và `npm run build`. Expected: 0 lỗi.
- [ ] **Step 2:** Kiểm tay toàn bộ mục 7 của spec trên trình duyệt. Báo mục nào chưa kiểm được.
