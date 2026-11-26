# Fix Auth 503 & HMR Auto-Refresh Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Sửa 2 lỗi: (1) đăng nhập mật khẩu trả về 503 do Redis identity state bị mất sau khi xóa volume; (2) trang `https://localhost:8443` tự reload mỗi vài giây do Vite HMR WebSocket không kết nối được qua Kong.

**Architecture:**
- Task 1 (backend): Thêm bước reset outbox vào script khởi động (`start.ps1`) để `AuthOutboxWorker` tái publish identity state lên Redis sau khi Redis volume bị xóa. Không sửa code C# — chỉ cần SQL reset `PublishedAt = NULL` chạy trước khi API khởi động.
- Task 2 (frontend): Sửa `vite.config.ts` để HMR kết nối thẳng về cổng Vite 3000 thay vì đi qua Kong 8443, loại bỏ vòng lặp retry → reload.

**Tech Stack:** PowerShell 5.1, MySQL (docker exec), TypeScript/Vite 5.x

**Spec:** Root cause analysis từ session này (xem tóm tắt cuối conversation). Không có file spec riêng.

## Global Constraints

- Không commit secret, certificate, key vào repo
- Không gọi thẳng DMS/Auth mà không qua Kong trong runtime (fix này chỉ ảnh hưởng dev tooling)
- Viết comment và output bằng tiếng Việt, ngắn gọn
- `deploy/.local/` phải có trong `.gitignore` — không thêm file mới vào đó trong plan này
- Token không được lưu vào localStorage/sessionStorage — plan này không động tới token storage
- Không tự thêm microservice, Gateway hoặc Redis mới

## Review Focus

1. **Reset chạy trước khi worker khởi động**: Nếu SQL reset chạy sau khi Auth API đã start, worker có thể đọc outbox trước khi reset → bỏ sót. Kiểm tra thứ tự trong `start.ps1`.
2. **HMR chỉ cần trong dev**: Nếu `vite.config.ts` được dùng cho build production, thay đổi HMR không được ảnh hưởng build output. Kiểm tra `vite build` vẫn pass.
3. **Reset idempotent**: Nếu `start.ps1` chạy lại khi Redis vẫn còn data, SQL reset không được xóa các session hợp lệ. Reset chỉ ảnh hưởng `IdentityProvisioned`, không ảnh hưởng `SessionStateChanged`.
4. **Kong không proxy HMR path**: Sau khi sửa HMR về port 3000, trình duyệt phải truy cập trực tiếp `ws://localhost:3000`, không qua Kong. Cần đảm bảo Vite listen trên `localhost` (không phải chỉ `0.0.0.0` cho Docker).
5. **Nhiều container Auth DB**: Nếu có hai Auth DB container đang chạy, `docker exec` chạy nhầm container. Lọc đúng tên container `clouddms-auth-db-dev`.

---

### Task 1: Reset Redis identity state sau khi xóa volume

**Root cause đã xác nhận:**
`AuthOutboxWorker` chỉ xử lý `OutboxMessages WHERE PublishedAt IS NULL`. Sau khi xóa Redis volume, các outbox message cũ đã có `PublishedAt != NULL` → worker bỏ qua → Redis trống → login 503.

**Fix:** Thêm bước SQL reset vào `start.ps1` để chạy *trước* khi khởi động Auth API.

**Files:**
- Modify: `scripts/dev/start.ps1` — thêm hàm `Reset-AuthOutbox` và gọi nó sau khi Docker compose up, trước khi start Auth API

**Interfaces:**
- Consumes: `$worktreeRoot` (đã có trong `start.ps1`), tên container MySQL auth `clouddms-auth-db-dev`
- Produces: không có interface cho task sau

- [ ] **Bước 1: Xác minh tên container MySQL của Auth API**

Chạy: `docker ps --format "{{.Names}}" | Select-String auth`

Expected: container tên `clouddms-auth-db-dev` hoặc tương tự đang chạy.

- [ ] **Bước 2: Kiểm tra SQL reset đúng**

Chạy thủ công trên máy:
```powershell
docker exec clouddms-auth-db-dev mysql -u root -p"<auth_root_password>" CloudDmsAuth -e "SELECT COUNT(*) FROM OutboxMessages WHERE Kind = 'IdentityProvisioned' AND PublishedAt IS NOT NULL;"
```
Expected: kết quả > 0 (xác nhận đây là gốc rễ).

- [ ] **Bước 3: Đọc `start.ps1` hiện tại trước khi sửa**

Đọc file: `scripts/dev/start.ps1`

- [ ] **Bước 4: Thêm hàm `Reset-AuthOutbox` vào `start.ps1`**

Thêm hàm sau khi Docker compose up thành công và *trước* khi khởi động Auth API.
Vị trí: sau block `docker compose up`, trước block `Start-Process` cho Auth API.

Hàm cần làm:
1. Lấy mật khẩu root MySQL Auth từ user-secrets (key `ConnectionStrings:Auth` đã có, parse để lấy password) **hoặc** từ biến môi trường `AUTH_DB_ROOT_PASSWORD` trong `.env` file — dùng cách nào đang có sẵn trong `start.ps1`.
2. Chạy SQL: `UPDATE OutboxMessages SET PublishedAt = NULL WHERE Kind = 'IdentityProvisioned' AND PublishedAt IS NOT NULL;`
3. In ra số rows bị reset.
4. Nếu docker exec thất bại, in cảnh báo và tiếp tục (không dừng script) — Auth API sẽ tự phát hiện Redis trống khi login.

