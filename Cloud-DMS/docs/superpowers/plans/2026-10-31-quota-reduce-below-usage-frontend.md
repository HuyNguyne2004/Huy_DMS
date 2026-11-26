# Frontend: Thông báo xem lại được, dung lượng còn tải lên được, dung lượng thật của kho lưu trữ — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:**
- Ngăn kéo thông báo (chuông) hiển thị thông báo thật từ backend, xem lại được sau khi tải lại trang, đánh dấu đã đọc.
- Màn hình quota của người dùng và Kho chung hiển thị dung lượng **thực sự còn tải lên được**.
- Màn hình kho lưu trữ của SystemAdmin hiển thị dung lượng thật, tách phần dùng ngoài hệ thống.

**Architecture:**
- React 19 + Axios (`src/api/axiosClient.ts`; interceptor trả `response.data`, tức object `Result`, nên đọc theo mẫu `res?.value ?? res?.data ?? res`).
- Cấu trúc thư mục theo feature `src/features/<tên>/`.
- Trạng thái thông báo đặt trong `TenantContext` (nơi đang giữ `notificationCount` giả).

**Tech Stack:** React 19, TypeScript, Tailwind CSS, Lucide React, Axios.

**Spec:** `docs/superpowers/specs/2026-10-31-quota-reduce-below-usage-design.md` (mục 2.6, 4.5, 5 / D.4).
**Hợp đồng API:** phần "Hợp đồng API" của `docs/superpowers/plans/2026-10-31-quota-reduce-below-usage-backend.md`. Plan này chỉ chạy được **sau** Task 5, 6, 9, 10 của plan backend.

## Global Constraints

- Không thêm npm package mới.
- Mọi chữ trên giao diện bằng tiếng Việt.
- Theo pattern component hiện có (Tailwind utility class, icon Lucide, `ModalWrapper`, `Button`).
- **Không** hiển thị tên/loại tài khoản lưu trữ cho Employee hoặc DepartmentAdmin (mục 6.6 spec 10-28).
- FE không có framework test. Verification = `npm run lint` (`tsc --noEmit`, 0 lỗi) + `npm run build` (0 lỗi) + chạy thử thủ công như mô tả trong từng task.
- Thư mục làm việc: `C:\Users\KayT\Documents\Đồ án\Cloud-DMS-FE`.
- **Branch:** tạo `feature/quota-reduce-below-usage` từ branch hiện tại `feature/multi-provider-folder-tree`. Kiểm `git status` trước.
- **Commit:** hỏi chủ dự án một lần trước Task FE-1 (như plan backend). Commit message kết thúc bằng `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- **Upload phiên bản mới:** FE hiện không có giao diện thay phiên bản, nên không thêm nút "Lưu thành tệp mới". Lỗi từ backend đã chứa gợi ý đó.

## Review Focus

1. **Token hết hạn khi đang tự làm mới số chưa đọc:** việc gọi `unread-count` định kỳ không được kích hoạt vòng lặp refresh/đăng xuất. Dừng định kỳ khi `authUser` null, và không gọi khi chưa đăng nhập. Kiểm ở FE-2 Step 4.
2. **Danh sách rỗng:** ngăn kéo hiển thị "Chưa có thông báo nào.", không hiển thị lại dữ liệu mẫu cũ. Kiểm ở FE-2.
3. **Tiêu đề hoặc nội dung rất dài** (nội dung tối đa 2000 ký tự): hiển thị xuống dòng, không tràn ngang ngăn kéo. Kiểm ở FE-2.
4. **`uploadableBytes` thiếu** (backend cũ hoặc lỗi): dùng `availableBytes` thay thế, không hiển thị `NaN`. Kiểm ở FE-3.
5. **Kho lưu trữ có `totalCapacityBytes = 0`** (chưa đọc được dung lượng): hiển thị "Chưa xác định", không chia cho 0. Kiểm ở FE-4.

---

### Task FE-1: Lớp API và kiểu dữ liệu thông báo

**Files:**
- Modify: `src/api/endpoints.ts`: thêm khối `NOTIFICATIONS`
- Create: `src/features/notifications/types/notification.types.ts`
- Create: `src/features/notifications/api/notificationApi.ts`
- Create: `src/features/notifications/index.ts` (export cả hai)

**Interfaces:**
- Produces:
```ts
// endpoints.ts
NOTIFICATIONS: {
  LIST: (pageNumber: number, pageSize: number) => `/notifications?pageNumber=${pageNumber}&pageSize=${pageSize}`,
  UNREAD_COUNT: '/notifications/unread-count',
  READ: (id: string) => `/notifications/${id}/read`,
  READ_ALL: '/notifications/read-all',
},

