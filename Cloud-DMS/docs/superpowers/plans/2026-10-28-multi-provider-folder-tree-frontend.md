# Multi-Provider Folder Tree — Frontend Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Wire up the React frontend (`Cloud-DMS-FE`) to the new multi-provider quota allocation and folder-tree backend endpoints, and add the folder/trash UI for Drive and the Shared Store screen for DepartmentAdmin.

**Architecture:** React 19, Axios client (`src/api/axiosClient.ts`), feature-folder structure (`src/features/<role>/`), Tailwind CSS + Lucide icons matching existing component patterns. No new npm packages without approval.

**Tech Stack:** React 19, TypeScript, Tailwind CSS, Lucide React, Axios

**Spec:** docs/superpowers/specs/2026-10-28-multi-provider-folder-tree-design.md

## Global Constraints

- No new npm packages without explicit approval.
- All UI text / error messages in Vietnamese (tiếng Việt).
- Follow existing component patterns: `ModalWrapper`, `Button`, Tailwind utility classes, Lucide icons.
- Do not show provider names or provider details to Employee or DepartmentAdmin (spec §6.6, §7.6).
- No test framework in FE — verification = `npm run build` (0 errors, 0 TypeScript errors) + manual run-through described in each task.
- Commit messages end with `Co-Authored-By: Claude Sonnet 4.6 <noreply@anthropic.com>`.
- Working directory for all FE tasks: `C:\Users\KayT\Documents\Đồ án\Cloud-DMS-FE`.
- FE branch: `feature/multi-provider-folder-tree` (same branch as BE, already checked out; confirm with `git branch` before any commit).

## Review Focus

- Folder navigation: clicking a folder must update breadcrumb and show only that folder's children (not sibling items).
- Trash view: restore/permanent-delete must not be callable on items whose `TrashedWithFolderId != null` (those are shown read-only with a lock icon).
- Quota allocation list (SystemAdmin): "Cấp thêm" must POST to the add-quota endpoint (not set-total), and "Giảm" to reduce endpoint; amounts in GB → bytes.
- DecideQuotaModal provider selector: must only appear when `request.requesterRole === 'TenantAdmin'`; other roles skip provider selection.
- DepartmentAdmin shared store: must call `DriveKind=DepartmentShared` endpoints, not Personal.

---

### Task FE-1: API layer and TypeScript types

**Files:**
- Modify: `src/api/endpoints.ts` — add folder, trash, and new quota-allocation endpoints
- Create: `src/features/user/types/folder.types.ts` — FolderDto, FolderTreeResponse, TrashItemDto
- Modify: `src/features/system-admin/types/systemAdmin.dto.ts` — add QuotaAllocationPartDto, TenantQuotaAllocationListResponse, AllocateTenantQuotaAddPayload, ReduceTenantQuotaPayload; keep AllocateTenantQuotaPayload for backward compat
- Modify: `src/features/quota/types/quota.types.ts` — add `storageProviderId?: string` to DecideQuotaRequestPayload
- Create: `src/features/user/api/folderApi.ts` — typed wrappers for all folder/trash endpoints
- Modify: `src/features/system-admin/api/systemAdminQueries.ts` — add `getTenantQuotaAllocationsApi`
- Modify: `src/features/system-admin/api/systemAdminCommands.ts` — add `addTenantQuotaApi`, `reduceTenantQuotaApi`

**Interfaces:**
- Produces: all types and API functions consumed by Tasks FE-2 through FE-6.

**Endpoint additions to `API_ENDPOINTS`:**

```typescript
FOLDERS: {
  LIST: (driveKind: string, driveOwnerId: string) =>
    `/folders?driveKind=${driveKind}&driveOwnerId=${driveOwnerId}`,
  CHILDREN: (folderId: string) => `/folders/${folderId}/children`,
  CREATE: '/folders',
  RENAME: (folderId: string) => `/folders/${folderId}/rename`,
  MOVE: (folderId: string) => `/folders/${folderId}/move`,
  TRASH: (folderId: string) => `/folders/${folderId}/trash`,
  RESTORE: (folderId: string) => `/folders/${folderId}/restore`,
  PURGE: (folderId: string) => `/folders/${folderId}`,  // DELETE
  TRASH_LIST: (driveKind: string, driveOwnerId: string) =>
    `/folders/trash?driveKind=${driveKind}&driveOwnerId=${driveOwnerId}`,
  EMPTY_TRASH: (driveKind: string, driveOwnerId: string) =>
    `/folders/trash/empty?driveKind=${driveKind}&driveOwnerId=${driveOwnerId}`,
},
ADMIN_QUOTA_ALLOC: {
  LIST: (tenantId: string) => `/admin/tenants/${tenantId}/quota-allocations`,
  ADD: (tenantId: string) => `/admin/tenants/${tenantId}/quota-allocations`,
  REDUCE: (tenantId: string) => `/admin/tenants/${tenantId}/quota-allocations/reduce`,
},
```

