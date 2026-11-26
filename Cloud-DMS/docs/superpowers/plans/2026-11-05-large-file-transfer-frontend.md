# Frontend: Truyền file dung lượng lớn — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Người dùng upload và tải về được file đến 250 GiB ngay trên trình duyệt. Upload chia phần, tải tiếp được sau khi rớt mạng hay tải lại trang, và tải về không nạp file vào RAM tab. File ≤ 100 MiB vẫn đi đường zip như cũ.

**Architecture:**
- Phần logic nằm trong `src/services/upload/large/`, dưới dạng các module TypeScript **không import gì** (nhận phụ thuộc qua tham số). Nhờ vậy test được bằng `node` theo đúng mẫu `tests/storage-compression.mjs`, tức `ts.transpileModule` + `vm`.
- `LargeFileUploader` là bộ máy upload.
- `uploadRouting` quyết định đường đi.
- `resumeStore` lưu phiên vào IndexedDB.
- Giao diện là một context quản lý upload toàn cục cùng vài component.
- Tải về dùng `download-link` rồi để trình duyệt tự tải.

**Tech Stack:** React 19 + TypeScript + Vite, axios, `lucide-react`, Web Crypto (`crypto.subtle`), IndexedDB, Web Locks API. Không thêm thư viện.

**Spec:** `Cloud-DMS/docs/superpowers/specs/2026-11-05-large-file-transfer-design.md`.
**Phụ thuộc:** plan `2026-11-05-large-file-transfer-backend.md`. Dùng bảng "Hợp đồng API cho frontend" ở cuối plan đó. Các task F3 trở đi cần backend Task 5–8 đã xong để kiểm tay.

**Nhánh:** tạo `feature/large-file-transfer` từ `feature/department-admin-handover` (đã chứa `main` mới nhất).

## Global Constraints

- `LARGE_FILE_THRESHOLD_BYTES = 104857600`. File đúng 104857600 byte đi đường zip, 104857601 byte đi đường file lớn.
- Nhiều file hoặc thư mục: dùng đường zip (một gói) khi tổng ≤ 104857600 **và** số file ≤ 1000. Ngược lại dùng đường cây thư mục (từng file một), tối đa **3 file upload cùng lúc**.
- Thử lại một phần: tối đa 5 lần, chờ 1s, 2s, 4s, 8s, 16s. Vẫn lỗi thì chuyển trạng thái `paused` (không huỷ phiên).
- Heartbeat mỗi 60 giây khi đang gửi.
- Không có lời gọi `arrayBuffer()`/`blob` trên **toàn file** ở đường file lớn. Chỉ đọc theo `file.slice(start, end)`.
- Dấu nhận dạng file = SHA-256 của (1 MiB đầu ‖ 1 MiB cuối), dạng hex.
- Thư mục trùng tên: thử `X`, `X (1)`, `X (2)`… tối đa 100 lần.
- **Chuỗi cố định** (giữ nguyên văn):
  - Trạng thái: `"Đang gửi"`, `"Tạm dừng"`, `"Đang hoàn tất"`, `"Xong"`, `"Lỗi"`, `"Tạm dừng – nhà cung cấp tạm từ chối"`.
  - Mục `"Upload đang dở"`. Nút `"Tạm dừng"`, `"Tiếp tục"`, `"Huỷ"`, `"Tiếp tục (chọn lại file)"`.
  - Chọn sai file: `"Đây không phải file đang upload dở"`.
  - Đang mở ở tab khác: `"Tệp này đang được upload ở một tab khác."`
  - Hộp xác nhận: `"Tệp này quá lớn để quét virus. Hệ thống đã chặn các loại tệp thực thi, nhưng không thể đảm bảo tệp an toàn. Chỉ mở nếu bạn tin người gửi."`, nút `"Tôi hiểu, tải về"` và `"Huỷ"`.
  - Tổ chức tắt tải: `"Tổ chức của bạn không cho phép tải tệp chưa được quét virus."`
  - Nhãn file: `"Quá lớn để quét virus"`.
  - Công tắc: `"Cho phép tải tệp quá lớn để quét virus (kèm cảnh báo)"`.
  - Rời trang giữa lô: `"Còn N tệp chưa được upload, nếu rời trang các tệp này sẽ không được upload."` (N là số).