// notification.types.ts
export type NotificationType = 'General' | 'QuotaRequest' | 'QuotaLocked' | 'QuotaUnlocked' | 'StorageProviderAlert';
export interface NotificationDto { id: string; title: string; content: string; type: NotificationType;
  isRead: boolean; createdAt: string; readAt?: string | null; }
export interface NotificationPage { items: NotificationDto[]; totalCount: number; pageNumber: number;
  pageSize: number; hasNextPage: boolean; }

// notificationApi.ts
export const notificationApi: {
  list(pageNumber?: number, pageSize?: number): Promise<NotificationPage>;   // mặc định 1, 20
  unreadCount(): Promise<number>;
  markRead(id: string): Promise<void>;
  markAllRead(): Promise<number>;
};
```
- Đọc response theo mẫu `res?.value ?? res?.data ?? res`, như `driveApi.ts:438`.

- [ ] **Step 1: Thêm endpoint, kiểu và API theo Interfaces.**
- [ ] **Step 2:** `npm run lint`. Expected: 0 lỗi.
- [ ] **Step 3: Commit** `feat(notifications): lớp API thông báo`

---

### Task FE-2: Ngăn kéo thông báo và chuông dùng dữ liệu thật

**Files:**
- Modify: `src/context/TenantContext.tsx`: thay `notificationCount` giả (dòng 130) và `clearNotifications` (dòng 449–452)
- Modify: `src/layouts/NotificationDrawer.tsx`: bỏ mảng mẫu (dòng 17–39)
- Modify: `src/layouts/MainLayout.tsx` (dòng 44–47, 171, 181–185)

**Interfaces:**
- Consumes: `notificationApi`, `NotificationDto` (FE-1).
- Produces (giá trị mới trong `TenantContext`; xoá `clearNotifications`):
```ts
notificationCount: number;                     // số chưa đọc thật
notifications: NotificationDto[];
notificationsLoading: boolean;
notificationsHasMore: boolean;
refreshNotifications(): Promise<void>;         // tải lại trang 1 + số chưa đọc
loadMoreNotifications(): Promise<void>;
markNotificationRead(id: string): Promise<void>;
markAllNotificationsRead(): Promise<void>;
```
- `NotificationDrawer` props:
```ts
{ isOpen: boolean; onClose(): void; items: NotificationDto[]; isLoading: boolean; hasMore: boolean;
  onLoadMore(): void; onItemClick(id: string): void; onMarkAllRead(): void; }