**New types (folder.types.ts):**

```typescript
export interface FolderDto {
  id: string;
  name: string;
  parentFolderId: string | null;
  driveKind: 'Personal' | 'DepartmentShared';
  driveOwnerId: string;
  createdAt: string;
}

export interface BreadcrumbItem {
  id: string;
  name: string;
}

export interface FolderChildrenResponse {
  folders: FolderDto[];
  breadcrumb: BreadcrumbItem[];
}

export interface TrashFolderItem {
  id: string;
  name: string;
  type: 'folder';
  deletedAt: string;
  daysLeft: number;
  trashedWithFolderId: string | null;
}
```

**New types (systemAdmin.dto.ts additions):**

```typescript
export interface QuotaAllocationPartDto {
  allocationId: string;
  storageProviderId: string;
  storageProviderName: string;
  storageProviderType: number;
  grantedBytes: number;
  allocatedToChildrenBytes: number;
  usedBytes: number;
}

export interface TenantQuotaAllocationListResponse {
  tenantId: string;
  parts: QuotaAllocationPartDto[];
  totalGrantedBytes: number;
  totalUsedBytes: number;
}

export interface AllocateTenantQuotaAddPayload {
  storageProviderId: string;
  bytes: number;
}

export interface ReduceTenantQuotaPayload {
  bytes: number;
}
```

- [ ] **Step 1:** Add FOLDERS and ADMIN_QUOTA_ALLOC blocks to `src/api/endpoints.ts`.
- [ ] **Step 2:** Create `src/features/user/types/folder.types.ts` with the types above. Export them from `src/features/user/types/index.ts`.
- [ ] **Step 3:** Add `QuotaAllocationPartDto`, `TenantQuotaAllocationListResponse`, `AllocateTenantQuotaAddPayload`, `ReduceTenantQuotaPayload` to `src/features/system-admin/types/systemAdmin.dto.ts`.
- [ ] **Step 4:** Add `storageProviderId?: string` to `DecideQuotaRequestPayload` in `src/features/quota/types/quota.types.ts`.
- [ ] **Step 5:** Create `src/features/user/api/folderApi.ts` with typed Axios wrappers for every FOLDERS endpoint (getChildren, createFolder, renameFolder, moveFolder, trashFolder, restoreFolder, purgeFolder, getTrash, emptyTrash). Export from `src/features/user/api/index.ts`.
- [ ] **Step 6:** Add `getTenantQuotaAllocationsApi(tenantId)` to `systemAdminQueries.ts`.
- [ ] **Step 7:** Add `addTenantQuotaApi(tenantId, payload)` and `reduceTenantQuotaApi(tenantId, payload)` to `systemAdminCommands.ts`.
- [ ] **Step 8:** `npm run build` in the FE root — 0 TypeScript errors.
- [ ] **Step 9:** Commit `feat(fe): api layer va types cho folder tree va quota allocation`.

---

### Task FE-2: SystemAdmin — per-provider allocation list in AllocateQuotaModal

**Files:**
- Modify: `src/features/system-admin/components/AllocateQuotaModal.tsx`
- Modify: `src/features/system-admin/types/systemAdmin.dto.ts` (already done in FE-1)

**Interfaces:**
- Consumes: `getTenantQuotaAllocationsApi`, `addTenantQuotaApi`, `reduceTenantQuotaApi`, `QuotaAllocationPartDto`, `TenantQuotaAllocationListResponse` (from FE-1).
- Consumes: `getStorageProvidersApi`, `getStorageProviderAvailableQuotaApi` (already exist).

**Behavior:**
- The modal now shows **two sections**:
  1. **"Phân bổ hiện tại"** table — one row per `QuotaAllocationPartDto`: provider name, đã cấp (GB), đã chia (GB), đã dùng (GB), and a "Giảm" button per row.
  2. **"Cấp thêm từ tài khoản mới"** form — provider selector + GB input + "Xác nhận cấp" button (POST add endpoint). This is the existing form, now labeled "Cấp thêm".
