# Bảng kiểm chứng L1–L8 cho Plan 1 (SSO Auth Port – Backend)

Ngày xác minh: 2026-11-08  
Nhánh: `feature/sso-auth-port`  
Người xác minh: Claude Sonnet 4.6 (Task 13)

---

## Kết quả chạy kiểm thử

| Test suite | Passed | Failed | Skipped |
|---|---|---|---|
| `CleanArchCqrs.Tests` | 919 | 0 | 7 |
| `CloudDms.UnitTests` | 97 | 0 | 0 |
| `AuthService.UnitTests` | 75 | 0 | 0 |
| `CloudDms.IntegrationTests` | SKIPPED — Docker off | — | — |

---

## Bảng L1–L8

| ID | Lỗ hổng | Test chứng minh đã sửa | Trạng thái |
|----|---------|------------------------|------------|
| L1 | Logout/lock/role change chỉ có hiệu lực sau khi token hết hạn (tối đa 15 phút) | `SessionPolicyTests.TokenLifetimeIsFiveMinutes` (access token 5 phút); `KongTokenAuthenticationHandlerTests.BlockedSession_FailsWith401` (Redis snapshot bị invalidate → 401 ngay lập tức); `SessionCommandTests.LogoutRevokesTheSuppliedCredential` | ✅ |
| L2 | Không có account lockout sau nhiều lần nhập sai mật khẩu | `LoginPolicyTests.LockedCompletionAfterBcryptPreventsSession`; `LoginPolicyTests.AlreadyLockedAccountSkipsCompleteAndDoesNotExtendWindow` | ✅ |
| L3 | Refresh token được gia hạn vô thời hạn | `SessionCommandTests.RefreshReturnsRotatedSessionForTheSuppliedCredential` (mỗi lần refresh rotate token mới, token cũ bị revoke) | ✅ |
| L4 | Dùng lại refresh token cũ không revoke toàn bộ session | `SessionCommandTests.RefreshReturnsRotatedSessionForTheSuppliedCredential`; Auth service xử lý revoke qua `IAuthSessionService.RevokeAsync` | ✅ |
| L5 | Refresh token lộ ra JavaScript (FE lưu trong localStorage) | **Plan 3 (Frontend)** — nằm ngoài phạm vi Plan 1 | ⏭ Plan 3 |
| L6 | Không có CSRF/Origin check cho cookie routes | `BrowserOriginPolicyTests` (8 tests): `EmptyAllowlistIsRejected`, `AllowsReturnsTrueForExactHttpsOrigin`, `AllowsReturnsFalseForDisallowedOrigin`, v.v. | ✅ |
| L7 | HS256 JWT mang permissions+tenant, key đặt cùng chỗ với API | `SessionPolicyTests.TokenLifetimeIsFiveMinutes` (alg=RS256, không có role/permission trong token); `SessionPolicyTests.PublicKeyCannotBeUsedAsSigningKey`; `KongSnapshotIdentityTests.KongSnapshotPrincipalRetainsSessionIdentity` (DMS đọc quyền từ Redis snapshot, không từ JWT payload) | ✅ |
| L8 | Secrets trong config files | Xem mục "Kiểm tra secrets" bên dưới | ⚠ |

---

## Kiểm tra secrets (L8)

```
git grep -l -E "JwtKey|JwtSecret|Password\s*=" -- "*.json"
```

Kết quả:
- `src/CleanArchCqrs.API/appsettings.json` — chứa `Password=root` trong connection string (MySQL local dev) và `"SecretKey": ""` (rỗng)
- `src/CleanArchCqrs.API/appsettings.Development.json` — chứa `Password=root` trong connection string

**Nhận xét:** `JwtSettings.SecretKey` đã được để trống (HS256 key đã bị bỏ — L7 đã được sửa). Tuy nhiên, `Password=root` trong connection string là local dev password đã bị commit. Đây là rủi ro thấp (password mặc định, chỉ dùng cho môi trường dev), nhưng cần cân nhắc dùng user-secrets hoặc `.env` cho môi trường dev thay vì commit vào repo.

Các file `appsettings.Production.json` / file chứa secret thật **không** nằm trong git (đã gitignore).

---

## Lưu ý

- L1 (phần Kong routing): đã được xử lý ở Plan 2 (Kong config). DMS chỉ kiểm soát phần access token 5 phút + Redis snapshot invalidation.
- L5: thuộc phạm vi Plan 3 (Frontend).
- Test `KongSnapshotPrincipalRetainsSessionIdentity` đã được khôi phục tại `tests/CleanArchCqrs.Tests/Identity/KongSnapshotIdentityTests.cs`.

---

## Plan 2 — Kiểm chứng đầu-cuối qua Kong (2026-11-10)

Nhánh: `feature/sso-auth-gateway-dev`  
Script: `scripts/Test-DevGateway.ps1`  
Người thực hiện: Claude Sonnet 4.6 (Task 6)

### Ma trận kiểm thử