```powershell
function Reset-AuthOutbox {
    param([string] $ContainerName, [string] $DbPassword, [string] $DbName = 'CloudDmsAuth')
    $sql = "UPDATE OutboxMessages SET PublishedAt = NULL WHERE Kind = 'IdentityProvisioned' AND PublishedAt IS NOT NULL; SELECT ROW_COUNT() AS reset_count;"
    $result = docker exec $ContainerName mysql -u root -p"$DbPassword" $DbName -e $sql 2>&1
    if ($LASTEXITCODE -eq 0) {
        Write-Host "Auth outbox reset: $result"
    } else {
        Write-Warning "Không thể reset outbox Auth (tiếp tục): $result"
    }
}
```

- [ ] **Bước 5: Lấy mật khẩu DB từ nguồn hiện có trong `start.ps1`**

Kiểm tra `start.ps1` lấy connection string Auth từ đâu (user-secrets hoặc appsettings). Parse password từ connection string đó.

Pattern khai thác (nếu dùng user-secrets):
```powershell
$authCs  = dotnet user-secrets get "ConnectionStrings:Auth" --project $authApiProject 2>$null
$dbPass  = if ($authCs -match 'Password=([^;]+)') { $Matches[1] } else { $null }
```

- [ ] **Bước 6: Gọi `Reset-AuthOutbox` đúng vị trí**

Thêm lời gọi sau khi Docker compose up thành công:
```powershell
if ($dbPass) {
    Reset-AuthOutbox -ContainerName 'clouddms-auth-db-dev' -DbPassword $dbPass
} else {
    Write-Warning 'Bỏ qua reset outbox Auth: không lấy được password DB.'
}
```

- [ ] **Bước 7: Kiểm tra thủ công**

1. Dừng stack: `.\scripts\dev\stop.ps1`
2. Xóa Redis volume: `docker volume rm cloud-dms-dev_redis-security-data` (hoặc tên volume tương ứng)
3. Chạy: `.\scripts\dev\start.ps1`
4. Chờ Auth API ready (`:7443/api/auth/health` trả về 200)
5. Đăng nhập bằng `admin@clouddms.com` / `Admin@123` tại `https://localhost:8443`

Expected: đăng nhập thành công, không còn 503.

- [ ] **Bước 8: Commit**

```powershell
git add scripts/dev/start.ps1
git commit -m "fix(dev): reset auth outbox on start so Redis identity state rebuilds after volume wipe

Co-Authored-By: Claude Sonnet 4.6 <noreply@anthropic.com>"
```

---

### Task 2: Sửa Vite HMR — hết tự reload tại :8443

**Root cause đã xác nhận:**
`vite.config.ts` có `hmr: { protocol: 'wss', clientPort: 8443 }` → HMR client kết nối `wss://localhost:8443/@vite/client` → Kong không có route WebSocket cho path này → retry thất bại liên tục → Vite gọi `location.reload()` → trang reload mỗi vài giây.

**Fix:** Đổi HMR config để browser kết nối thẳng về Vite ở port 3000.

**Files:**
- Modify: `Cloud-DMS-FE/.worktrees/auth-kong-client/vite.config.ts:22`

**Interfaces:**
- Consumes: không có
- Produces: không có

- [ ] **Bước 1: Đọc `vite.config.ts` hiện tại**

File: `Cloud-DMS-FE/.worktrees/auth-kong-client/vite.config.ts`

Dòng hiện tại (line 22):
```typescript
hmr: { protocol: 'wss', clientPort: 8443 },
```

- [ ] **Bước 2: Sửa HMR config**

Thay dòng 22 thành:
```typescript
hmr: { protocol: 'ws', host: 'localhost', port: 3000, clientPort: 3000 },
```

Lý do từng field:
- `protocol: 'ws'` — kết nối trực tiếp không qua Kong TLS
- `host: 'localhost'` — browser kết nối về máy local, không qua proxy
- `port: 3000` — cổng Vite dev server lắng nghe
- `clientPort: 3000` — URL mà browser dùng để kết nối (phải khớp `port` khi không qua proxy)

- [ ] **Bước 3: Kiểm tra build production không bị ảnh hưởng**

Chạy: `npm run build` trong thư mục `Cloud-DMS-FE/.worktrees/auth-kong-client/`

Expected: build thành công, không có lỗi TypeScript hoặc Vite.

- [ ] **Bước 4: Kiểm tra thủ công hết auto-refresh**

1. Khởi động stack: `.\scripts\dev\start.ps1`
2. Mở `https://localhost:8443` trong trình duyệt
3. Quan sát 30 giây

Expected: trang KHÔNG tự reload. Mở DevTools → Console: không có lỗi WebSocket `wss://localhost:8443`.

- [ ] **Bước 5: Commit**

```powershell
git -C "C:\Users\KayT\Documents\Đồ an\Cloud-DMS-FE\.worktrees\auth-kong-client" add vite.config.ts
git -C "C:\Users\KayT\Documents\Đồ an\Cloud-DMS-FE\.worktrees\auth-kong-client" commit -m "fix(dev): route HMR directly to vite:3000 instead of kong:8443 to stop page reloads

Co-Authored-By: Claude Sonnet 4.6 <noreply@anthropic.com>"
```

---

## Kiểm tra end-to-end sau khi hoàn thành cả 2 task

- [ ] Dừng và khởi động lại toàn bộ stack từ đầu: `stop.ps1` → `start.ps1`
- [ ] Mở `https://localhost:8443` — trang không tự reload
- [ ] Đăng nhập `admin@clouddms.com` / `Admin@123` — thành công, không có 503
- [ ] Đăng nhập `tenant@acme.com` / `Tenant@123` — thành công
- [ ] Kiểm tra Console trình duyệt: không có WebSocket error