- "Giảm" on a row opens an inline input (inside the table row) for bytes to reduce; submits to `reduceTenantQuotaApi`. After success, reload allocations.
- Both actions call `onSuccess(message)` and reload `getTenantQuotaAllocationsApi` result.
- Loading spinners during fetch, error banners on failure.
- Old `currentQuota` single-quota display is removed; replaced by the allocations table.

- [ ] **Step 1:** Add `allocations` state (`QuotaAllocationPartDto[]`), load on open via `getTenantQuotaAllocationsApi`.
- [ ] **Step 2:** Render allocations table (columns: Provider, Đã cấp, Đã chia, Đã dùng, action). Empty state: "Chưa có phân bổ nào." Each row has a "Giảm" button.
- [ ] **Step 3:** Inline reduce form — click "Giảm" expands an input + confirm button in the same row. Submit calls `reduceTenantQuotaApi(tenantId, { bytes: gbInput * GiB })`. On success reload allocations.
- [ ] **Step 4:** Existing provider-selector + GB input form becomes the "Cấp thêm" section below the table. It already calls `addTenantQuotaApi` (was `allocateTenantStorageQuotaApi`). Update the call to use the new `addTenantQuotaApi`.
- [ ] **Step 5:** `npm run build` — 0 errors.
- [ ] **Step 6:** Commit `feat(fe): SystemAdmin hien thi phan bo quota theo tung tai khoan`.

---

### Task FE-3: SystemAdmin — provider selector in DecideQuotaModal

**Files:**
- Modify: `src/features/quota/components/DecideQuotaModal.tsx`
- Modify: `src/features/quota/api/quotaApi.ts` — pass `storageProviderId` in approve payload

**Interfaces:**
- Consumes: `getStorageProvidersApi` (already exists in systemAdminQueries), `StorageProviderItem` (already exists), `storageProviderId` field added to `DecideQuotaRequestPayload` (FE-1).

**Behavior (spec §7.4 "Duyệt yêu cầu quota"):**
- When `request.requesterRole === 'TenantAdmin'` (or equivalent field indicating the requester is a TenantAdmin), show a provider selector above the "Dung lượng duyệt" section.
- Load providers via `getStorageProvidersApi()` when the modal opens with such a request.
- Selected `storageProviderId` is sent in the approve payload. Reject path does not send it.
- For all other requester roles, the modal is unchanged (no provider selector shown).
- If providers fail to load, show inline error and disable approve button.

- [ ] **Step 1:** Add `storageProviderId` state and providers list state to `DecideQuotaModal`.
- [ ] **Step 2:** Load providers only when `request.requesterRole === 'TenantAdmin'` (check the actual field name in `QuotaRequestDto`; use the boolean `isTenantAdminRequest` derived from it).
- [ ] **Step 3:** Render provider selector (same card-per-provider style as `AllocateQuotaModal`) conditionally when `isTenantAdminRequest`.
- [ ] **Step 4:** Pass `storageProviderId` to approve API call. Guard: if `isTenantAdminRequest && !storageProviderId`, show error before submit.
- [ ] **Step 5:** `npm run build` — 0 errors.
- [ ] **Step 6:** Commit `feat(fe): DecideQuotaModal chon tai khoan khi duyet TenantAdmin`.

---

### Task FE-4: Folder-aware DriveView (Personal Drive)

**Files:**
- Modify: `src/features/user/views/DriveView.tsx` — accept and render folder navigation
- Modify: `src/features/user/UserPortal.tsx` — load folder children from backend, maintain folder stack
- Create: `src/features/user/components/FolderBreadcrumb.tsx` — breadcrumb bar
- Create: `src/features/user/components/MoveFolderModal.tsx` — target folder picker for file/folder moves
- Modify: `src/features/user/components/NewFolderModal.tsx` — pass `parentFolderId` to create endpoint

**Interfaces:**
- Consumes: `folderApi` (FE-1): `getChildren`, `createFolder`, `renameFolder`, `moveFolder`, `trashFolder`.
- Consumes: `FolderDto`, `BreadcrumbItem`, `FolderChildrenResponse` (FE-1).

**Behavior:**
- `UserPortal` maintains `currentFolderId: string | null` (null = Drive root).
- When `currentFolderId` changes, call `folderApi.getChildren(folderId)` (or root query when null) to get `{ folders, breadcrumb }`.
- `DriveView` receives `folders: FolderDto[]` as a new prop alongside the existing `items: DriveItem[]`. Folders are rendered first in the list/grid, before files, with a folder icon.
- Clicking a folder row sets `currentFolderId` to that folder's id.
- **Breadcrumb:** `FolderBreadcrumb` renders `["Drive của tôi", ...breadcrumb]`. Clicking any crumb navigates back to that folder (sets `currentFolderId`).
- **Folder actions** (shown in a `...` context menu or hover buttons on each folder row):
  - Đổi tên → inline rename input, calls `renameFolder`.
  - Di chuyển → opens `MoveFolderModal` (tree picker limited to same Drive), calls `moveFolder`.
  - Xoá → calls `trashFolder`. On success removes the folder from local state and shows toast.
