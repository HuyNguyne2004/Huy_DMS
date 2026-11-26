# Plan 3 — Frontend nối với Auth service qua Kong — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `Cloud-DMS-FE` đăng nhập, giữ phiên và gọi API qua Kong cùng origin, access token chỉ nằm trong RAM, refresh qua cookie HttpOnly + CSRF, hồ sơ và vai trò lấy từ `GET /api/me`.

**Architecture:** Một module `authClient` (port từ `clients/browser/auth-client.js` của nhánh SSO, viết lại bằng TypeScript, nhận phụ thuộc qua tham số để test) là nơi duy nhất giữ access token. Axios chỉ hỏi token từ module này và gọi `refresh` khi gặp 401. `AuthContext` khởi động phiên bằng `bootstrap()` rồi nạp `/api/me`. Mọi URL là tương đối (`/api`) vì Kong phục vụ cả FE lẫn API ở `https://localhost:8443`.

**Tech Stack:** React 19, Vite 8, TypeScript 5.7, axios 1.7. Test theo kiểu sẵn có của repo: `node tests/<tên>.mjs` (transpile TS bằng `typescript` rồi chạy trong `vm`), không thêm framework test.

**Spec:** `docs/superpowers/specs/2026-11-08-sso-auth-port-design.md` (mục 2 "thất bại", 5, 6 Google, 7.5). Phụ thuộc Plan 2: `docs/superpowers/plans/2026-11-10-sso-auth-port-gateway-dev.md` (Kong ở `https://localhost:8443`, route `/` → Vite `host.docker.internal:3000`).

**Nhánh FE:** tạo `feature/auth-kong-client` từ HEAD hiện tại `feature/department-admin-handover`. Nhánh này đã chứa trọn `feature/large-file-transfer` (0 commit thiếu) và đã gộp `origin/main`, nên thoả yêu cầu nhánh nền ở spec 7.5. Push `feature/large-file-transfer` lên remote đã có (`origin/feature/large-file-transfer`).

## Global Constraints

- Token (access hoặc refresh) không được nằm ở `localStorage`, `sessionStorage`, IndexedDB hay URL. Ngoại lệ duy nhất là vé tải file.
- Refresh token chỉ ở cookie `__Secure-cloud-dms-refresh` (HttpOnly, Secure, SameSite=Lax, Path `/api/auth`) do Auth đặt; FE không đọc được và không gửi trong body.
- `POST /api/auth/{login,refresh,logout,invitations/validate,invitations/accept}` phải gửi `X-CSRF-TOKEN` lấy từ `GET /api/auth/csrf` ngay trước đó, `credentials: 'include'`.
- Hồ sơ lấy qua `GET /api/me` → `{ userId, email, firstName, lastName, role, roles[], tenantId, departmentId, permissions[] }`. Không tự giải mã JWT.
- Google: `GET /api/auth/google/start?mode=login|invitation[&invitation=<token>]` (điều hướng trình duyệt) → Auth đặt cookie → redirect về `/auth/google/callback` → FE gọi `refresh`. Bỏ `google/exchange`, `google/login`.
- Một request nghiệp vụ gặp 401: refresh tối đa một lần, gửi lại tối đa một lần. 403/503 không tự thử lại. Không lặp login/bootstrap khi lỗi.
- Xử lý 202 có `operationId` (theo dõi `GET /api/operations/{id}`, trạng thái `Pending|Applied|Failed`), 429 kèm `Retry-After`, 503.
- Gom refresh giữa các tab bằng Web Locks (`cloud-dms-auth-cookie`) và BroadcastChannel (`cloud-dms-auth`, chỉ gửi `{type, epoch}`).
- Không thêm thư viện runtime mới. Chuỗi hiển thị tiếng Việt.

## Quyết định của Claude (chủ dự án cần đọc)

