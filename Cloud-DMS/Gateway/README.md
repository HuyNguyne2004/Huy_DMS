# Gateway

Kong OSS 3.9.3 DB-less, pin digest sau pull. Template dùng JSON hợp lệ với YAML.

## Route

| Service | Route | Path | Mô tả |
|---|---|---|---|
| `dms` | `dms-download-ticket` | `~/api/files/{uuid}/download$` GET only, regex_priority 10 | Cho phép tải file bằng ticket query string; không yêu cầu JWT |
| `dms` | `dms-api` | `/api/` prefix | Tất cả `/api/` còn lại; yêu cầu JWT RS256 (`auth_key`, exp/nbf, tối đa 300s) |
| `auth` | `auth-login`, `auth-google-start` | regex chính xác | Rate limit 30/phút theo IP |
| `auth` | `auth-public` | `/api/auth` prefix | Thắng `dms-api` nhờ prefix dài hơn |
| `frontend` | `frontend` | `/` | Chuyển tiếp tới `__FRONTEND_URL__` |

Plugin global `request-transformer` xoá header danh tính do client gửi: `X-User-Id`, `X-Role`, `X-Permissions`, `X-Client-Cert` và các header consumer/certificate khác.

## Render

```powershell
./Gateway/render-config.ps1 `
  -PublicKeyPath ./deploy/.local/security/signing.pub.pem `
  -CredentialSelector v1 `
  -UpstreamCaPath ./deploy/.local/security/upstream-ca.crt `
  -DmsUrl https://dms:7443 `
  -AuthUrl https://auth:7443 `
  -FrontendUrl http://frontend:3000 `
  -OutputPath ./Gateway/.local/kong.yml
```

Tham số đổi khoá (`-PreviousPublicKeyPath`, `-PreviousCredentialSelector`, `-RotationStartedAt`) giữ nguyên như bản SSO.