```

**Hành vi:**
- **Số chưa đọc:**
  - khi `authUser` có giá trị: gọi `unreadCount()` ngay, rồi mỗi **60 giây** (`setInterval`);
  - `authUser` null hoặc unmount thì dừng;
  - lỗi gọi API thì giữ số cũ, không toast.
- **Mở ngăn kéo:** `refreshNotifications()`.
- **Bấm một thông báo chưa đọc:** `markNotificationRead`. Cập nhật lạc quan `isRead = true`, giảm số chưa đọc.
- **Nút "Đánh dấu tất cả đã đọc"** (thay chữ nút xoá hiện có): gọi `markAllNotificationsRead`, toast `Đã đánh dấu tất cả là đã đọc.`. Không xoá phần tử nào khỏi danh sách.
- **Nút "Xem thêm"** khi `hasMore`.
- **Hiển thị:**
  - icon theo `type`: `QuotaLocked` → `AlertCircle` màu đỏ; `QuotaUnlocked` → `CheckCircle2` màu xanh; còn lại → `Info`;
  - chưa đọc: nền nhấn nhẹ + chấm tròn;
  - thời gian: `new Date(createdAt).toLocaleString('vi-VN')`;
  - nội dung: `whitespace-pre-line break-words`;
  - danh sách rỗng: `Chưa có thông báo nào.`

- [ ] **Step 1: Sửa `TenantContext` theo Interfaces.**
- [ ] **Step 2: Sửa `NotificationDrawer` và `MainLayout`.**
- [ ] **Step 3:** `npm run lint` và `npm run build`. Expected: 0 lỗi.
- [ ] **Step 4: Chạy thử** (backend đã xong Task 6 và 11; `npm run dev`):
  - Trưởng phòng giảm quota một nhân viên xuống dưới mức đã dùng;
  - đăng nhập nhân viên đó: chuông có số 1 trong vòng 60 giây; mở ngăn kéo thấy thông báo "Đã tạm khoá tải lên: dung lượng cá nhân" có icon đỏ;
  - bấm vào: số về 0;
  - tải lại trang: thông báo vẫn còn, đã đọc;
  - đăng xuất: tab Network không còn gọi `unread-count`;
  - người dùng chưa có thông báo nào: thấy `Chưa có thông báo nào.`
- [ ] **Step 5: Commit** `feat(notifications): ngăn kéo thông báo dùng dữ liệu thật`

---

### Task FE-3: Hiển thị dung lượng còn tải lên được

**Files:**
- Modify: `src/features/user/types/user.types.ts` (`PersonalStorageQuotaDto` thêm `uploadableBytes?: number`)
- Modify: `src/features/user/views/StorageView.tsx` (khoảng dòng 108–111 và thẻ hiển thị ở dòng ~240)
- Modify: `src/features/user/UserPortal.tsx` (dòng ~109, nếu nơi này hiển thị số còn lại)
- Modify: `src/features/department-admin/api/departmentApi.ts` (`getSharedStoreQuotaApi`, kiểu trả về thêm `uploadableBytes?: number`)
- Modify: `src/features/department-admin/views/DepartmentQuotaView.tsx` (khu Kho chung)

**Interfaces:**
- Consumes: `uploadableBytes` từ `GET /users/me/quota` và `GET /department/{deptId}/quota/shared`.

**Hành vi:**
- Thẻ "còn lại" đổi nhãn thành `Còn có thể tải lên` và hiển thị `uploadableBytes ?? availableBytes`.
- Khi `uploadableBytes === 0` và `usedBytes >= quotaBytes`: hiển thị dòng nhỏ màu đỏ `Đã vượt hạn mức — hãy xoá hẳn tệp (kể cả trong thùng rác) để tải lên lại.`
- Khi `uploadableBytes === 0` và `usedBytes < quotaBytes`: hiển thị `Phòng hiện không còn chỗ trống để tải lên. Trưởng phòng đã được thông báo.`
- Không hiển thị tên kho lưu trữ.

- [ ] **Step 1: Sửa kiểu và các view.**
- [ ] **Step 2:** `npm run lint`, `npm run build`. Expected: 0 lỗi.
- [ ] **Step 3: Chạy thử:**
  - nhân viên có quota 10GB đã dùng 4GB nhưng phòng chỉ còn 1GB chỗ: màn hình Lưu trữ hiển thị `Còn có thể tải lên` 1 GB;
  - giảm quota xuống dưới mức đã dùng: hiện 0 B kèm dòng đỏ;
  - upload bị từ chối hiển thị đúng thông báo lỗi của backend trong toast.
- [ ] **Step 4: Commit** `feat(quota): hiển thị dung lượng còn có thể tải lên`

---

### Task FE-4: Dung lượng thật trên màn hình kho lưu trữ của SystemAdmin

**Files:**
- Modify: `src/features/system-admin/types/systemAdmin.dto.ts` (`StorageProviderItem`, dòng 115–133: thêm `externalUsedBytes?`, `systemUsedBytes?`, `availableToGrantBytes?`)
- Modify: `src/features/system-admin/api/systemAdminQueries.ts` (mapping quanh dòng 182–194)
- Modify: `src/features/system-admin/views/StorageProvidersView.tsx` (quanh dòng 122)

**Hành vi:** mỗi thẻ kho lưu trữ hiển thị 6 dòng (dùng `formatBytes` hiện có):

| Nhãn | Giá trị |
|---|---|
| `Tổng dung lượng thật` | `totalCapacityBytes` (bằng 0 thì hiển thị `Chưa xác định`) |
| `Dùng ngoài hệ thống` | `externalUsedBytes` |
| `Dùng bởi hệ thống` | `systemUsedBytes` |
| `Đã cấp cho tổ chức` | `allocatedToTenantsBytes` |
| `Còn cấp được` | `availableToGrantBytes` |
| `Cập nhật lần cuối` | `lastSyncAt` theo `toLocaleString('vi-VN')`, thiếu thì `—` |

Thanh phần trăm sử dụng tính trên `externalUsedBytes + systemUsedBytes`. Bỏ qua thanh khi tổng bằng 0.

- [ ] **Step 1: Sửa kiểu, mapping, view.**
- [ ] **Step 2:** `npm run lint`, `npm run build`. Expected: 0 lỗi.
- [ ] **Step 3: Chạy thử:**
  - SystemAdmin mở màn hình kho lưu trữ: thấy đủ 6 dòng;
  - kết nối một tài khoản đã có sẵn dữ liệu: `Dùng ngoài hệ thống` khác 0 và `Còn cấp được` = tổng − dùng ngoài − đã cấp.
- [ ] **Step 4: Commit** `feat(storage): hiển thị dung lượng thật của kho lưu trữ cho SystemAdmin`