1. Nút Google ở trang đăng nhập bật/tắt bằng `VITE_GOOGLE_LOGIN_ENABLED`. `GET /api/auth/google/status` giờ yêu cầu đã đăng nhập nên không dùng được để dò cấu hình như trước.
2. Không làm giao diện "liên kết Google từ trang hồ sơ": FE hiện chưa có màn hình này, và `google/start?mode=link` cần header Bearer mà điều hướng trình duyệt không gửi được. Để lại cho một việc sau.
3. **Chờ chủ dự án quyết — chấp nhận lời mời:** Auth hiện bắt buộc đặt mật khẩu 12–72 byte UTF-8 (`AcceptInvitationCommandHandler`), trái với plan 25/10 đã bỏ bước nhập mật khẩu. Task 5 viết theo hành vi Auth hiện tại (form mật khẩu + nút Google, bỏ nút "Kích hoạt nhanh"). Nếu chủ dự án chọn giữ không mật khẩu thì phải sửa Auth trước, Task 5 đổi theo.
4. Khi khởi động, xoá các khoá cũ `access_token`, `refresh_token`, `auth_user` khỏi `localStorage` (dọn dữ liệu đã lưu từ bản cũ).
5. Xoá `src/setupProxy.js`, `config/`, `scripts/` (đồ của Create React App, Vite không dùng) và `pm2.json` (spec 7.5).

## Review Focus

- Hai tab: đăng xuất ở tab A → tab B gặp 401 ở request kế tiếp, không refresh lặp, về màn đăng nhập. Test ở Task 2 (`logoutBroadcast_clearsOtherTab`, `refresh401_stopsFurtherRefresh`).
- Nhiều request cùng gặp 401 → đúng một `POST /api/auth/refresh`. Test ở Task 2 (`concurrentRefresh_singleFlight`).
- Tải lại trang → phiên khôi phục qua cookie, không token nào trong storage. Test ở Task 2 (`neverTouchesWebStorage`) và kiểm tay ở Task 6.
- Redis lỗi (503) → báo "hệ thống bảo mật chưa sẵn sàng", không đăng xuất người dùng. Kiểm ở Task 3 (không xoá phiên khi 503) và Task 6.
- Mật khẩu có dấu tiếng Việt: giới hạn tính theo byte UTF-8, không theo ký tự. Test ở Task 5 (`validateInvitationPassword`).

---

### Task 1: Đưa FE về cùng origin với Kong và dọn cấu hình

**Files:**
- Modify: `vite.config.ts` (`server: { port: 3000, strictPort: true, host: '0.0.0.0', allowedHosts: ['host.docker.internal'], hmr: { protocol: 'wss', clientPort: 8443 } }`)
- Modify: `.env`, `.env.example` (bỏ `VITE_API_BASE_URL`; thêm `VITE_GOOGLE_LOGIN_ENABLED=false`), `src/vite-env.d.ts` (bỏ `VITE_API_BASE_URL`, thêm `VITE_GOOGLE_LOGIN_ENABLED?: string`)
- Modify: `src/api/axiosClient.ts:5` → `export const BASE_URL = '/api';`
- Modify: `src/services/download/linkDownloadCore.ts:64-76` (`resolveDownloadUrl`: nếu `apiBaseUrl` không phải URL tuyệt đối thì trả nguyên `url`)
- Delete: `src/setupProxy.js`, `config/`, `scripts/`, `pm2.json`
- Test: `tests/link-download.mjs`

**Interfaces:**
- Produces: `BASE_URL = '/api'` (Task 3 dùng). `resolveDownloadUrl(url: string, apiBaseUrl: string): string` giữ chữ ký.

- [ ] **Step 1: Viết test**

Thêm vào `tests/link-download.mjs` (load thêm `resolveDownloadUrl` từ module):

```js
assert.equal(resolveDownloadUrl('/api/files/1/download?ticket=t', '/api'), '/api/files/1/download?ticket=t');
assert.equal(resolveDownloadUrl('/api/files/1/download', 'https://localhost:8443/api'), 'https://localhost:8443/api/files/1/download');
assert.equal(resolveDownloadUrl('https://s3.example/x', '/api'), 'https://s3.example/x');
```

- [ ] **Step 2: Chạy test, thấy fail**