- **Kiểm chứng:** `npx tsc --noEmit -p tsconfig.check.json` (tạo ở Task F1). File này loại `TenantStorageView.tsx`, vốn đang lỗi cú pháp sẵn trên `main` và không được dùng. Mốc ban đầu là **14** lỗi có sẵn của `main`. Mỗi task phải giữ số lỗi ≤ 14 và **không có lỗi trong file mình sửa**. Thêm vào đó: `npm run build` thành công, chạy các test `node tests/*.mjs` liên quan.
- Mọi truy cập IndexedDB và `navigator.locks` bọc trong `try/catch`. Không có thì vẫn chạy được (chỉ mất tính năng nhớ phiên hoặc khoá tab).
- Commit message kết thúc bằng `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.

## Review Focus

1. **File bị sửa giữa lúc tạm dừng và tải tiếp** (cùng tên và kích thước, khác `lastModified` hoặc khác nội dung đầu/cuối): từ chối với `"Đây không phải file đang upload dở"`, không gửi byte nào. Test thêm ở F4.
2. **Cùng một phiên được tiếp tục ở hai tab:** tab thứ hai hiện `"Tệp này đang được upload ở một tab khác."` và không gửi. Test thêm ở F4.
3. **Một phần đã lên S3 nhưng mất phản hồi** (lỗi mạng sau khi gửi xong): gửi lại đúng phần đó, tiến độ không bị cộng hai lần. Lúc hoàn tất, server dùng `ListParts` nên không sai. Test thêm ở F3.
4. **Máy ngủ làm link ký sẵn hết hạn** (S3 trả 403 `Request has expired`): xin link mới và gửi lại, **không** tính vào 5 lần thử. Test thêm ở F3.
5. **Thư mục vừa có file > 100 MiB, vừa có file nhỏ, vừa có thư mục con rỗng:**
   - Thư mục con rỗng vẫn được tạo.
   - File nhỏ đi đường zip dạng `file`.
   - File lớn đi đường file lớn.
   - Tất cả hiện trong một danh sách tiến trình.

   Test thêm ở F1 (kế hoạch) và F6.

---

### Task F1: Module phân luồng, chữ ký file, đặt tên thư mục, cấu hình kiểm tra kiểu

**Files:**
- Create: `src/services/upload/large/uploadRouting.ts`
- Create: `src/services/upload/large/fileSignature.ts`
- Create: `src/services/upload/large/folderNaming.ts`
- Create: `tsconfig.check.json`: `{ "extends": "./tsconfig.json", "include": ["src"], "exclude": ["src/features/tenants/views/TenantStorageView.tsx"] }`
- Test: `tests/large-upload-routing.mjs`

**Interfaces:**
- Produces:
  - `export const LARGE_FILE_THRESHOLD_BYTES = 104857600;`
  - `export interface SelectedEntry { size: number; relativePath: string }`. `relativePath` là `webkitRelativePath || name`.
  - `export type UploadPlan`:
    - `{ mode: 'zip-single' }`
    - `| { mode: 'large-single' }`
    - `| { mode: 'zip-package' }`
    - `| { mode: 'tree'; root: string | null; folders: string[]; items: { index: number; relativePath: string; route: 'zip-file' | 'large' }[] }`
  - `export function planUpload(entries: SelectedEntry[], directories?: string[]): UploadPlan`. Trong `folders`, thư mục cha luôn đứng trước thư mục con.
  - `export function detectBlockedSignature(head: Uint8Array): string | null`. Cùng các nhóm và dấu hiệu như bảng ở backend plan Task 9. Riêng MSI phía FE chỉ cần `D0 CF 11 E0…` + đuôi `.msi`, vì lớp phía server mới là lớp quyết định.
  - `export function folderNameCandidate(base: string, attempt: number): string`: `attempt 0 → "X"`, `1 → "X (1)"`.

- [ ] **Step 1: Viết test thất bại** `tests/large-upload-routing.mjs`, theo mẫu nạp module của `tests/storage-compression.mjs`:
  - `planUpload([{size:104857600,relativePath:'a.mp4'}]).mode === 'zip-single'`
  - `planUpload([{size:104857601,relativePath:'a.mp4'}]).mode === 'large-single'`
  - Hai file tổng 100 MiB ⇒ `'zip-package'`. 1001 file nhỏ ⇒ `'tree'`.
  - Review Focus 5: entries `[{size:200*2**20, relativePath:'P/big.mov'}, {size:10, relativePath:'P/a/x.txt'}]`, `directories ['P/empty']` ⇒
    - `mode === 'tree'`, `root === 'P'`;
    - `folders` chứa `'P'`, `'P/a'`, `'P/empty'`, và `'P'` đứng trước `'P/a'`;
    - route của `big.mov` là `'large'`, của `x.txt` là `'zip-file'`.
  - `detectBlockedSignature(Uint8Array.of(0x4d,0x5a,0,0)) === 'PE'`. Header MP4 ⇒ `null`.
  - `folderNameCandidate('Dự án', 2) === 'Dự án (2)'`.
- [ ] **Step 2: Chạy test, kỳ vọng FAIL.** `node tests/large-upload-routing.mjs`. Expected: lỗi đọc file module.
- [ ] **Step 3: Hiện thực** 3 module (không có câu `import` nào).
- [ ] **Step 4: Chạy test, kỳ vọng PASS.** Chạy `npx tsc --noEmit -p tsconfig.check.json`: ≤ 14 lỗi, không lỗi trong file mới.
- [ ] **Step 5: Commit** `feat(upload): phan luong file lon, soi chu ky file, dat ten thu muc`.

---

### Task F2: Lớp gọi API file lớn

**Files:**
- Modify: `src/api/endpoints.ts`. Thêm trong `FILES`:
  - `UPLOAD_SESSION(id)`, `UPLOAD_SESSION_HEARTBEAT(id)`, `UPLOAD_SESSION_RESUME(id)`, `UPLOAD_SESSIONS_PENDING`
  - `DOWNLOAD_LINK(id)`
  - `TENANT_UNSCANNED_DOWNLOAD(tenantId)` (đặt trong `TENANTS`)
- Create: `src/services/upload/large/largeUploadApi.ts`: các hàm bọc axios, kiểu đúng hợp đồng API của backend plan.
- Modify: `src/features/user/types/drive.types.ts`: `DriveItem` thêm `scanStatus?: 'Pending' | 'Clean' | 'Infected' | 'Failed' | 'TooLargeToScan' | null`. Sửa các chỗ ánh xạ DTO → `DriveItem` (`driveApi`, `folderApi`, `fileApi`) để điền `scanStatus`.

**Interfaces:**
- Produces (từ `largeUploadApi.ts`):
  - `beginLargeSession(req: BeginLargeRequest, idempotencyKey: string, signal?: AbortSignal): Promise<LargeSession>`
  - `presignPart(sessionId: string, partNumber: number, checksumSha256: string | null, signal?): Promise<{ url: string; expiresAt: string }>`
  - `heartbeat(sessionId: string, uploadedBytes: number): Promise<{ expiresAt: string }>`
  - `getSession(sessionId: string): Promise<UploadSessionStatus>`
  - `listPendingSessions(): Promise<UploadSessionStatus[]>`
  - `resumeSession(sessionId: string): Promise<{ directUploadUrl: string | null; partSizeBytes: number; protocol: string; maxConcurrency: number }>`
  - `completeSession(sessionId: string): Promise<{ fileId: string; documentVersion: number }>`
  - `abortSession(sessionId: string): Promise<void>`
  - `createDownloadLink(fileId: string, acknowledgeUnscanned: boolean): Promise<{ url: string; expiresAt: string; mode: 'direct' | 'proxied' }>`
  - `export class ApiCodeError extends Error { code: string; status: number; retryAfterSeconds?: number }`. Mọi hàm trên ném `ApiCodeError` khi body lỗi có `code`.
  - Kiểu `LargeSession` và `UploadSessionStatus` có đúng các trường camelCase của `MultipartUploadSessionDto` và `UploadSessionStatusDto`.

- [ ] **Step 1: Hiện thực.** Phần này là lớp bọc mỏng, không có logic riêng để TDD. Test của F3 sẽ dùng chung kiểu qua transport giả.
- [ ] **Step 2: Kiểm tra kiểu.** `npx tsc --noEmit -p tsconfig.check.json`: ≤ 14 lỗi, không lỗi trong file đã sửa.
- [ ] **Step 3: Commit** `feat(upload): lop goi API phien upload file lon va link tai`.

---

### Task F3: Bộ máy upload `LargeFileUploader`

**Files:**
- Create: `src/services/upload/large/LargeFileUploader.ts` (không import, nhận `transport` qua constructor)
- Create: `src/services/upload/large/createTransport.ts`: dựng `LargeUploadTransport` thật từ `largeUploadApi.ts` + `fetch` + `crypto.subtle`
- Test: `tests/large-file-uploader.mjs`

**Interfaces:**
- Produces:
  - `export interface LargeUploadTransport`:
    - `begin(): Promise<LargeSession>`
    - `presign(partNumber: number, sha256: string | null): Promise<string>`
    - `putPart(url: string, body: Blob, headers: Record<string, string>, signal: AbortSignal): Promise<{ status: number; etag: string | null }>`
    - `putChunk(url: string, body: Blob, contentRange: string, signal: AbortSignal): Promise<{ status: number; rangeHeader: string | null; retryAfter: number | null }>`
    - `queryOffset(url: string, total: number): Promise<number>`: Google dùng `PUT` rỗng `bytes */total` rồi đọc `Range`, OneDrive dùng `GET` `nextExpectedRanges`. Trả số byte đã nhận.
    - `status(): Promise<UploadSessionStatus>`
    - `heartbeat(uploaded: number): Promise<void>`
    - `complete(): Promise<{ fileId: string; documentVersion: number }>`
    - `abort(): Promise<void>`
    - `sha256Base64(blob: Blob): Promise<string>`
    - `sleep(ms: number): Promise<void>`
    - `now(): number`
  - `export type UploadState = 'sending' | 'paused' | 'provider-limited' | 'completing' | 'done' | 'error' | 'cancelled'`
  - `export class LargeFileUploader`:
    - `constructor(file: Blob & { size: number }, session: LargeSession, transport: LargeUploadTransport, onEvent: (e: UploadEvent) => void)`
    - `start(): Promise<void>`
    - `pause(): void`
    - `resume(): Promise<void>`
    - `cancel(): Promise<void>`
    - `get uploadedBytes(): number`
  - `export type UploadEvent = { type: 'progress'; uploaded: number; total: number; bytesPerSecond: number } | { type: 'state'; state: UploadState; error?: { code: string; message: string } }`

**Hành vi:**
- **S3:**
  - Trước tiên gọi `status()` để lấy `completedPartNumbers`, rồi bỏ qua các phần đó (giúp tải tiếp và chống cộng hai lần).
  - Chạy tối đa `session.maxConcurrency` phần cùng lúc. Mỗi phần: `slice` → `sha256Base64` → `presign` → `putPart` với header `x-amz-checksum-sha256`.
  - Tiến độ chỉ cộng khi phần **thành công lần đầu**: theo dõi bằng `Set<number>` các phần đã xong.
- **Google/OneDrive:** `queryOffset` → gửi tuần tự từ offset. Gặp lỗi mạng hay 5xx thì `queryOffset` lại.
- **Thử lại:** tối đa 5 lần, chờ 1s, 2s, 4s, 8s, 16s. Riêng 403 có body chứa `Request has expired` hoặc `AccessDenied` lúc link đã quá `expiresAt` thì xin link mới, không tính lượt (Review Focus 4).
- **Lỗi đặc biệt:**
  - 429/503 hoặc `ApiCodeError.code === 'PROVIDER_LIMITED'` ⇒ state `provider-limited`, chờ `retryAfter` nếu có.
  - `UPLOAD_SESSION_EXPIRED` ⇒ state `error` với code đó.
- **Hoàn tất:** đủ byte thì state `completing` → `complete()` → `done`. `BLOCKED_FILE_TYPE` hay `UPLOAD_OBJECT_MISMATCH` ⇒ `error`.
- **Heartbeat:** mỗi 60 giây khi `sending` (dùng `now()` để test được).

- [ ] **Step 1: Viết test thất bại** `tests/large-file-uploader.mjs`. Dùng transport giả ghi lại lời gọi, `sleep` chạy ngay, file là `Blob` 10 phần × 8 MiB nhỏ hoá (test dùng `partSizeBytes = 8`, file 80 byte):
  - `s3_uploadsAllPartsWithChecksumThenCompletes`: 10 lần `putPart`, mỗi lần có header checksum; gọi `complete` 1 lần; state cuối `done`.
  - `s3_neverExceedsConcurrency`: đếm số `putPart` đang chạy, tối đa 4.
  - `s3_skipsPartsReportedCompletedByServer`: `status()` trả `[1,2,3]` ⇒ chỉ gửi 4..10, tiến độ khởi đầu là 24.
  - `s3_lostResponseRetry_countsProgressOnce` (Review Focus 3): phần 5 lần đầu ném lỗi mạng, lần hai OK ⇒ `uploaded` cuối = 80.
  - `s3_expiredUrl_refreshesWithoutConsumingRetry` (Review Focus 4): phần 2 trả 403 hết hạn 6 lần liên tiếp rồi OK ⇒ vẫn `done`, `presign(2)` được gọi 7 lần.
  - `s3_fiveFailures_pausesNotAborts`: phần 3 lỗi 6 lần ⇒ state `paused`, **không** gọi `abort`.
  - `resumable_queriesOffsetAndContinues`: `queryOffset` trả 40 ⇒ `putChunk` đầu tiên có `Content-Range: bytes 40-47/80`.
  - `providerLimited_setsStateAndHonorsRetryAfter`.
  - `heartbeat_sentEvery60s`.
  - `cancel_callsAbort`.
- [ ] **Step 2: Chạy test, kỳ vọng FAIL.** `node tests/large-file-uploader.mjs`.
- [ ] **Step 3: Hiện thực `LargeFileUploader.ts`** theo phần Hành vi, rồi `createTransport.ts`. `createTransport` không cần test bằng node (đã có kiểm tay ở F9).
- [ ] **Step 4: Chạy test, kỳ vọng PASS.** Kiểm tra kiểu ≤ 14 lỗi.
- [ ] **Step 5: Commit** `feat(upload): bo may upload file lon chia phan, song song, thu lai, tam dung`.

---

### Task F4: Nhớ phiên, đối chiếu file khi tải tiếp, khoá giữa các tab

**Files:**
- Create: `src/services/upload/large/resumeMatch.ts` (thuần, không import)
- Create: `src/services/upload/large/resumeStore.ts`: IndexedDB `cloud-dms-uploads`, store `sessions`, khoá `sessionId`
- Create: `src/services/upload/large/tabLock.ts`
- Test: `tests/large-upload-resume.mjs`

**Interfaces:**
- Produces:
  - `export interface SavedSession { sessionId: string; fileName: string; size: number; lastModified: number; partSizeBytes: number; fingerprint: string; folderId: string | null; savedAt: number }`
  - `export async function fingerprintFile(file: Blob, sha256Hex: (b: Blob) => Promise<string>): Promise<string>`: SHA-256 của `slice(0, 1 MiB)` nối `slice(size - 1 MiB)`. File < 2 MiB thì băm toàn bộ.
  - `export function matchesSaved(saved: SavedSession, candidate: { name: string; size: number; lastModified: number }, candidateFingerprint: string): boolean`
  - `resumeStore`:
    - `saveSession(s: SavedSession): Promise<void>`
    - `getSession(id: string): Promise<SavedSession | null>`
    - `listSessions(): Promise<SavedSession[]>`
    - `removeSession(id: string): Promise<void>`

    Mọi hàm đều bọc lỗi và trả rỗng/null khi IndexedDB không dùng được.
  - `tabLock`: `withSessionLock(sessionId: string, run: () => Promise<void>, onBusy: () => void): Promise<void>`. Dùng `navigator.locks.request('upload-' + id, { ifAvailable: true }, …)`. Không có Web Locks thì chạy luôn.

- [ ] **Step 1: Viết test thất bại** `tests/large-upload-resume.mjs`:
  - `matches_whenAllEqual`.
  - `rejects_differentLastModified` (Review Focus 1).
  - `rejects_differentFingerprintSameSizeAndDate` (Review Focus 1).
  - `rejects_differentSize`.
  - `fingerprint_usesHeadAndTail`: hai Blob 3 MiB chỉ khác byte ở giữa ⇒ cùng dấu. Khác byte cuối ⇒ khác dấu.
  - `tabLock_secondHolderGetsBusy` (Review Focus 2): giả lập `navigator.locks` trong vm. Lần `withSessionLock` thứ hai khi lần một chưa xong gọi `onBusy`, không gọi `run`.
- [ ] **Step 2: Chạy test, kỳ vọng FAIL.** `node tests/large-upload-resume.mjs`.
- [ ] **Step 3: Hiện thực** 3 module.
- [ ] **Step 4: Chạy test, kỳ vọng PASS.** Kiểm tra kiểu ≤ 14 lỗi.
- [ ] **Step 5: Commit** `feat(upload): nho phien upload, doi chieu file, khoa giua cac tab`.

---

### Task F5: Quản lý upload toàn cục và giao diện tiến trình

**Files:**
- Create: `src/services/upload/large/UploadManagerContext.tsx`: React context giữ danh sách `UploadTask` và chạy `LargeFileUploader`, `withSessionLock`, `resumeStore`.
- Create: `src/components/upload/LargeUploadPanel.tsx`: bảng tiến trình.
- Create: `src/components/upload/PendingUploadsSection.tsx`: mục "Upload đang dở".
- Modify: nơi bọc app (`src/App.tsx` hoặc layout chính) để thêm `UploadManagerProvider` và đặt `LargeUploadPanel` cố định góc dưới.
- Modify: `src/features/user/UserPortal.tsx`: hiện `PendingUploadsSection` ở đầu tab `documents` khi có phiên dở.

**Interfaces:**
- Consumes: `LargeFileUploader`, `createTransport` (F3); `resumeStore`, `fingerprintFile`, `matchesSaved`, `withSessionLock` (F4); `largeUploadApi` (F2).
- Produces:
  - `useUploadManager(): { tasks: UploadTask[]; enqueueLarge(file: File, target: UploadTarget): Promise<string>; pause(id: string): void; resume(id: string): Promise<void>; cancel(id: string): Promise<void>; resumeWithFile(sessionId: string, file: File): Promise<void>; pendingRemote: UploadSessionStatus[]; refreshPending(): Promise<void>; onFileCompleted(cb: (fileId: string, target: UploadTarget) => void): () => void }`
  - `export interface UploadTarget { folderId: string | null; drive?: 'personal' | 'shared'; departmentId?: string; replaceFileId?: string }`
  - `export interface UploadTask { id: string; fileName: string; size: number; uploaded: number; bytesPerSecond: number; state: UploadState; error?: { code: string; message: string } }`

**Hành vi giao diện:**
- Mỗi dòng của `LargeUploadPanel` hiện tên, kích thước (`formatBytes` có sẵn trong `driveApi`), %, tốc độ, thời gian còn lại, nhãn trạng thái theo chuỗi cố định, và các nút `"Tạm dừng"`/`"Tiếp tục"`/`"Huỷ"` theo trạng thái.
- Trạng thái `provider-limited` dùng nhãn `"Tạm dừng – nhà cung cấp tạm từ chối"`.
- `PendingUploadsSection`:
  - Mỗi dòng có tên, tiến độ, hạn chót (`absoluteExpiresAt` hoặc `expiresAt`, lấy cái sớm hơn), nút `"Tiếp tục (chọn lại file)"` (mở `<input type="file">`) và nút `"Huỷ"`.
  - Chọn sai file thì hiện `"Đây không phải file đang upload dở"`.
  - Đang mở ở tab khác thì hiện `"Tệp này đang được upload ở một tab khác."`
- `beforeunload` được đăng ký khi có task `sending`/`completing`, hoặc lô cây thư mục còn file chưa bắt đầu (F6 cung cấp số N). Dùng chuỗi cố định.
- Khi task `done`: xoá bản ghi `resumeStore` và gọi các callback `onFileCompleted`, để màn hình đang mở tự nạp lại danh sách.

- [ ] **Step 1: Hiện thực** context và 2 component. Logic có thể test đã nằm ở F3/F4. Phần này là nối dây và giao diện.
- [ ] **Step 2: Kiểm tra kiểu** ≤ 14 lỗi, sau đó chạy `npm run build`. Expected: build thành công.
- [ ] **Step 3: Kiểm tay** với backend chạy local và MinIO (cấu hình `Upload:LargeFileThresholdBytes` nhỏ, ví dụ 1048576, để thử nhanh bằng file 20 MiB):
  - upload, tạm dừng, tiếp tục, huỷ;
  - tải lại trang giữa chừng rồi tiếp tục bằng cách chọn lại file;
  - chọn sai file;
  - mở 2 tab.

  Ghi kết quả vào mô tả commit.
- [ ] **Step 4: Commit** `feat(upload): quan ly upload toan cuc, bang tien trinh, muc upload dang do`.

---

### Task F6: Nối mọi điểm vào upload qua bộ phân luồng, upload cây thư mục

**Files:**
- Create: `src/services/upload/large/uploadSelection.ts`: hàm `uploadSelection(files: File[], directories: string[], target: UploadTarget, deps: UploadSelectionDeps): Promise<UploadSelectionResult>`, trong đó `deps` gồm `uploadZip` (đường zip hiện có), `enqueueLarge` (F5), `createFolder` (`folderApi`/`driveApi.createFolder`), `reportPendingCount(n: number)`.
- Modify (thay lời gọi upload trực tiếp bằng `uploadSelection`):
  - `src/features/user/UserPortal.tsx` (`handleUploadFiles`, `handleUploadDirectFiles`)
  - `src/features/department-admin/views/SharedStoreView.tsx` (dòng ~163, ~173)
  - `src/features/department-admin/views/DepartmentFilesView.tsx` (dòng ~543–595)
  - `src/features/department-admin/views/DepartmentStorageReportView.tsx` (dòng ~365)
  - `src/features/tenants/api/fileApi.ts` (`uploadTenantFilesApi`, `uploadDirectTenantFilesApi`): giữ chữ ký cũ, bên trong chuyển sang đường zip cho file nhỏ, và ném lỗi rõ ràng nếu bị gọi trực tiếp với file > ngưỡng, để không còn đường nào gửi file lớn qua `/files/upload`.
- Test: `tests/large-upload-selection.mjs` (nạp `uploadSelection.ts` và `uploadRouting.ts` bằng vm; `deps` giả)

**Hành vi `uploadSelection`:**
- Gọi `planUpload`.
  - `zip-single` / `zip-package` ⇒ `deps.uploadZip(files, directories, target)`.
  - `large-single` ⇒ `deps.enqueueLarge(file, target)`.
- **Trước mỗi lần `enqueueLarge`** (cả `large-single` lẫn mục `large` trong cây): đọc `file.slice(0, 65536)` và gọi `detectBlockedSignature`. Bị chặn thì **không** mở phiên, mục đó nhận lỗi `{ code: "BLOCKED_FILE_TYPE", message: "Loại tệp này không được phép tải lên." }`, các mục khác vẫn chạy. Việc đọc dùng `deps.readHead(file): Promise<Uint8Array>` để test được.
- `tree`:
  1. Tạo thư mục gốc bằng `createFolder`, thử `folderNameCandidate(root, 0..99)`. Chỉ khi lỗi trùng tên mới thử tên tiếp. Lỗi khác thì dừng và báo lỗi.
  2. Tạo lần lượt `folders` (cha trước con) và ghi map `relativePath → folderId`.
  3. Upload các mục với tối đa 3 mục cùng lúc: `zip-file` gọi `uploadZip([file], [], {folderId})`, `large` gọi `enqueueLarge`.
  4. Gọi `reportPendingCount` mỗi khi số mục chưa bắt đầu thay đổi.

- [ ] **Step 1: Viết test thất bại** `tests/large-upload-selection.mjs`:
  - `single_large_goesToEnqueue`.
  - `large_exeSignature_blockedBeforeSession` (`readHead` trả `4D 5A…` ⇒ `enqueueLarge` không được gọi, kết quả có `BLOCKED_FILE_TYPE`).
  - `tree_mixedFolder_createsEmptySubfolderAndRoutesEach` (Review Focus 5).
  - `tree_rootNameTaken_usesSuffix1` (`createFolder` ném lỗi trùng tên ở lần đầu).
  - `tree_nonDuplicateError_stops`.
  - `tree_maxThreeConcurrent`.
  - `tree_reportsPendingCountDownToZero`.
- [ ] **Step 2: Chạy test, kỳ vọng FAIL.** `node tests/large-upload-selection.mjs`.
- [ ] **Step 3: Hiện thực** `uploadSelection.ts`, rồi thay ở các file trong danh sách. Sau khi thay, chạy `grep -rn "FILES.UPLOAD\b\|'/files/upload'" src`: chỉ còn lời gọi trong nhánh file nhỏ của `fileApi.ts`.
- [ ] **Step 4: Chạy test, kỳ vọng PASS.** Kiểm tra kiểu ≤ 14 lỗi, `npm run build`, và chạy lại `node tests/storage-compression.mjs` (đường zip không đổi).
- [ ] **Step 5: Commit** `feat(upload): moi diem vao upload di qua bo phan luong, upload cay thu muc lon`.

---

### Task F7: Tải về qua `download-link`, hộp xác nhận, nhãn "Quá lớn để quét virus"

**Files:**
- Create: `src/components/feedback/UnscannedDownloadDialog.tsx`: hiện chuỗi cố định, nút `"Tôi hiểu, tải về"` / `"Huỷ"`. Dựng theo kiểu `ConfirmDialog` có sẵn.
- Create: `src/services/download/linkDownload.ts`: `downloadViaLink(fileId: string, opts: { confirmUnscanned: () => Promise<boolean> }): Promise<void>`.
  - Gọi `createDownloadLink(fileId, false)`. Gặp `UNSCANNED_ACK_REQUIRED` thì gọi `confirmUnscanned()`, đồng ý thì gọi lại với `true`.
  - Có link thì tạo thẻ `<a href={url}>` (không đặt `download` vì khác domain), gắn vào `document.body`, `click()`, rồi gỡ.
  - `UNSCANNED_DOWNLOAD_DISABLED` ⇒ ném lỗi kèm chuỗi cố định. `TOO_MANY_DOWNLOADS` ⇒ ném lỗi `"Bạn đang tải quá nhiều tệp cùng lúc, vui lòng thử lại sau."`
- Modify: `src/features/user/api/driveApi.ts` `downloadFile(fileId, fileName, archiveKind?)`:
  - `archiveKind === null` ⇒ `downloadViaLink`.
  - Có `archiveKind` ⇒ cách cũ.
  - `undefined` ⇒ thử `downloadViaLink`, gặp lỗi `USE_PACKAGE_DOWNLOAD` thì quay về cách cũ.

  Sửa tương tự `downloadTenantFileApi` trong `fileApi.ts`. Cập nhật các chỗ gọi đang có `DriveItem` để truyền `item.archiveKind`: `UserPortal`, `EmployeeSharedStoreView`, `InterimManagementPanel`, `DocumentDetailsModal`, `DepartmentFilesView`, `DepartmentStorageReportView`, `DepartmentExpiringFilesTable`, `StorageView`.
- Modify: `src/features/user/views/DriveView.tsx` và bảng file ở `DepartmentFilesView`, `SharedStoreView`, `EmployeeSharedStoreView`:
  - `scanStatus === 'TooLargeToScan'` thì hiện nhãn `"Quá lớn để quét virus"` (biểu tượng `ShieldAlert`).
  - Khi tổ chức đã tắt tải (biết qua lỗi 403 lần đầu, lưu trong state màn hình), nút tải bị vô hiệu kèm chú thích là chuỗi cố định.
- Test: `tests/link-download.mjs`

**Phụ thuộc backend:** Task 11 (gồm quy tắc `USE_PACKAGE_DOWNLOAD` cho file đường zip).

- [ ] **Step 1: Viết test thất bại** `tests/link-download.mjs` (vm; `createDownloadLink` và `document` giả):
  - `clean_clicksLinkOnce`.
  - `unscanned_asksConfirmThenRetriesWithAck`.
  - `unscanned_userCancels_noClick`.
  - `policyDisabled_throwsFixedMessage`.
  - `packageFile_fallsBackToLegacy`.
- [ ] **Step 2: Chạy test, kỳ vọng FAIL.** `node tests/link-download.mjs`.
- [ ] **Step 3: Hiện thực.** Muốn test được bằng vm thì `linkDownload.ts` nhận `createDownloadLink` và `document` qua tham số thứ hai (giá trị mặc định là bản thật). Hoặc tách phần thuần thành `linkDownloadCore.ts`.
- [ ] **Step 4: Chạy test, kỳ vọng PASS.** Kiểm tra kiểu ≤ 14 lỗi. `npm run build`. Kiểm tay: tải một file > ngưỡng trên S3 (trình quản lý tải của trình duyệt hiện, tab không tăng RAM theo file) và trên Google (đi `proxied`).
- [ ] **Step 5: Commit** `feat(download): tai file lon qua link truc tiep, xac nhan tep chua quet virus`.

---

### Task F8: Công tắc của tổ chức trong cài đặt Tenant Admin

**Files:**
- Modify: `src/features/tenants/views/TenantSettingsView.tsx`: thêm công tắc với nhãn cố định. Đọc giá trị từ `GET tenants/{tenantId}/settings`, ghi bằng `PUT tenants/{tenantId}/settings/unscanned-download` với `{ allow }`.
- Modify: `src/features/tenants/api/tenantCommands.ts`: `setUnscannedDownloadPolicy(tenantId: string, allow: boolean): Promise<void>`.

- [ ] **Step 1: Hiện thực.** Bật/tắt thì hiện toast thành công hay lỗi theo cách màn hình đang dùng.
- [ ] **Step 2: Kiểm tra kiểu** ≤ 14 lỗi, `npm run build`.
- [ ] **Step 3: Kiểm tay:** tắt công tắc ⇒ tải file `TooLargeToScan` bị chặn với chuỗi cố định, file vẫn hiện trong danh sách. Bật lại ⇒ tải được sau khi xác nhận.
- [ ] **Step 4: Commit** `feat(tenant-ui): cong tac cho phep tai tep chua quet virus`.

---

### Task F9: Nghiệm thu theo tiêu chí của spec

Không viết code. Chạy các tiêu chí 1–10 ở spec mục 7 với backend và frontend của hai nhánh `feature/large-file-transfer`.

- [ ] **Step 1:** Chuẩn bị theo spec mục 8:
  - MinIO local;
  - tài khoản Google Drive/OneDrive **dùng để thử**, trống ≥ 25 GiB. Không có thì thu nhỏ file Google/OneDrive xuống 2 GiB và ghi rõ trong báo cáo;
  - cấu hình ngưỡng về đúng mặc định 100 MiB.
- [ ] **Step 2:** Chạy tiêu chí 1–9. Đo RAM tiến trình API bằng `dotnet-counters monitor --process-id <pid> System.Runtime`. Ghi số đo lúc nghỉ và lúc cao nhất.
- [ ] **Step 3:** Tiêu chí 10:
  - `dotnet test` toàn bộ `tests/CleanArchCqrs.Tests`, `tests/CloudDms.UnitTests`, `tests/CloudDms.SecurityTests`;
  - `node tests/*.mjs` của FE.

  Expected: tất cả PASS, không có test cũ nào đổi kỳ vọng.
- [ ] **Step 4:** Ghi báo cáo `Cloud-DMS/docs/large-file-transfer-acceptance-YYYY-MM-DD.md` (bảng tiêu chí, kết quả, số đo, những gì đã thu nhỏ), rồi commit `docs: bao cao nghiem thu truyen file lon`.