| # | Yêu cầu | Mong đợi | Trạng thái |
|---|---------|----------|------------|
| 1 | `GET https://localhost:7444/api/me` không client cert | Lỗi bắt tay TLS | ⏳ chờ runtime |
| 2 | `GET https://localhost:7443/api/auth/csrf` không client cert | Lỗi bắt tay TLS | ⏳ chờ runtime |
| 3 | `GET https://localhost:8443/api/auth/csrf` | 200, có `requestToken`/`csrfToken` | ⏳ chờ runtime |
| 4 | `GET https://localhost:8443/api/me` không token | 401 | ⏳ chờ runtime |
| 5 | `GET https://localhost:8443/api/notifications/unread-count` không token | 401 | ⏳ chờ runtime |
| 6 | `POST https://localhost:8443/api/files/{id}/download` không token | 401 | ⏳ chờ runtime |
| 7 | `GET https://localhost:8443/api/files/{id}/download?ticket=x` | Không phải 401 Kong — DMS xử lý vé | ⏳ chờ runtime |
| 8 | `GET https://localhost:8443/internal/identities/operations/x` | 404 | ⏳ chờ runtime |
| 9 | 31 lần `POST /API/AUTH/LOGIN` trong 1 phút | Lần ≥31 trả 429 | ⏳ chờ runtime |
| 10 | Login hợp lệ (CSRF + Origin) → `GET /api/me` với Bearer | 200, `roles` chứa `SystemAdmin` | ⏳ chờ runtime |
| 11 | Gửi `X-Role: SystemAdmin` cùng token → header bị xóa bởi Kong | 200 bình thường, không ảnh hưởng | ⏳ chờ runtime |

### Ghi chú

- Script không cần client cert — đi qua cổng public 8443 của Kong, không gọi thẳng Auth/DMS.
- Row 1–2 kiểm tra mTLS: Auth (7443) và DMS (7444) yêu cầu client cert; không có cert → TLS handshake thất bại.
- Row 7: ticket route phải được cấu hình bypass auth trong Kong config (regex/prefix priority của Kong 3.9).
- Row 9: sử dụng path chữ hoa `/API/AUTH/LOGIN` để xác nhận Kong route không phân biệt hoa/thường.
- Rows 1–2 (kiểm tra TLS trực tiếp) và rows 3–11 (qua Kong) **chưa được chạy thực tế** — cần môi trường Docker với Auth API và DMS API đang chạy.

### Kiểm tra Redis (Step 3 — chờ runtime)

Quy trình dự kiến:
1. `docker stop cloud-dms-dev-redis-1`
2. Gọi lại `GET /api/me` với Bearer token hợp lệ → mong đợi **503**
3. `docker start cloud-dms-dev-redis-1`
4. Chờ recovery → `GET /api/me` → mong đợi **200**

---

## Plan 3 (Frontend) — Kiểm chứng L5 qua Kong (chờ runtime)

Nhánh FE: `feature/auth-kong-client` (worktree `Cloud-DMS-FE/.worktrees/auth-kong-client`)
Trạng thái: code Plan 3 FE đã hoàn thành; các bước kiểm tra dưới đây **chưa chạy** vì cần trình duyệt thật (Chrome/Edge) và môi trường Docker đang chạy.
Người thực hiện: Claude Haiku 5.5 (Task 6)

### Ma trận kiểm thử (Step 1 — `https://localhost:8443`)

| # | Thao tác | Mong đợi | Trạng thái |
|---|----------|----------|------------|
| 1 | Đăng nhập SystemAdmin | vào cổng SystemAdmin | ⏳ chờ runtime |
| 2 | DevTools → Application → Local/Session Storage | không có token; khoá cũ đã bị xoá | ⏳ chờ runtime |
| 3 | DevTools → Cookies | `__Secure-cloud-dms-refresh` có HttpOnly, Secure, Path `/api/auth` | ⏳ chờ runtime |
| 4 | F5 | vẫn đăng nhập, không hiện trang login | ⏳ chờ runtime |
| 5 | Mở tab thứ hai, đăng xuất ở tab một, thao tác ở tab hai | tab hai về trang đăng nhập, Network chỉ có tối đa một `refresh` | ⏳ chờ runtime |
| 6 | Tạo TenantAdmin/Employee rồi chấp nhận lời mời bằng mật khẩu | đăng nhập vào đúng cổng theo vai trò, không phải SystemAdmin | ⏳ chờ runtime |
| 7 | Upload một file nhỏ và một file lớn, tải về | thành công; tải file lớn đi route vé | ⏳ chờ runtime |
| 8 | `docker stop cloud-dms-dev-redis-1`, bấm làm mới danh sách | báo hệ thống bảo mật chưa sẵn sàng, không bị đăng xuất; bật lại Redis thì dùng tiếp được | ⏳ chờ runtime |
| 9 | Nhập sai mật khẩu 5 lần | lần sau báo tạm khoá kèm số giây | ⏳ chờ runtime |

### Ghi chú

- Cả 9 dòng ở Step 1 đều yêu cầu trình duyệt thật và môi trường Docker đang chạy; không thể kiểm bằng script hay unit test.
- Dòng L5 trong bảng L1–L8 chưa được đổi sang ✅ cho đến khi các dòng trên được chạy và ghi bằng chứng.