Run: `node tests/link-download.mjs`
Expected: FAIL ở assert đầu (hiện trả `/api/api/files/...`).

- [ ] **Step 3: Sửa các file theo mục Files**

- [ ] **Step 4: Chạy test và kiểm kiểu**

Run: `node tests/link-download.mjs` rồi `npm run lint`
Expected: test PASS, `lint` sạch. (`authApi.ts:62` vẫn đọc `VITE_API_BASE_URL` nhưng không lỗi kiểu vì `ImportMetaEnv` có index signature; Task 4 xoá hàm này.)

- [ ] **Step 5: Kiểm qua Kong** (cần Plan 2 Task 4 đang chạy)

Run: `npm run dev`, mở `https://localhost:8443`.
Expected: trang đăng nhập hiện, sửa một chữ trong `LoginPage.tsx` thì trang tự cập nhật (HMR qua `wss://localhost:8443`).

- [ ] **Step 6: Commit**

```bash
git add -A vite.config.ts .env.example src/vite-env.d.ts src/api/axiosClient.ts src/services/download/linkDownloadCore.ts tests/link-download.mjs src/setupProxy.js config scripts pm2.json
git commit -m "chore(fe): cung origin voi Kong, bo cau hinh CRA va pm2 thua"
```

(`.env` không commit nếu đang được gitignore; kiểm `git check-ignore .env`.)

---

### Task 2: Module `authClient` giữ token trong RAM

**Files:**
- Create: `src/api/authClient.ts`
- Test: `tests/auth-client.mjs`

**Interfaces:**
- Produces:

```ts
export class AuthRequestError extends Error { status: number; retryAfterSeconds: number | null }
export interface InvitationInfo { email: string; type: string; expiresAt: string }
export interface AuthClientDeps {
  fetch: typeof fetch;
  locks: Pick<LockManager, 'request'>;
  createChannel: (name: string) => { postMessage(m: unknown): void; onmessage: ((e: { data: unknown }) => void) | null };
  origin: string; // phải là https
}
export interface AuthClient {
  login(email: string, password: string): Promise<boolean>;
  bootstrap(): Promise<boolean>;
  refresh(failedToken?: string | null): Promise<boolean>;
  logout(): Promise<void>;
  validateInvitation(token: string): Promise<InvitationInfo | null>;
  acceptInvitation(token: string, newPassword: string): Promise<boolean>;
  accessToken(): string | null;
  onSessionEvent(listener: (type: 'login' | 'logout' | 'refresh') => void): () => void;
}
export function createAuthClient(deps: AuthClientDeps): AuthClient;
export function getAuthClient(): AuthClient; // lazy singleton với window.fetch, navigator.locks, BroadcastChannel, location.origin
```

Hành vi bám đúng `auth-client.js` của SSO (revision counter, `loginRequired`, single-flight `refreshing`, khoá `cloud-dms-auth-cookie`, kênh `cloud-dms-auth`, `cookieRequest` lấy CSRF trong cùng khoá, `mode: 'same-origin'`, `cache: 'no-store'`, `redirect: 'error'`). Khác bản SSO:
- `accessToken()` trả token RAM cho interceptor axios (không có `fetchAuthorized`; axios đảm nhiệm gửi request).
- `refresh` trả `false` và phát `logout` khi Auth trả 401; lỗi khác (503, mạng) ném `AuthRequestError` và **không** xoá phiên.
- `validateInvitation` là `cookieRequest('invitations/validate', { token })`: 200 → `InvitationInfo`, 400 → `null`.
- `acceptInvitation` là `cookieRequest('invitations/accept', { token, newPassword })`, nhận token như `login`.
- `AuthRequestError.retryAfterSeconds` đọc từ header `Retry-After` khi 429.
- `onSessionEvent` báo cả sự kiện từ tab khác (nhận qua kênh) lẫn trong tab.

- [ ] **Step 1: Viết test** (fake `fetch` ghi lại `(url, init)` và trả `Response` dựng sẵn; fake `locks.request(name, cb) => cb()` có hàng đợi tuần tự; fake channel; `globalThis.localStorage`/`sessionStorage` là Proxy ném lỗi khi bị chạm)