- **Create folder:** existing `NewFolderModal` sends `parentFolderId: currentFolderId` in the create payload.
- **Upload:** existing upload flow already sends `folderId` — ensure `currentFolderId` is passed.
- Files are still loaded from the existing `driveApi` file endpoints; only folder listing uses the new `folderApi`.
- No changes to the trash tab — that is Task FE-5.

**MoveFolderModal contract:**
```tsx
interface MoveFolderModalProps {
  isOpen: boolean;
  item: { id: string; name: string; type: 'folder' | 'file' } | null;
  driveKind: 'Personal' | 'DepartmentShared';
  driveOwnerId: string;
  onClose: () => void;
  onMove: (targetFolderId: string | null) => void; // null = move to root
}
```
The modal loads root folders then lets user expand subtrees. Disable the item itself and its descendants.

- [ ] **Step 1:** Create `FolderBreadcrumb.tsx` — props: `crumbs: BreadcrumbItem[], onNavigate: (id: string | null) => void`. Render "Drive của tôi" as root crumb (id null), then rest. Export from `src/features/user/components/index.ts`.
- [ ] **Step 2:** Add folder state to `UserPortal`: `currentFolderId`, `folders: FolderDto[]`, `breadcrumb: BreadcrumbItem[]`. Load on mount and whenever `currentFolderId` changes.
- [ ] **Step 3:** Pass `folders`, `breadcrumb`, `onNavigate`, `onRenameFolder`, `onMoveFolder`, `onTrashFolder` into `DriveView`.
- [ ] **Step 4:** Update `DriveView` to render folders first in the item list (grid/list mode), with folder icon, folder name, and action menu (rename, move, trash). Wrap the existing items list to also include folders.
- [ ] **Step 5:** Add `FolderBreadcrumb` above the file/folder list in `DriveView`.
- [ ] **Step 6:** Create `MoveFolderModal.tsx` — loads folder tree lazily on expand, calls `onMove` on confirm. Export.
- [ ] **Step 7:** Update `NewFolderModal` to accept `parentFolderId?: string | null` and include it in the POST body.
- [ ] **Step 8:** `npm run build` — 0 errors.
- [ ] **Step 9:** Commit `feat(fe): folder navigation va breadcrumb trong DriveView`.

---

### Task FE-5: DriveTrashView (folder + file trash for Personal Drive)

**Files:**
- Create: `src/features/user/views/DriveTrashView.tsx`
- Modify: `src/features/user/UserPortal.tsx` — route/tab to `DriveTrashView` when `activeFilter === 'trash'`
- Modify: `src/features/user/views/DriveView.tsx` — remove inline trash rendering (it was driven by `trashItems` prop); trash now lives in `DriveTrashView`

**Interfaces:**
- Consumes: `folderApi.getTrash`, `folderApi.restoreFolder`, `folderApi.purgeFolder`, `folderApi.emptyTrash` (FE-1).
- Consumes: existing file trash API (already in `driveApi`).
- Consumes: `TrashFolderItem` (FE-1).

**Behavior:**
- `DriveTrashView` has a unified list of trashed folders + trashed files (`DriveItem` with `trashed=true`).
- Each row shows: icon, name, "Xoá lúc" date, "Còn lại X ngày", and actions.
- Items where `trashedWithFolderId !== null` show a lock icon and tooltip "Bị xoá theo thư mục cha" — no individual action buttons.
- Top-level items (trashedWithFolderId null): "Khôi phục" and "Xoá vĩnh viễn" buttons.
- "Dọn sạch thùng rác" button at top calls `emptyTrash` then reloads.
- Confirmation dialog before "Xoá vĩnh viễn" and "Dọn sạch" (use existing `ConfirmDialog`).
- Load both folder trash and file trash on mount; merge and sort by `deletedAt` desc.
- `UserPortal` switches between `DriveView` (with folder nav) and `DriveTrashView` based on `activeFilter === 'trash'`.

