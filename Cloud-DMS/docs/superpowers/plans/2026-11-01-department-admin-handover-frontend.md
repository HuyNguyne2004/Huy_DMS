# Frontend: Bàn giao Trưởng phòng — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Frontend phần bàn giao TP gồm:
- nhận diện thư mục `[Bàn giao]` chờ xác nhận và có nút "Xác nhận tiếp nhận";
- nhân viên xem và tải Kho chung (chỉ đọc);
- modal offboard và bổ nhiệm mô tả đúng hành vi mới;
- màn hình quota phòng hiển thị 4 phần.

**Architecture:** Gọi API theo hợp đồng ở cuối plan backend. Danh sách thư mục và file lấy từ `GET api/drive/children`. Không thêm thư viện.

**Tech Stack:** React + TypeScript + Vite + Tailwind, axios (`apiClient`), `lucide-react`.

**Spec:** `Cloud-DMS/docs/superpowers/specs/2026-11-01-department-admin-handover-design.md` (mục 8).
**Plan backend:** `Cloud-DMS/docs/superpowers/plans/2026-11-01-department-admin-handover-backend.md`. Làm sau khi backend Task 2, 7, 9 và 10 đã xong.

## Global Constraints

- Repo `Cloud-DMS-FE`, đang ở branch `feature/quota-reduce-below-usage`, có thay đổi chưa commit trong `dist/`. Executor hỏi chủ dự án nên tạo branch mới `feature/department-admin-handover` từ branch nào, và xử lý `dist/` thế nào.
- Commit: theo câu trả lời của chủ dự án ở plan backend. Message kết thúc bằng `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- Repo không có test tự động. Kiểm chứng gồm:
  - `npm run lint` (tức `tsc --noEmit`): 0 lỗi;
  - `npm run build`: thành công;
  - kiểm tay trên trình duyệt theo bước cuối mỗi task (skill `run` nếu có).
- Chuỗi hiển thị bằng tiếng Việt. Giữ phong cách Tailwind và `lucide-react` của các màn hình hiện có.
- **Chuỗi cố định:**
  - Nút: `"Xác nhận tiếp nhận"`.
  - Nội dung hộp xác nhận: `"Toàn bộ thư mục và tệp trong thư mục bàn giao sẽ được chuyển ra 'Tài liệu của tôi'. Thao tác này không thể hoàn tác."`
  - Nhãn thư mục: `"Chờ xác nhận"`.
  - Banner chỉ đọc trong `[Bàn giao]`: `"Thư mục bàn giao chưa được xác nhận. Bạn chỉ có thể xem và tải tệp."`
  - Banner chỉ đọc ở Kho chung của nhân viên: `"Bạn chỉ có quyền xem và tải tệp trong Kho chung."`

## Review Focus

1. Đang ở **trong thư mục con** của `[Bàn giao]` (không phải chính nó): mọi nút sửa, upload và tạo thư mục vẫn ẩn, nhờ dựa vào `isReadOnly` của API chứ không dựa vào tên thư mục.
2. **Nhân viên chưa có `departmentId`** (tài khoản lỗi dữ liệu): mục "Kho chung" không hiện, không gọi API với `departmentId` rỗng.
3. **Xác nhận thất bại** (mạng lỗi hoặc backend trả lỗi): hiện thông báo lỗi từ backend, thư mục vẫn còn, nút bấm lại được.
4. Kết quả offboard ở kịch bản **tạm giữ** có `handoverFolderId = null`: modal không hiện dòng "Thư mục bàn giao" rỗng.
5. **Phòng chưa có Kho chung** hoặc breakdown trả về 0: màn hình quota không chia cho 0 và không hiện `NaN`.

---

### Task F1: Lớp API và kiểu dữ liệu

**Files:**
- Modify: `src/api/endpoints.ts`
  - thêm `DRIVE.CHILDREN = '/drive/children'`;
  - thêm `FOLDERS.CONFIRM_HANDOVER(id) = /folders/${id}/confirm-handover`;
  - thêm `DEPARTMENT.QUOTA_BREAKDOWN(deptId) = /department/${deptId}/quota/breakdown` (đặt cạnh `SHARED_QUOTA`).
- Modify: `src/features/user/types/folder.types.ts`:
  - `FolderDto` thêm `isPendingHandover?: boolean`;
  - `FolderChildrenResponse` thêm `files?: DriveFileDto[]` và `isReadOnly?: boolean`.
- Modify: `src/features/user/api/folderApi.ts`:
  - `getRoot(driveKind, driveOwnerId)` và `getChildren(folderId)` chuyển sang gọi `DRIVE.CHILDREN` với `drive=personal|shared`, `departmentId`, `folderId`;
  - thêm `getDriveChildren(drive: 'personal' | 'shared', opts: { departmentId?: string; folderId?: string | null })`;
  - thêm `confirmHandover(folderId): Promise<{ movedFolders: number; movedFiles: number; totalBytes: number }>`.
- Modify: `src/features/tenants/api/tenantCommands.ts`: `OffboardDepartmentAdminResult` theo DTO ở backend Task 5:
  - `handoverFolderId` và `handoverFolderName` thành nullable;
  - thêm `sharedFolderId`, `sharedFilesCount`, `sharedBytes`, `quotaToNewLeadBytes`, `quotaToSharedBytes`;
  - bỏ `reclaimedQuotaBytes`.
- Modify: `src/features/tenants/types/tenantUser.dto.ts`: thêm `quotaToNewLeadBytes`.
- Modify: `src/features/department-admin/api/departmentApi.ts`: thêm `getQuotaBreakdown(deptId)`.
- Modify: `src/features/user/api/driveApi.ts`: thêm `renameFile(fileId: string, name: string)`, gọi `PATCH /files/${fileId}` với body `{ name }`.

- [ ] **Step 1: Kiểm tra trước khi đổi.** Chạy backend, gọi `GET /api/folders/root?...` và xác nhận nhận 404 (backend hiện không có route này). Nếu **không** phải 404, dừng lại và báo chủ dự án, không đổi `getRoot` / `getChildren`.
- [ ] **Step 2:** Sửa các file trên.
- [ ] **Step 3:** `npm run lint`. Expected: 0 lỗi. Sửa mọi chỗ dùng `reclaimedQuotaBytes` theo lỗi biên dịch.
- [ ] **Step 4: Commit** `feat(api): API drive children, xác nhận bàn giao, phân rã quota`.

---

### Task F2: "Tài liệu của tôi" — thư mục bàn giao và xác nhận tiếp nhận

**Files:**
- Modify: `src/features/user/views/DriveView.tsx`
  - thêm prop `isReadOnly?: boolean` và `onConfirmHandover?: (folderId: string) => Promise<void>`;
  - thư mục có `isPendingHandover` hiện nhãn `"Chờ xác nhận"` và nút `"Xác nhận tiếp nhận"`;
  - khi `isReadOnly`: ẩn upload, tạo thư mục, đổi tên, di chuyển, xoá, chia sẻ; hiện banner chỉ đọc. Vẫn giữ xem trước và tải.
- Modify: `src/features/user/UserPortal.tsx`:
  - lưu `isReadOnly` từ response folder;
  - truyền `onConfirmHandover`. Hàm này mở hộp xác nhận, gọi `folderApi.confirmHandover`, rồi nạp lại gốc và hiện thông báo thành công `"Đã tiếp nhận bàn giao."`.
- Modify: `src/features/department-admin/views/SharedStoreView.tsx` và nơi TP xem "Tài liệu & Upload" (`DepartmentFilesView.tsx`): truyền cùng hai prop để TP thấy và xác nhận được `[Bàn giao]` trong drive cá nhân.

- [ ] **Step 1:** Cài đặt. Hộp xác nhận dùng modal hoặc confirm hiện có trong codebase (tìm mẫu "không thể hoàn tác"), không dùng `window.confirm` nếu đã có modal sẵn.
- [ ] **Step 2:** `npm run lint` và `npm run build`. Expected: thành công.
- [ ] **Step 3: Kiểm tay.** Dùng dữ liệu sau backend Task 5:
  - đăng nhập TP mới, thấy `[Bàn giao] …` có nhãn "Chờ xác nhận";
  - vào thư mục con thì không thấy nút sửa nào;
  - bấm "Xác nhận tiếp nhận" → xác nhận → nội dung ra gốc, thư mục biến mất;
  - tắt backend rồi bấm lại thì thấy thông báo lỗi.
- [ ] **Step 4: Commit** `feat(drive-ui): xác nhận tiếp nhận thư mục bàn giao`.

---

### Task F2b: Đổi tên file

**Files:**
- Modify: `src/features/user/views/DriveView.tsx`: menu file thêm `"Đổi tên"` qua prop mới `onRenameFile?: (fileId: string, newName: string) => Promise<void>`. Ẩn khi `isReadOnly`.
- Modify: `src/features/user/UserPortal.tsx`, `src/features/department-admin/views/SharedStoreView.tsx`, `DepartmentFilesView.tsx`: truyền `onRenameFile`. Hàm gọi `driveApi.renameFile` rồi nạp lại danh sách. Lỗi thì hiện thông báo lỗi từ backend.

- [ ] **Step 1:** Hộp nhập tên dùng lại hộp đổi tên thư mục đang có trong `DriveView`, điền sẵn tên hiện tại. Khi mở, chọn sẵn phần trước dấu `.` cuối cùng; file không có đuôi thì chọn toàn bộ.
- [ ] **Step 2:** `npm run lint` và `npm run build`. Expected: thành công.
- [ ] **Step 3: Kiểm tay.**
  - Đổi tên file ở "Tài liệu của tôi" và ở Kho chung (TP): danh sách hiện tên mới.
  - Nhập tên rỗng thì thấy lỗi `"Tên tệp không hợp lệ."`.
  - Trong `[Bàn giao]` chưa xác nhận, và ở Kho chung của nhân viên, không có nút "Đổi tên".
- [ ] **Step 4: Commit** `feat(drive-ui): đổi tên tệp`.

---

### Task F3: Nhân viên xem Kho chung (chỉ đọc)

**Files:**
- Modify: `src/layouts/Sidebar.tsx`: menu nhân viên thêm `{ id: 'shared-store', label: 'Kho chung', icon: FolderOpen }` ngay sau mục tài liệu, **chỉ khi** user có `departmentId`.
- Modify: `src/features/user/types/user.types.ts`: `UserNavTab` thêm `'shared-store'`.
- Modify: `src/features/user/UserPortal.tsx`: `activeNav === 'shared-store'` thì `setActiveTab('shared-store')`, và render view mới.
- Create: `src/features/user/views/EmployeeSharedStoreView.tsx`:
  - nạp bằng `folderApi.getDriveChildren('shared', { departmentId, folderId })`;
  - dùng lại `DriveView` với `isReadOnly` (luôn `true`) và `driveKind="DepartmentShared"`;
  - chỉ truyền handler xem trước và tải; điều hướng thư mục bằng breadcrumb từ response;
  - hiện banner chỉ đọc của Kho chung.

- [ ] **Step 1:** Cài đặt.
- [ ] **Step 2:** `npm run lint` và `npm run build`. Expected: thành công.
- [ ] **Step 3: Kiểm tay.**
  - Nhân viên thấy mục "Kho chung" và thư mục `[Chia sẻ từ] …` sau offboard.
  - Mở được thư mục con, xem trước và tải được file.
  - Không có nút upload, sửa, xoá.
  - Nhân viên phòng khác không thấy file của phòng này.
- [ ] **Step 4: Commit** `feat(employee): xem Kho chung phòng mình ở chế độ chỉ đọc`.

---

### Task F4: Modal offboard và bổ nhiệm

**Files:**
- Modify: `src/features/tenants/components/OffboardDepartmentAdminModal.tsx`
- Modify: `src/features/tenants/components/AssignVacantDepartmentLeadModal.tsx`

- [ ] **Step 1: Sửa nội dung mô tả** trước khi xác nhận, mỗi ý một dòng:
  - `"Tệp cá nhân chưa chia sẻ sẽ vào thư mục [Bàn giao] trong 'Tài liệu của tôi' của người tiếp nhận."`
  - `"Tệp đã chia sẻ sẽ vào Kho chung, giữ nguyên thư mục cha."`
  - `"Hạn mức cá nhân chuyển cho người tiếp nhận; phần của tệp đã chia sẻ chuyển sang Kho chung."`
  - `"Kho chung hiện có giữ nguyên."`
  - Kịch bản tạm giữ thay dòng đầu bằng `"Tệp cá nhân chưa chia sẻ được giữ riêng cho tới khi bổ nhiệm Trưởng phòng mới."`
- [ ] **Step 2: Sửa màn hình kết quả.**
  - Hiện số tệp và dung lượng của từng nhóm, cùng `quotaToNewLeadBytes` và `quotaToSharedBytes` (định dạng bằng hàm format byte có sẵn).
  - Ẩn dòng "Thư mục bàn giao" khi `handoverFolderId` null.
  - Modal bổ nhiệm hiện `quotaToNewLeadBytes`.
- [ ] **Step 3:** `npm run lint` và `npm run build`. Expected: thành công.
- [ ] **Step 4: Kiểm tay** cả 3 kịch bản offboard và 2 hình thức bổ nhiệm.
- [ ] **Step 5: Commit** `feat(tenant-ui): mô tả và kết quả bàn giao TP theo luồng mới`.

---

### Task F5: Màn hình quota phòng — 4 phần

**Files:**
- Modify: `src/features/department-admin/views/DepartmentQuotaView.tsx`

- [ ] **Step 1:** Thêm khối "Phân bổ quota phòng" dùng `getQuotaBreakdown(deptId)`:
  - một thanh ngang chia 4 màu cho Trưởng phòng / Nhân viên / Kho chung / Còn trống, kèm chú thích và số GB;
  - `totalBytes == 0` thì hiện `"Phòng chưa được cấp hạn mức."` thay cho thanh.
  - Nạp lại sau khi cấp quota Kho chung hoặc quota nhân viên thành công.
- [ ] **Step 2:** `npm run lint` và `npm run build`. Expected: thành công.
- [ ] **Step 3: Kiểm tay** với dữ liệu ở backend Task 10: thấy `2 / 2 / 5 / 1 GB`.
- [ ] **Step 4: Commit** `feat(dept-quota-ui): hiển thị 4 phần của quota phòng`.

---

### Task F6: Kiểm chứng cuối

- [ ] **Step 1:** `npm run lint` và `npm run build`. Expected: 0 lỗi.
- [ ] **Step 2:** Đi một vòng đầy đủ trên trình duyệt:
  - Tenant Admin offboard TP (thăng chức nhân viên);
  - TP mới thấy `[Bàn giao]`, xác nhận tiếp nhận;
  - TP mới tạo được nhân viên mới;
  - nhân viên mới thấy "Kho chung" chỉ đọc có `[Chia sẻ từ] …`.
- [ ] **Step 3:** Báo kết quả từng bước, ghi rõ bước nào chưa kiểm được.