- `login_fetchesCsrfThenPostsWithHeader`: gọi 1 = `GET https://localhost:8443/api/auth/csrf` với `credentials: 'include'`; gọi 2 = `POST .../api/auth/login`, header `X-CSRF-TOKEN: csrf-1`, body `{"email":"a@b.c","password":"p"}`; kết quả `true`; `accessToken() === 'tok-1'`.
- `neverTouchesWebStorage`: login → refresh → logout chạy hết không ném lỗi.
- `concurrentRefresh_singleFlight`: `Promise.all([refresh(), refresh()])` → đúng 1 lần gọi `POST /api/auth/refresh`.
- `refresh401_stopsFurtherRefresh`: refresh nhận 401 → `false`, kênh nhận `{type:'logout'}`; gọi `refresh()` lần nữa → `false`, không thêm lần gọi fetch nào.
- `refresh503_keepsSessionAndThrows`: refresh nhận 503 → ném `AuthRequestError` `status 503`; `accessToken()` vẫn là token cũ.
- `logoutBroadcast_clearsOtherTab`: đã login, kênh nhận `{type:'logout', epoch:'e'}` → `accessToken() === null`, listener nhận `'logout'`.
- `rejectsNonHttpsOrigin`: `createAuthClient({...deps, origin: 'http://localhost:3000'})` ném `TypeError`.
- `login429_exposesRetryAfter`: login nhận 429 kèm `Retry-After: 60` → `AuthRequestError` với `status 429`, `retryAfterSeconds 60`.
- `acceptInvitation_postsTokenAndPassword`: body `{"token":"t","newPassword":"pw"}`, có CSRF, `accessToken()` thành token trả về.

- [ ] **Step 2: Chạy test, thấy fail**

Run: `node tests/auth-client.mjs`
Expected: FAIL, không tìm thấy `src/api/authClient.ts`.

- [ ] **Step 3: Viết `src/api/authClient.ts`**

- [ ] **Step 4: Chạy test và kiểm kiểu**

Run: `node tests/auth-client.mjs` rồi `npm run lint`
Expected: test PASS; `lint` không có lỗi mới trong `authClient.ts`.

- [ ] **Step 5: Commit**

```bash
git add src/api/authClient.ts tests/auth-client.mjs
git commit -m "feat(auth): authClient giu access token trong RAM, refresh qua cookie + CSRF"
```

---

### Task 3: Axios dùng `authClient`, xử lý 401/202/429/503

**Files:**
- Create: `src/api/pendingOperation.ts`
- Modify: `src/api/axiosClient.ts` (bỏ `refreshAccessToken`, `isRefreshing`, `failedQueue`, mọi `localStorage`; `attachAuthAndIdempotency` lấy token từ `getAuthClient().accessToken()`)
- Modify: `src/api/largeUploadClient.ts:31,68-100` (dùng chung `handleUnauthorized` mới thay cho `refreshAccessToken`, bỏ `localStorage`)
- Test: `tests/pending-operation.mjs`

**Interfaces:**
- Consumes: `getAuthClient()` (Task 2), `BASE_URL` (Task 1).
- Produces:

```ts
// axiosClient.ts
export function setSessionExpiredHandler(handler: () => void): void; // AuthContext đăng ký
export async function handleUnauthorized(failedToken: string | null): Promise<string | null>; // token mới hoặc null (đã gọi handler)
// pendingOperation.ts
export async function waitForOperation(
  operationId: string,
  deps: { get: (path: string) => Promise<{ status: 'Pending' | 'Applied' | 'Failed' }>; sleep: (ms: number) => Promise<void> },
  options?: { intervalMs?: number; maxAttempts?: number } // mặc định 1000, 30
): Promise<'Applied'>;
```