- [ ] **Step 1:** Create `DriveTrashView.tsx` — props: `driveKind`, `driveOwnerId`. Fetch folder trash and file trash on mount.
- [ ] **Step 2:** Render unified list sorted by `deletedAt` desc. Folders (FolderTrashItem) and files (DriveItem) merged by a common display shape `{ id, name, type, deletedAt, daysLeft, lockedByParent }`.
- [ ] **Step 3:** Row actions: locked rows = no buttons + lock icon. Free rows = Khôi phục + Xoá vĩnh viễn.
- [ ] **Step 4:** "Dọn sạch" button + ConfirmDialog → `folderApi.emptyTrash` then file-trash empty (existing API) then reload.
- [ ] **Step 5:** Wire into `UserPortal`: when `activeFilter === 'trash'`, render `DriveTrashView` instead of `DriveView`.
- [ ] **Step 6:** Remove the old inline trash rendering from `DriveView` (the section that used `trashItems` prop). Remove those props from `DriveViewProps`.
- [ ] **Step 7:** `npm run build` — 0 errors.
- [ ] **Step 8:** Commit `feat(fe): DriveTrashView thung rac thu muc va tap tin`.

---

### Task FE-6: DepartmentAdmin — shared quota row + shared store screen

**Files:**
- Modify: `src/features/department-admin/views/DepartmentQuotaView.tsx` — add "Kho chung phòng" row to the quota table
- Modify: `src/features/department-admin/components/EditQuotaModal.tsx` — support `ownerId='shared'` meaning shared store
- Modify: `src/features/department-admin/DepartmentAdminPortal.tsx` — add "Kho chung" nav tab
- Create: `src/features/department-admin/views/SharedStoreView.tsx` — full DriveView + DriveTrashView for DepartmentShared drive
- Modify: `src/features/department-admin/api/departmentApi.ts` — add `setSharedStoreQuotaApi`
- Modify: `src/api/endpoints.ts` — add `DEPARTMENT.SHARED_QUOTA` endpoint

**Interfaces:**
- Consumes: `FolderDto`, `FolderChildrenResponse`, `folderApi` (FE-1) — with `driveKind='DepartmentShared'`.
- Consumes: `DriveTrashView`, `FolderBreadcrumb`, `MoveFolderModal` (FE-4, FE-5).
- Produces: `SharedStoreView` reusing the same folder-tree components with `driveKind='DepartmentShared'` and `driveOwnerId=departmentId`.

**Behavior:**
- **DepartmentQuotaView** already shows one row per employee. Add one more row at the top (or bottom) for "Kho chung phòng" with its quota/used values and an "Sửa" button.
- "Sửa" button for kho chung opens `EditQuotaModal` with `userId='shared'` convention; the modal calls `setSharedStoreQuotaApi(departmentId, newBytes)` instead of the per-user endpoint.
- **SharedStoreView:** reuses `FolderBreadcrumb`, the folder+file rendering logic from FE-4, and `DriveTrashView` from FE-5, but with `driveKind='DepartmentShared'` and `driveOwnerId=departmentContext.departmentId`.
- Nav tab "Kho chung" added in `DepartmentAdminPortal` sidebar; clicking it renders `SharedStoreView`.
- `DEPARTMENT.SHARED_QUOTA = (deptId: string) => \`/department/${deptId}/quota/shared\``.
- No provider names shown anywhere in DepartmentAdmin UI.

- [ ] **Step 1:** Add `DEPARTMENT.SHARED_QUOTA` to `API_ENDPOINTS` in `endpoints.ts`.
- [ ] **Step 2:** Add `setSharedStoreQuotaApi(deptId, quotaBytes)` to `departmentApi.ts`.
- [ ] **Step 3:** Update `DepartmentQuotaView` to fetch shared-store quota summary and render a "Kho chung phòng" row. The fetch uses existing department-level quota API or a new `GET /department/{id}/quota/shared` endpoint — use the same structure as the per-user rows.
- [ ] **Step 4:** In `EditQuotaModal`, detect `userId === 'shared'` and call `setSharedStoreQuotaApi` instead of per-user quota API.
- [ ] **Step 5:** Create `SharedStoreView.tsx` — composes `FolderBreadcrumb` + folder+file list (same pattern as FE-4 but for `DepartmentShared`) + a "Thùng rác" tab that renders `DriveTrashView` with `driveKind='DepartmentShared'`. Export from `views/index.ts`.
- [ ] **Step 6:** Add "Kho chung" nav item to `DepartmentAdminPortal` sidebar (after existing nav items). When active, render `SharedStoreView`.
- [ ] **Step 7:** `npm run build` — 0 errors.
- [ ] **Step 8:** Commit `feat(fe): DepartmentAdmin kho chung phong va chia quota cho kho chung`.