Interceptor phản hồi:
- 202 có `data.operationId` → `await waitForOperation(...)` với `get = p => apiClient.get(p)`, rồi trả `response.data` gốc. `Failed` → `Error('Thay đổi quyền không áp dụng được. Vui lòng thử lại.')`; hết lượt → `Error('Thay đổi đang được xử lý. Vui lòng tải lại trang sau ít phút.')`.
- 401 (một lần, `_retry`) → `handleUnauthorized(tokenĐãGửi)`; có token mới thì gửi lại; `null` thì reject.
- 429 → `Error('Bạn đã gửi quá nhiều yêu cầu. Vui lòng thử lại sau ' + (Retry-After ?? 60) + ' giây.')`.
- 503 → `Error('Hệ thống bảo mật đang khởi động hoặc tạm gián đoạn. Vui lòng thử lại sau.')`. Không gọi handler hết phiên.
- 403, 400 và phần còn lại giữ nguyên như hiện tại.

- [ ] **Step 1: Viết test cho `waitForOperation`**

- `appliedAfterTwoPolls`: `get` trả `Pending`, `Pending`, `Applied` → resolve `'Applied'`, `get` gọi 3 lần với `/operations/<id>`.
- `failedRejects`: `get` trả `Failed` → reject với message chứa `không áp dụng được`.
- `timeoutRejects`: luôn `Pending`, `maxAttempts: 3` → reject với message chứa `đang được xử lý`; `sleep` gọi 2 lần với 1000.

- [ ] **Step 2: Chạy test, thấy fail**

Run: `node tests/pending-operation.mjs` — Expected: FAIL (module chưa có).

- [ ] **Step 3: Viết `pendingOperation.ts`, sửa hai client axios**

- [ ] **Step 4: Chạy test và kiểm kiểu**

Run: `node tests/pending-operation.mjs`, `node tests/large-file-uploader.mjs`, `node tests/large-upload-resume.mjs`, `npm run lint`
Expected: PASS; `rg "localStorage" src/api` không còn kết quả.

- [ ] **Step 5: Commit**

```bash
git add src/api tests/pending-operation.mjs
git commit -m "feat(api): axios lay token tu authClient, xu ly 202 pending, 429, 503"
```

---

### Task 4: `AuthContext` khởi động phiên và lấy hồ sơ từ `/api/me`

**Files:**
- Create: `src/features/auth/mapMe.ts`
- Modify: `src/features/auth/api/authApi.ts` (xoá `loginApi`, `refreshTokenApi`, `validateInvitationApi`, `acceptInvitationApi`, `getGoogleAuthStatusApi`, `getGoogleLoginUrl`, `exchangeGoogleTicketApi` và các type đi kèm; thêm hai hàm dưới)
- Modify: `src/types/auth.types.ts` (xoá `LoginResponse`; thêm `MeResponse`)
- Modify: `src/context/AuthContext.tsx` (viết lại theo interface dưới)
- Modify: `src/App.tsx` (hiện màn chờ khi `isLoading`)
- Test: `tests/map-me.mjs`

**Interfaces:**
- Consumes: `getAuthClient()`, `setSessionExpiredHandler` (Task 2, 3).
- Produces:

```ts
// auth.types.ts
export interface MeResponse { userId: string; email: string; firstName: string; lastName: string; role: string | null; roles: string[]; tenantId: string | null; departmentId: string | null; permissions: string[] }
// authApi.ts
export const getMeApi: () => Promise<MeResponse>; // GET /me qua apiClient
export const googleStartUrl: (mode: 'login' | 'invitation', invitationToken?: string) => string; // '/api/auth/google/start?mode=...[&invitation=...]'
// mapMe.ts
export function mapMe(me: MeResponse): AuthUser;
// AuthContext
interface AuthContextType {
  user: AuthUser | null;
  isAuthenticated: boolean;
  isLoading: boolean; // true trong lúc bootstrap ban đầu
  login: (payload: LoginPayload) => Promise<AuthUser>;
  completeExternalLogin: () => Promise<AuthUser | null>; // sau Google callback / accept invitation: bootstrap (nếu chưa có token) + getMe
  updateUser: (partial: Partial<AuthUser>) => void; // chỉ trong state, không lưu storage
  logout: () => Promise<void>;
}
```

`mapMe`: `id = userId`; `fullName = (firstName + ' ' + lastName).trim() || email`; `role = me.role` nếu là `UserRole` hợp lệ, nếu không lấy role đầu tiên có trong `me.roles` theo thứ tự `SystemAdmin > TenantAdmin > DepartmentAdmin > Employee`, không có thì `'Employee'`.

`AuthProvider`: khi mount → xoá `access_token`, `refresh_token`, `auth_user` khỏi `localStorage`; `bootstrap()` → nếu `true` thì `getMeApi()`; đăng ký `setSessionExpiredHandler(() => setUser(null))`; `onSessionEvent('logout')` → `setUser(null)`; `onSessionEvent('login')` từ tab khác → `getMeApi()`. `isAuthenticated = user !== null`.

- [ ] **Step 1: Viết test `mapMe`**

- `usesServerRole`: `role: 'TenantAdmin', roles: ['Employee','TenantAdmin']` → `role === 'TenantAdmin'`.
- `fallsBackToHighestRole`: `role: null, roles: ['Employee','DepartmentAdmin']` → `'DepartmentAdmin'`.
- `unknownRoleBecomesEmployee`: `role: 'Auditor', roles: []` → `'Employee'`.
- `fullNameFallsBackToEmail`: `firstName: '', lastName: ''` → `fullName === email`.
- `copiesTenantDepartmentPermissions`.

- [ ] **Step 2: Chạy test, thấy fail** — `node tests/map-me.mjs`, Expected: FAIL.

- [ ] **Step 3: Viết `mapMe.ts`, sửa `authApi.ts`, `auth.types.ts`, `AuthContext.tsx`, `App.tsx`**

- [ ] **Step 4: Chạy test và kiểm kiểu**

Run: `node tests/map-me.mjs`, `npm run lint`
Expected: test PASS. `lint` chỉ còn lỗi ở `LoginPage.tsx`, `AcceptInvitationPage.tsx`, `GoogleOAuthCallback.tsx` (dùng `setSession`/API đã xoá) — Task 5 sửa.

- [ ] **Step 5: Commit**

```bash
git add src/features/auth/mapMe.ts src/features/auth/api/authApi.ts src/types/auth.types.ts src/context/AuthContext.tsx src/App.tsx tests/map-me.mjs
git commit -m "feat(auth): AuthContext khoi dong phien qua cookie, ho so tu /api/me"
```

---

### Task 5: Trang đăng nhập, Google callback, chấp nhận lời mời

**Files:**
- Create: `src/features/auth/invitationPassword.ts`
- Modify: `src/features/auth/pages/LoginPage.tsx` (bỏ gọi `getGoogleAuthStatusApi`; nút Google hiện khi `import.meta.env.VITE_GOOGLE_LOGIN_ENABLED === 'true'`, `onClick` → `window.location.href = googleStartUrl('login')`; lỗi `AuthRequestError` 401 → "Email hoặc mật khẩu không đúng.", 429 → "Tài khoản tạm khoá do nhập sai nhiều lần. Thử lại sau N giây.", 503 → thông báo hệ thống chưa sẵn sàng)
- Modify: `src/features/auth/pages/GoogleOAuthCallback.tsx` (bỏ toàn bộ nhánh `ticket`/`accessToken`/`window.opener`; xoá query/hash khỏi URL rồi gọi `completeExternalLogin()`; có user → `window.location.replace('/')`; `null` → báo "Đăng nhập Google không thành công." kèm nút về `/login`)
- Modify: `src/features/auth/pages/AcceptInvitationPage.tsx` (đọc `token` từ query rồi xoá query khỏi URL; `getAuthClient().validateInvitation(token)` để hiện email; form `newPassword` + `confirmPassword`; submit → `acceptInvitation` → `completeExternalLogin()`; nút Google → `googleStartUrl('invitation', token)`; bỏ nút "Kích hoạt tài khoản ngay")
- Test: `tests/invitation-password.mjs`

**Interfaces:**
- Consumes: `getAuthClient`, `AuthRequestError` (Task 2); `googleStartUrl` (Task 4); `completeExternalLogin`, `login` (Task 4).
- Produces: `validateInvitationPassword(password: string, confirm: string): string | null` (null = hợp lệ; ngược lại là thông báo tiếng Việt).

Quy tắc (khớp `AcceptInvitationCommandHandler`): số byte UTF-8 của `password` trong khoảng 12–72; `confirm` phải trùng.

- [ ] **Step 1: Viết test**

```js
assert.notEqual(validateInvitationPassword('a'.repeat(11), 'a'.repeat(11)), null);
assert.equal(validateInvitationPassword('a'.repeat(12), 'a'.repeat(12)), null);
assert.equal(validateInvitationPassword('ả'.repeat(24), 'ả'.repeat(24)), null);   // 72 byte
assert.notEqual(validateInvitationPassword('ả'.repeat(25), 'ả'.repeat(25)), null); // 75 byte
assert.notEqual(validateInvitationPassword('a'.repeat(12), 'b'.repeat(12)), null);
```

(`vm` context cần có `TextEncoder`.)

- [ ] **Step 2: Chạy test, thấy fail** — `node tests/invitation-password.mjs`, Expected: FAIL.

- [ ] **Step 3: Viết `invitationPassword.ts`, sửa ba trang**

- [ ] **Step 4: Chạy toàn bộ test và kiểm kiểu**

Run: `npm run lint` và lần lượt `node tests/<file>.mjs` cho mọi file trong `tests/`
Expected: `lint` sạch; mọi test PASS; `rg "localStorage|sessionStorage" src --glob "!src_legacy_backup/**"` chỉ còn dòng dọn khoá cũ trong `AuthContext.tsx`.

- [ ] **Step 5: Commit**

```bash
git add src/features/auth tests/invitation-password.mjs
git commit -m "feat(auth): trang dang nhap, Google callback, chap nhan loi moi theo Auth service"
```

---

### Task 6: Kiểm tay đầu-cuối qua Kong

**Files:**
- Modify (repo backend): `Cloud-DMS/docs/superpowers/plans/2026-11-08-sso-auth-port-backend-verification.md` (dòng L5 → ✅, ghi bằng chứng)

**Interfaces:** Consumes môi trường Plan 2 đang chạy và tài khoản SystemAdmin từ bootstrap.

- [ ] **Step 1: Chạy danh sách kiểm tra ở `https://localhost:8443` (Chrome/Edge)**

| # | Thao tác | Mong đợi |
|---|---|---|
| 1 | Đăng nhập SystemAdmin | vào cổng SystemAdmin |
| 2 | DevTools → Application → Local/Session Storage | không có token; khoá cũ đã bị xoá |
| 3 | DevTools → Cookies | `__Secure-cloud-dms-refresh` có HttpOnly, Secure, Path `/api/auth` |
| 4 | F5 | vẫn đăng nhập, không hiện trang login |
| 5 | Mở tab thứ hai, đăng xuất ở tab một, thao tác ở tab hai | tab hai về trang đăng nhập, Network chỉ có tối đa một `refresh` |
| 6 | Tạo TenantAdmin/Employee rồi chấp nhận lời mời bằng mật khẩu | đăng nhập vào đúng cổng theo vai trò, không phải SystemAdmin |
| 7 | Upload một file nhỏ và một file lớn, tải về | thành công; tải file lớn đi route vé |
| 8 | `docker stop cloud-dms-dev-redis-1`, bấm làm mới danh sách | báo hệ thống bảo mật chưa sẵn sàng, không bị đăng xuất; bật lại Redis thì dùng tiếp được |
| 9 | Nhập sai mật khẩu 5 lần | lần sau báo tạm khoá kèm số giây |

- [ ] **Step 2: Ghi kết quả và commit ở repo backend**

```bash
git add docs/superpowers/plans/2026-11-08-sso-auth-port-backend-verification.md
git commit -m "docs: kiem chung L5 sau khi FE dung authClient"
```
