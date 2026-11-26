# Nghiệm thu Storage Provider Google Drive — Kế hoạch triển khai

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Nghiệm thu được bằng chứng thật (đối chiếu Google Drive API và cơ sở dữ liệu, không chỉ mã HTTP) cho chuỗi thêm tài khoản lưu trữ Google Drive → tạo tổ chức → tạo thư mục → cấp hạn mức → tải tệp lên, rồi chạy trọn kịch bản 4 bước với đúng con người và hạn mức mà chủ dự án chỉ định.

**Architecture:** Luồng người dùng chạy qua UI thật bằng Playwright, đặt cạnh 8 spec E2E đã có. Phần khẳng định "có thật" nằm trong các kịch bản Node độc lập gọi trực tiếp Google Drive API và truy vấn MySQL, nên không thể đạt bằng một phản hồi thành công giả. Một khiếm khuyết hạ tầng (`SupportsAllDrives`) được sửa bằng unit test vì không quan sát được qua UI.

**Hai giai đoạn, cấu hình provider ngược nhau:**
- **Giai đoạn A (Task 1-8)** — phủ các nhánh kỹ thuật. Task 3-7 cần **đúng 1 provider active** để phép thử tự cấp hạn mức của `CreateTenant` có nghĩa.
- **Giai đoạn B (Task 9-13)** — kịch bản nghiệm thu cuối. Cần **2 provider active**, và cấp hạn mức tường minh theo provider. Task 9 chuyển môi trường sang cấu hình này.

**Tech Stack:** Playwright (`Cloud-DMS-FE/e2e`), Node ESM + `fetch`, xUnit (`tests/CleanArchCqrs.Tests`), MySQL CLI, Kong Gateway `https://localhost:8443`.

**Spec:** [docs/superpowers/specs/2026-11-14-nghiem-thu-storage-provider-google-drive-design.md](../specs/2026-11-14-nghiem-thu-storage-provider-google-drive-design.md)

**Nhánh:** tạo `test/nghiem-thu-storage-provider` từ `fix/security-recovery-outbox-reset` trước Task 1. Hai repo (`Cloud-DMS`, `Cloud-DMS-FE`) cùng tên nhánh.

## Global Constraints

- Hạn mức giai đoạn A: tenant **5 GiB** (`5368709120`) → phòng ban **2 GiB** (`2147483648`) → ví cá nhân Trưởng phòng **1 GiB** (`1073741824`).
- Hạn mức giai đoạn B: tenant **10 GB** (`10737418240`) → phòng ban **5 GB** (`5368709120`) → kho riêng Trưởng phòng **2 GB** (`2147483648`) → nhân viên **3 GB** (`3221225472`).
- Con người trong giai đoạn B, dùng đúng tên và email này: Tenant Admin **Nguyễn Văn Đạt** `smartbuyfpttechnology@gmail.com`; Department Admin **Hoàng Văn An** `anhthichemquaroi@gmail.com`; Employee **Chử Hữu Thành** `thanhchhe161893@fpt.edu.vn`.
- Thông tin xác thực **chỉ** đọc từ biến môi trường `GDRIVE_OAUTH_CONFIG_JSON`, `GDRIVE_OAUTH2_CONFIG_JSON` (storage 2), `GDRIVE_SA_CONFIG_JSON`, `SYSADMIN_PASSWORD`. Không ghi giá trị thật vào bất kỳ tệp được commit.
- Tài khoản System Admin: `sysadmin@local.com` trong giai đoạn A; đổi sang `kayt1206.js@gmail.com` ở Task 9, giữ nguyên GUID `a1b2c3d4-0000-0000-0000-000000000001`. Mật khẩu lấy từ `SYSADMIN_PASSWORD`.
- Cây folder trên Drive mà mã nguồn tạo ra là `{tenantCode}` → `{tenantCode}-{deptCode}` → (`-shared` \| `-{userId:N}`). Mọi khẳng định về vị trí folder phải theo cây này, **không** theo lời văn kịch bản; bốn chênh lệch đã liệt kê trong tài liệu thiết kế và được nghiệm thu như hiện trạng.
- Dung lượng thật của tài khoản Drive: `limit = 16106127360`, `usage ≈ 4145286778`. Mọi hạn mức cấp phải nhỏ hơn phần còn trống.
- Mỗi task có bước xác minh đối chiếu **phía Drive hoặc phía DB**; mã HTTP 2xx một mình không bao giờ là bằng chứng đạt.
- Phản hồi và tài liệu viết bằng tiếng Việt, ngắn gọn (CLAUDE.md).
- Không thêm microservice, Gateway hoặc Redis mới.

## Review Focus

Năm nhánh đầu vào mà thiết kế hàm ý nhưng không task nào tự nhiên chạm tới; mỗi dòng đã được gắn phép thử vào task sở hữu mã nguồn đó:

1. **Thông tin xác thực sai hoặc đã bị thu hồi** khi thêm provider — phải báo lỗi rõ và **không** tạo bản ghi provider rác. → Task 4, Step 7.
2. **Cấp hạn mức vượt dung lượng thật của Drive** (ví dụ 20 GiB trên tài khoản còn ~11 GiB) — phải bị từ chối, không tạo allocation treo. → Task 6, Step 5.
3. **`EnsureFolderAsync` thất bại nhưng cấp hạn mức vẫn trả 200** (`GrantTenantStorageQuotaCommand.cs:83-99`) — tenant có hạn mức mà không có thư mục, upload sau đó mới chết. → Task 6, Step 3.
4. **Provider bị vô hiệu hóa khi tenant đang có allocation trên đó** — upload phải báo lỗi nghiệp vụ rõ ràng (`UploadFileCommandHandler.cs:191-192`), không phải 500. → Task 7, Step 9.
5. **`ConfigJson` chứa secret phải được mã hóa khi lưu** — đọc thẳng cột `ConfigEncrypted` không được thấy `client_secret` dạng rõ. → Task 4, Step 6.

---

### Task 1: Khôi phục Google SSO

Client secret của Google đã bị luân chuyển; giá trị mới đã lưu vào user-secrets nhưng tiến trình Auth API đang giữ giá trị cũ trong bộ nhớ.

**Files:**
- Không sửa mã. Chỉ khởi động lại tiến trình và xác minh.

**Interfaces:**
- Consumes: không.
- Produces: không. Các task sau không phụ thuộc task này; nó chạy trước vì chủ dự án yêu cầu "sửa trước".

- [ ] **Step 1: Xác nhận giá trị đang lưu là giá trị mới**

Run: `dotnet user-secrets list --project src/CloudDms.Auth.API | Select-String "GoogleOidc:ClientSecret"`
Expected: in ra `GoogleOidc:ClientSecret = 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`

- [ ] **Step 2: Chứng minh tiến trình đang chạy vẫn dùng secret cũ (phép thử phải thất bại trước)**

Mở `https://localhost:5173`, bấm đăng nhập bằng Google, hoàn tất chọn tài khoản.
Expected: FAIL — callback trả lỗi trao đổi mã (`invalid_client`), không vào được ứng dụng.

- [ ] **Step 3: Khởi động lại Auth API**

Đóng cửa sổ console `dotnet run --project src\CloudDms.Auth.API` do `scripts/dev/start.ps1` mở, rồi chạy lại chính lệnh đó. Không dùng `Stop-Process` lên PID con, vì `dotnet run` sẽ sinh lại tiến trình và che mất việc dừng.

- [ ] **Step 4: Xác minh SSO đăng nhập được**

Lặp lại Step 2.
Expected: PASS — chuyển về `https://localhost:5173` với phiên đã đăng nhập; không còn `invalid_client`.

- [ ] **Step 5: Ghi nhận, không commit**

Không có thay đổi mã nguồn. Ghi kết quả vào ghi chú tạm để Task 9 dẫn lại.

---

### Task 2: Sửa `SupportsAllDrives` thiếu trong `UploadFileAsync`

`UploadFileAsync` là chỗ **duy nhất** trong `GoogleDriveStorageService` không bật `SupportsAllDrives`, nên nếu sau này dùng Shared Drive thì mọi thao tác khác chạy mà riêng tải tệp lên thất bại. Tách phần dựng request ra để kiểm thử được mà không gọi mạng.

**Files:**
- Modify: `src/CleanArchCqrs.Infrastructure/Services/Storage/GoogleDriveStorageService.cs:84-102`
- Create: `src/CleanArchCqrs.Infrastructure/Properties/AssemblyInfo.cs`
- Test: `tests/CleanArchCqrs.Tests/Services/Storage/GoogleDriveStorageServiceTests.cs`

**Interfaces:**
- Consumes: không.
- Produces: `internal FilesResource.CreateMediaUpload BuildUploadRequest(Stream stream, string fileName, string contentType, string? parentFolderId)` trên `GoogleDriveStorageService`. `UploadFileAsync` gọi nó rồi `await request.UploadAsync(cancellationToken)` như trước.

- [ ] **Step 1: Cho `CleanArchCqrs.Tests` thấy internal của Infrastructure**

Tạo `src/CleanArchCqrs.Infrastructure/Properties/AssemblyInfo.cs` với `[assembly: InternalsVisibleTo("CleanArchCqrs.Tests")]`, theo đúng mẫu `src/CloudDms.Auth.Infrastructure/Properties/AssemblyInfo.cs`.

- [ ] **Step 2: Viết phép thử thất bại**

```csharp
[Fact]
public void BuildUploadRequest_BatSupportsAllDrives()
{
    var sut = new GoogleDriveStorageService(ServiceAccountConfigJson);
    using var stream = new MemoryStream(new byte[] { 1 });

    var request = sut.BuildUploadRequest(stream, "a.txt", "text/plain", "parent-id");

    Assert.True(request.SupportsAllDrives);
    Assert.Equal("id, name, size", request.Fields);
    Assert.Equal(new[] { "parent-id" }, request.Body.Parents);
}

[Fact]
public void BuildUploadRequest_KhongCoParent_ThiParentsLaNull()
{
    var sut = new GoogleDriveStorageService(ServiceAccountConfigJson);
    using var stream = new MemoryStream(new byte[] { 1 });

    var request = sut.BuildUploadRequest(stream, "a.txt", "text/plain", null);

    Assert.Null(request.Body.Parents);
}
```

`ServiceAccountConfigJson` là một hằng số trong lớp test: JSON service account **hợp lệ về hình thức** với khóa RSA tự sinh trong test, không phải khóa thật. `GoogleCredential.FromStream` không gọi mạng nên dựng được offline.

- [ ] **Step 3: Chạy để xác nhận thất bại**

Run: `dotnet test tests/CleanArchCqrs.Tests --filter BuildUploadRequest`
Expected: FAIL do `BuildUploadRequest` chưa tồn tại (lỗi biên dịch).

- [ ] **Step 4: Tách `BuildUploadRequest` và bật `SupportsAllDrives`**

Chuyển phần dựng `fileMetadata` + `_driveService.Files.Create(...)` + `request.Fields` từ `UploadFileAsync` vào `BuildUploadRequest`, thêm `request.SupportsAllDrives = true`. `UploadFileAsync` giữ nguyên phần `UploadAsync`, kiểm tra `UploadStatus.Failed` và trả `request.ResponseBody.Id`.

- [ ] **Step 5: Chạy để xác nhận đạt**

Run: `dotnet test tests/CleanArchCqrs.Tests --filter BuildUploadRequest`
Expected: PASS, 2 tests.

- [ ] **Step 6: Chạy toàn bộ test để chắc không hồi quy**

Run: `dotnet test tests/CleanArchCqrs.Tests`
Expected: không có test nào mới thất bại so với trước khi sửa.

- [ ] **Step 7: Commit**

```bash
git add src/CleanArchCqrs.Infrastructure/Services/Storage/GoogleDriveStorageService.cs src/CleanArchCqrs.Infrastructure/Properties/AssemblyInfo.cs tests/CleanArchCqrs.Tests/Services/Storage/GoogleDriveStorageServiceTests.cs
git commit -m "fix(storage): bat SupportsAllDrives khi tai tep len Google Drive"
```

---

### Task 3: Đưa môi trường về đúng một provider active

`CreateTenantCommand.cs:58-71` chỉ tự cấp hạn mức khi có **đúng 1** provider active. Để nghiệm thu được nhánh đó, Local phải tạm tắt.

> **Ảnh hưởng cần biết trước:** tenant `CONGTYTH` có toàn bộ chuỗi allocation trên `Default Local Storage`. Khi Local tắt, upload/download của tenant đó thất bại (`UploadFileCommandHandler.cs:190` lọc `p.IsActive`). Dữ liệu không mất; Task 9 bật lại và xác minh.

**Files:**
- Create: `Cloud-DMS-FE/e2e/verify/env-providers.mjs`

**Interfaces:**
- Consumes: không.
- Produces: `Cloud-DMS-FE/e2e/verify/env-providers.mjs` — chạy `node e2e/verify/env-providers.mjs`, in bảng mọi provider kèm `IsActive`, và dòng cuối `ACTIVE_COUNT=<n>`. Task 5, 8, 9 dùng lại để kiểm tra bất biến số provider active.

- [ ] **Step 1: Viết kịch bản kiểm tra bất biến**

`env-providers.mjs` đăng nhập System Admin qua `https://localhost:8443` (lấy CSRF ở `GET /api/auth/csrf`, đăng nhập ở `POST /api/auth/login`), gọi `GET /api/admin/storage-providers`, in `Id`, `Name`, `Type`, `IsActive`, `TotalCapacityBytes`, rồi in `ACTIVE_COUNT=<số provider IsActive>`.

- [ ] **Step 2: Chạy, ghi lại trạng thái trước khi sửa**

Run: `node e2e/verify/env-providers.mjs`
Expected: `ACTIVE_COUNT=2` hoặc lớn hơn. Lưu nguyên đầu ra làm trạng thái gốc để Task 9 phục hồi đúng.

- [ ] **Step 3: Vô hiệu hóa mọi provider trừ Google Drive OAuth sẽ thêm ở Task 4**

Chạy trên `cloud_dms` (cổng 3307): `UPDATE StorageProviders SET IsActive = 0 WHERE IsActive = 1;`
Dùng dạng tham số dài của `mysql.exe` (`--host=`, `--port=`, `--user=`); dạng ngắn `-h127.0.0.1` bị phân tích sai thành host `127`.

- [ ] **Step 4: Xác minh đã không còn provider nào active**

Run: `node e2e/verify/env-providers.mjs`
Expected: `ACTIVE_COUNT=0`, và mọi dòng có `IsActive=false`.

- [ ] **Step 5: Commit kịch bản**

```bash
git add e2e/verify/env-providers.mjs
git commit -m "test(e2e): kich ban kiem tra bat bien so storage provider active"
```

---

### Task 4: Nghiệm thu thêm provider Google Drive bằng OAuth qua UI

**Files:**
- Create: `Cloud-DMS-FE/e2e/pages/StorageProviderPage.ts`
- Create: `Cloud-DMS-FE/e2e/specs/storage-provider-acceptance.spec.ts`
- Create: `Cloud-DMS-FE/e2e/verify/drive-state.mjs`

**Interfaces:**
- Consumes: `e2e/pages/LoginPage.ts` (`login(email, password)`, đã chờ điều hướng khỏi `/login`), `e2e/pages/SystemAdminPage.ts`.
- Produces:
  - `StorageProviderPage` với `openConnectModal()`, `fillGoogleDrive(configJson: string, name: string)`, `clickTest(): Promise<void>`, `readReportedCapacity(): Promise<{ total: number; used: number }>`, `submit()`.
  - `e2e/verify/drive-state.mjs` — `node e2e/verify/drive-state.mjs <folderId|root>` in dung lượng thật của tài khoản Drive và danh sách con của thư mục đó dạng `<name>\t<mimeType>\t<id>`, dòng cuối `DRIVE_LIMIT=<bytes>`. Task 5, 6, 7, 8 dùng lại.
  - Spec in ra stdout `PROVIDER_ID=<guid>` của provider vừa tạo. Task 5, 6, 8 dùng giá trị này.

- [ ] **Step 1: Viết `drive-state.mjs` và chứng minh nó đọc được số thật**

Đổi `GDRIVE_OAUTH_CONFIG_JSON` thành access token qua `POST https://oauth2.googleapis.com/token` (`grant_type=refresh_token`), rồi gọi `GET /drive/v3/about?fields=storageQuota,user(emailAddress)` và `GET /drive/v3/files?q='<folderId>' in parents and trashed=false`.

Run: `node e2e/verify/drive-state.mjs root`
Expected: `DRIVE_LIMIT=16106127360` — đúng số Google trả, không phải `16106127360` do hệ thống bịa.

- [ ] **Step 2: Viết phép thử UI thất bại**

Trong `storage-provider-acceptance.spec.ts`, test `'Thêm tài khoản Google Drive bằng OAuth'`:

```typescript
test('Thêm tài khoản Google Drive bằng OAuth', async ({ page }) => {
  const configJson = process.env.GDRIVE_OAUTH_CONFIG_JSON!;
  expect(configJson, 'thiếu GDRIVE_OAUTH_CONFIG_JSON').toBeTruthy();

  await new LoginPage(page).login('sysadmin@local.com', process.env.SYSADMIN_PASSWORD!);
  const providers = new StorageProviderPage(page);
  await providers.openConnectModal();
  await providers.fillGoogleDrive(configJson, 'Nghiem Thu GDrive OAuth');
  await providers.clickTest();

  const { total } = await providers.readReportedCapacity();
  expect(total).toBe(16106127360);

  await providers.submit();
  await expect(page.getByText('Nghiem Thu GDrive OAuth')).toBeVisible({ timeout: 15_000 });
});
```

`ConnectProviderModal.tsx` mặc định `providerType = 1` (Google Drive) nên không cần chọn loại.

- [ ] **Step 3: Chạy để xác nhận thất bại**

Run: `npx playwright test e2e/specs/storage-provider-acceptance.spec.ts -g "OAuth"`
Expected: FAIL — `StorageProviderPage` chưa tồn tại.

- [ ] **Step 4: Hiện thực `StorageProviderPage`**

Điều hướng từ `AdminHubView`: các thẻ là `<div onClick>`, không phải `<button>`, nên dùng `getByText` thay vì `getByRole('button')` — cùng lý do đã sửa `SystemAdminPage.navigateToTenants`.

- [ ] **Step 5: Chạy để xác nhận đạt, và in ra `PROVIDER_ID`**

Run: `npx playwright test e2e/specs/storage-provider-acceptance.spec.ts -g "OAuth"`
Expected: PASS. Spec in `PROVIDER_ID=<guid>` của provider vừa tạo (đọc từ `GET /api/admin/storage-providers`).

- [ ] **Step 6: Xác minh secret được mã hóa khi lưu (Review Focus #5)**

Truy vấn `SELECT ConfigEncrypted FROM StorageProviders WHERE Id = '<PROVIDER_ID>';`
Expected: chuỗi không chứa `client_secret` và không chứa `GOCSPX`. Nếu thấy dạng rõ → dừng lại, đây là lỗi bảo mật chặn nghiệm thu.

- [ ] **Step 7: Phép thử thông tin xác thực đã bị thu hồi (Review Focus #1)**

Thêm test `'Từ chối refresh token sai và không tạo provider rác'`: lặp lại luồng với `refresh_token` bị sửa một ký tự, bấm kiểm tra kết nối.
Expected: UI hiện thông báo lỗi; `GET /api/admin/storage-providers` không tăng số bản ghi.

- [ ] **Step 8: Commit**

```bash
git add e2e/pages/StorageProviderPage.ts e2e/specs/storage-provider-acceptance.spec.ts e2e/verify/drive-state.mjs
git commit -m "test(e2e): nghiem thu them storage provider Google Drive qua OAuth"
```

---

### Task 5: Nghiệm thu `CreateTenant` với đúng một provider

> **Đã xác minh khi lập kế hoạch:** `CreateTenantModal.tsx:56` gửi `storageProviderId`, nhưng `TenantsController.cs:47-50` chỉ chuyển `Name`, `StorageAllocated`, `Description` vào `CreateTenantCommand` — **lựa chọn provider của người dùng bị bỏ qua trong im lặng**. Đây chính là lý do phải dùng bất biến "đúng một provider active" thay vì chọn provider trên giao diện. Task này nghiệm thu hành vi hiện tại và ghi nhận khiếm khuyết, không sửa nó.

**Files:**
- Modify: `Cloud-DMS-FE/e2e/specs/storage-provider-acceptance.spec.ts`
- Create: `Cloud-DMS-FE/e2e/verify/tenant-quota-state.mjs`

**Interfaces:**
- Consumes: `drive-state.mjs`, `env-providers.mjs` (Task 3, 4); `e2e/pages/SystemAdminPage.ts` — `navigateToTenants()` và `createTenantWithAdmin({ tenantName, firstName, lastName, email, quotaGb? })`, đã có sẵn; `quotaGb` điền vào `input[placeholder="50"]`, và phương thức tự chọn `<select>` provider đầu tiên nếu có nhiều hơn một tùy chọn.
- Produces: `e2e/verify/tenant-quota-state.mjs` — `node e2e/verify/tenant-quota-state.mjs <tenantId>` in `TENANT_QUOTA=<bytes>`, `TENANT_USED=<bytes>`, mỗi dòng `ALLOC <ownerKind> <providerName> <grantedBytes> <usedBytes>`, và mỗi dòng `EXTFOLDER <nodeId> <externalFolderId>`. Task 6, 7, 8 dùng lại.

- [ ] **Step 1: Xác nhận bất biến một provider active**

Run: `node e2e/verify/env-providers.mjs`
Expected: `ACTIVE_COUNT=1`, và dòng duy nhất là provider của Task 4.

- [ ] **Step 2: Viết phép thử thất bại**

Thêm test `'Tạo tổ chức với một provider thì tự cấp hạn mức trên Google Drive'`:

```typescript
const FIVE_GIB = 5368709120;
const stamp = Date.now().toString().slice(-5);
const tenantName = `Nghiem Thu Drive ${stamp}`;

await admin.navigateToTenants();
await admin.createTenantWithAdmin({ tenantName, firstName: 'Nghiem', lastName: 'Thu', email: `ta${stamp}@example.com`, quotaGb: 5 });

const tenant = await findTenantByName(page, tenantName);
expect(tenant.storageQuotaBytes).toBe(FIVE_GIB);
console.log(`TENANT_ID=${tenant.id}`);
```

`findTenantByName(page, name)` là hàm trợ giúp trong chính tệp spec: gọi `GET /api/admin/tenants` bằng `page.request` với token của phiên hiện tại và trả về bản ghi khớp tên.

Khẳng định `5368709120` chính là điểm nghiệm thu: với hai provider active, `CreateTenantCommand.cs:64` không vào nhánh cấp hạn mức nên giá trị là `0`.

- [ ] **Step 3: Chứng minh phép thử có hiệu lực (mutation check)**

Bật tạm provider thứ hai: `UPDATE StorageProviders SET IsActive = 1 WHERE Name = 'Default Local Storage';`
Run: `npx playwright test e2e/specs/storage-provider-acceptance.spec.ts -g "Tạo tổ chức"`
Expected: FAIL với `storageQuotaBytes` nhận `0` thay vì `5368709120`.
Sau đó tắt lại Local và chạy lại.
Expected: PASS. Không làm bước này thì không biết phép thử có thật sự kiểm tra điều gì.

- [ ] **Step 4: Viết `tenant-quota-state.mjs`**

Truy vấn `Tenants`, `QuotaAllocations` (kèm `StorageProviders.Name`), `ExternalFolders` cho tenant đó, in theo định dạng ở khối Interfaces.

- [ ] **Step 5: Xác minh chuỗi hạn mức và thư mục trong DB**

Run: `node e2e/verify/tenant-quota-state.mjs <TENANT_ID>`
Expected: `TENANT_QUOTA=5368709120`; đúng một dòng `ALLOC Tenant "Nghiem Thu GDrive OAuth" 5368709120 0`; ít nhất một dòng `EXTFOLDER`.

- [ ] **Step 6: Xác minh thư mục có thật trên Google Drive**

Run: `node e2e/verify/drive-state.mjs <externalFolderId của thư mục gốc tenant>`
Expected: thư mục tồn tại, tên khớp mã tenant. Đây là bước phân biệt kết quả thật với kết quả ảo — `GrantTenantStorageQuotaCommand.cs:83-99` bọc việc tạo thư mục trong `try/catch`, nên DB có thể có hạn mức mà Drive không có gì.

- [ ] **Step 7: Xác minh lựa chọn provider trên UI bị bỏ qua**

Bật tạm `Default Local Storage`, mở modal tạo tổ chức, chọn **Google Drive** trong `<select>` provider, tạo tenant với 5 GB.
Expected: `TENANT_QUOTA=0` và không có dòng `ALLOC` nào — chứng minh `storageProviderId` không tới được handler. Ghi con số này vào báo cáo Task 9. Tắt lại Local sau khi xong.

- [ ] **Step 8: Commit**

```bash
git add e2e/specs/storage-provider-acceptance.spec.ts e2e/verify/tenant-quota-state.mjs
git commit -m "test(e2e): nghiem thu tao to chuc tu cap han muc tren Google Drive"
```

---

### Task 6: Nghiệm thu cấp và điều chỉnh hạn mức tường minh

**Files:**
- Create: `Cloud-DMS-FE/e2e/verify/quota-grant-flow.mjs`

**Interfaces:**
- Consumes: `tenant-quota-state.mjs`, `drive-state.mjs`.
- Produces: `e2e/verify/quota-grant-flow.mjs` — nhận `<tenantId> <providerId>`, chạy ba thao tác và in `STEP <tên> <httpStatus> <quotaBytes>` cho từng cái.

- [ ] **Step 1: Viết kịch bản gọi ba thao tác hạn mức**

`POST /api/admin/tenants/{tenantId}/quota/grant` với `{ storageProviderId, bytes }`; `PUT /api/admin/tenants/{tenantId}/quota` với `{ storageProviderId, quotaBytes }`; `POST /api/admin/tenants/{tenantId}/quota/reduce`. Cả ba thuộc policy `system.manage`.

- [ ] **Step 2: Chạy, xác minh hạn mức đổi đúng trong DB**

Run: `node e2e/verify/quota-grant-flow.mjs <tenantId> <providerId>` rồi `node e2e/verify/tenant-quota-state.mjs <tenantId>`
Expected: `TENANT_QUOTA` khớp giá trị cuối cùng mà kịch bản đặt; `ALLOC Tenant` cũng khớp. Hai con số lệch nhau là lỗi đồng bộ, không phải đạt.

- [ ] **Step 3: Phép thử cấp hạn mức khi thư mục Drive không tạo được (Review Focus #3)**

Xóa thư mục gốc tenant trên Drive (`DELETE /drive/v3/files/<id>`), xóa dòng `ExternalFolders` tương ứng, rồi gọi lại `POST /quota/grant`.
Expected: ghi lại **hành vi quan sát được**. Nếu trả 200 mà không có thư mục mới trên Drive thì đây là khiếm khuyết cần nêu trong báo cáo Task 9, không phải lý do dừng nghiệm thu — hành vi này đã nằm trong mã nguồn từ trước.

- [ ] **Step 4: Phục hồi thư mục gốc tenant**

Gọi lại `POST /quota/grant` với 0 byte hoặc cấp lại 5 GiB cho tới khi `tenant-quota-state.mjs` in lại một dòng `EXTFOLDER`, và `drive-state.mjs` thấy thư mục trên Drive. Task 7 cần thư mục này.

- [ ] **Step 5: Phép thử cấp vượt dung lượng thật (Review Focus #2)**

Gọi `POST /quota/grant` với `bytes = 21474836480` (20 GiB) trên tài khoản Drive chỉ còn ~11 GiB trống.
Expected: bị từ chối (4xx); `tenant-quota-state.mjs` cho thấy `TENANT_QUOTA` **không đổi** và không sinh `ALLOC` mới. Nếu được chấp nhận, ghi vào báo cáo là khiếm khuyết nghiêm trọng kèm con số `ProviderCapacity.AvailableForGrant` tính ra.

- [ ] **Step 6: Commit**

```bash
git add e2e/verify/quota-grant-flow.mjs
git commit -m "test(e2e): nghiem thu cap va dieu chinh han muc tenant tren Google Drive"
```

---

### Task 7: Nghiệm thu tải tệp lên thật trên Google Drive

`QuotaPlacementService.PickAsync` chỉ nạp allocation lá `OwnerKind ∈ {User, DepartmentShared}`. Hạn mức cấp cho tenant ở Task 5 **không đủ** để upload — cần đủ chuỗi tenant → phòng ban → ví cá nhân. `SetupDepartmentCommandHandler` (dòng 184 và 197) tạo cả hai cấp dưới trong một lần gọi, nên không cần lời mời thứ ba.

> **Hai bước phải do con người làm:** mở liên kết thư mời của Tenant Admin, và của Department Admin. Dùng `getInvitationLink(roleName, envVarName)` trong `e2e/helpers/invitationPrompt.ts` — nó đọc biến môi trường trước, nếu trống thì hỏi ở terminal.

**Files:**
- Create: `Cloud-DMS-FE/e2e/specs/storage-provider-upload.spec.ts`
- Create: `Cloud-DMS-FE/e2e/verify/uploaded-file-state.mjs`

**Interfaces:**
- Consumes: `getInvitationLink` từ `e2e/helpers/invitationPrompt.ts`; `tenant-quota-state.mjs`, `drive-state.mjs`.
- Produces: `e2e/verify/uploaded-file-state.mjs` — nhận `<fileEntryId>`, in `OBJECT_KEY=<storageObjectKey>`, `SIZE_DB=<bytes>`, `SIZE_DRIVE=<bytes>`, `DRIVE_OK=<true|false>`.

- [ ] **Step 1: Viết phép thử thất bại cho upload**

Trong `storage-provider-upload.spec.ts`:

```typescript
test('Tải tệp lên thật trên Google Drive', async ({ page }) => {
  // Tenant Admin kích hoạt lời mời
  const tenantAdminLink = await getInvitationLink('Tenant Admin', 'TENANT_ADMIN_INVITE_LINK');
  // ... đặt mật khẩu, đăng nhập
  // Tenant Admin mời Department Admin kèm ví 2 GiB
  // Department Admin kích hoạt lời mời
  const deptAdminLink = await getInvitationLink('Department Admin', 'DEPT_ADMIN_INVITE_LINK');
  // Department Admin thiết lập phòng ban, ví cá nhân 1 GiB
  // Department Admin tải lên nghiem-thu.txt
  const fileId = await uploadAndGetFileEntryId(page, 'nghiem-thu.txt');
  expect(fileId).toBeTruthy();
});
```

Hạn mức: ví Department Admin `2147483648`, ví cá nhân `1073741824`.

- [ ] **Step 2: Chạy để xác nhận thất bại**

Run: `npx playwright test e2e/specs/storage-provider-upload.spec.ts`
Expected: FAIL — các bước chưa hiện thực.

- [ ] **Step 3: Hiện thực luồng Tenant Admin**

`POST /api/tenant/{tenantId}/department-admins` để mời Trưởng phòng kèm ví hạn mức, hoặc luồng UI tương đương.

- [ ] **Step 4: Hiện thực luồng Department Admin thiết lập phòng ban**

`POST /api/department/setup` với `{ Name, Code, RetentionDays: 30, AdminPersonalQuotaBytes: 1073741824 }`, policy `department.manage`.

- [ ] **Step 5: Xác minh có allocation lá trước khi upload**

Run: `node e2e/verify/tenant-quota-state.mjs <tenantId>`
Expected: có dòng `ALLOC Department ... 2147483648` **và** dòng `ALLOC User ... 1073741824`. Thiếu dòng `ALLOC User` thì upload sẽ trả `QuotaMessages.NoPart` — xử lý trước khi chạy tiếp.

- [ ] **Step 6: Hiện thực và chạy upload**

Run: `npx playwright test e2e/specs/storage-provider-upload.spec.ts`
Expected: PASS, in ra `FILE_ENTRY_ID=<guid>`.

- [ ] **Step 7: Xác minh tệp tồn tại thật trên Google Drive**

Run: `node e2e/verify/uploaded-file-state.mjs <FILE_ENTRY_ID>`
Expected: `DRIVE_OK=true` và `SIZE_DRIVE` bằng `SIZE_DB`. Đây là bằng chứng nghiệm thu quan trọng nhất của cả kế hoạch: tệp hiện diện trên Google Drive với đúng số byte, truy ra từ `StorageObjectKey` trong DB.

- [ ] **Step 8: Xác minh mức sử dụng được cộng dồn lên cả ba cấp**

Run: `node e2e/verify/tenant-quota-state.mjs <tenantId>`
Expected: `UsedBytes` tăng đúng kích thước tệp ở cả allocation `User`, `Department` và `Tenant`.

- [ ] **Step 9: Phép thử vô hiệu hóa provider khi đang có allocation (Review Focus #4)**

Đặt `UPDATE StorageProviders SET IsActive = 0 WHERE Id = '<providerId>';`, thử tải lên tệp thứ hai, rồi bật lại.
Expected: thông báo lỗi nghiệp vụ "Nhà cung cấp lưu trữ được phân bổ không tồn tại hoặc đã bị vô hiệu hóa." (`UploadFileCommandHandler.cs:192`), mã 4xx, **không** phải 500 và không phải tệp rỗng trên Drive.

- [ ] **Step 10: Commit**

```bash
git add e2e/specs/storage-provider-upload.spec.ts e2e/verify/uploaded-file-state.mjs
git commit -m "test(e2e): nghiem thu tai tep len that tren Google Drive"
```

---

### Task 8: Nghiệm thu nhánh service account và ghi nhận dung lượng ảo

Nhánh `type == "service_account"` (`GoogleDriveStorageService.cs:37-43`) phủ được thêm provider, tạo thư mục và cấp hạn mức, nhưng **không** phủ được upload. Task này chứng minh ranh giới đó bằng số, thay vì chỉ nói.

**Files:**
- Create: `Cloud-DMS-FE/e2e/verify/service-account-limits.mjs`
- Modify: `Cloud-DMS-FE/e2e/specs/storage-provider-acceptance.spec.ts`

**Interfaces:**
- Consumes: `drive-state.mjs`, `tenant-quota-state.mjs`, `env-providers.mjs`.
- Produces: `e2e/verify/service-account-limits.mjs` — in `SA_LIMIT_FROM_GOOGLE=<bytes>`, `SA_REPORTED_BY_APP=<bytes>`, `SA_UPLOAD_STATUS=<http>`, `SA_UPLOAD_REASON=<reason>`.

Task này cấp hạn mức **tường minh**, không qua nhánh tự cấp của `CreateTenant`, nên không cần giữ bất biến một provider active.

- [ ] **Step 1: Thêm provider service account qua UI**

Lặp luồng Task 4 với `GDRIVE_SA_CONFIG_JSON`, tên `Nghiem Thu GDrive ServiceAccount`.
Expected: thêm thành công, UI báo dung lượng `16106127360`.

- [ ] **Step 2: Viết kịch bản chứng minh con số đó là ảo**

`service-account-limits.mjs` dùng luồng JWT bearer (`grant_type=urn:ietf:params:oauth:grant-type:jwt-bearer`, ký RS256 bằng `private_key` trong JSON) để gọi trực tiếp `GET /drive/v3/about?fields=storageQuota`, và so với con số hệ thống báo.

- [ ] **Step 3: Chạy và xác minh khoảng cách giữa thật và ảo**

Run: `node e2e/verify/service-account-limits.mjs`
Expected: `SA_LIMIT_FROM_GOOGLE=0` trong khi `SA_REPORTED_BY_APP=16106127360`. Chênh lệch này đúng là hằng số `15 GiB` ở `GoogleDriveStorageService.cs:197-199` và `ProviderCapacity.DefaultCapacityBytes`.

- [ ] **Step 4: Xác minh upload bằng service account thất bại, và thất bại vì lý do gì**

Vẫn trong cùng kịch bản: tạo thư mục (kỳ vọng thành công) rồi tải lên một tệp nhỏ.
Expected: `SA_UPLOAD_STATUS=403`, `SA_UPLOAD_REASON=storageQuotaExceeded`. Kịch bản phải tự xóa thư mục thử sau khi xong.

- [ ] **Step 5: Nghiệm thu phần làm được của service account**

Tạo tenant thứ hai, cấp hạn mức 1 GiB **tường minh** trên provider service account qua `POST /quota/grant`, rồi `node e2e/verify/drive-state.mjs <externalFolderId>`.
Expected: thư mục tenant tồn tại thật trên Drive, `ALLOC Tenant` đúng `1073741824`. Thêm provider, tạo thư mục, cấp hạn mức: đạt. Upload: không phủ được, có lý do từ chính Google.

- [ ] **Step 6: Commit**

```bash
git add e2e/verify/service-account-limits.mjs e2e/specs/storage-provider-acceptance.spec.ts
git commit -m "test(e2e): nghiem thu nhanh service account va ghi nhan dung luong ao"
```

---

### Task 9: Chuyển sang giai đoạn B — đổi email System Admin và thêm storage 2

**Files:**
- Modify: `src/CloudDms.Auth.Infrastructure/Persistence/AuthDevSeeder.cs:26`
- Modify: `src/CleanArchCqrs.Infrastructure/Persistence/DbInitializer.cs:387`
- Create: `Cloud-DMS-FE/e2e/verify/drive-tree.mjs`

**Interfaces:**
- Consumes: `env-providers.mjs`, `drive-state.mjs`.
- Produces: `e2e/verify/drive-tree.mjs` — `node e2e/verify/drive-tree.mjs <rootFolderId> [--account=1|2]` in cây thư mục lồng nhau dạng `<độ sâu>\t<tên>\t<id>`, dòng cuối `NODE_COUNT=<n>`. Task 10-13 dùng để khẳng định cấu trúc, thay vì chỉ kiểm tra một folder rời.

- [ ] **Step 1: Lấy refresh token cho storage 2 (điều kiện tiên quyết, chủ dự án làm)**

Trên một tài khoản Google **khác**: vào Google Cloud Console của project `clouddms-511004`, thêm tài khoản đó vào danh sách test user của OAuth consent screen, rồi dùng OAuth Playground (`https://developers.google.com/oauthplayground`) với scope `https://www.googleapis.com/auth/drive`, bật *Use your own OAuth credentials* với `client_id` và `client_secret` hiện có, đăng nhập bằng tài khoản thứ hai và đổi lấy refresh token.
Đặt vào `GDRIVE_OAUTH2_CONFIG_JSON` dưới dạng `{"client_id":"...","client_secret":"...","refresh_token":"..."}`.
Expected: `node e2e/verify/drive-state.mjs root --account=2` in `DRIVE_LIMIT=<bytes>` và email của tài khoản thứ hai. Chú ý viết đúng khoá `refresh_token` — lần trước bị sai thành `refesh_token`.

- [ ] **Step 2: Đổi email System Admin trong cả hai seeder**

`AuthDevSeeder.cs:26`: `const string email = "KAYT1206.JS@GMAIL.COM";` (dạng chuẩn hoá chữ hoa, vì dòng 28 so khớp `NormalizedEmail`).
`DbInitializer.cs:387`: `var devSysAdminEmail = "kayt1206.js@gmail.com";`
Không đổi GUID `a1b2c3d4-0000-0000-0000-000000000001` ở `DbInitializer.cs:400` và `AuthDevSeeder.SysAdminUserId` — nó là mối nối danh tính giữa hai dịch vụ.

- [ ] **Step 3: Cập nhật cơ sở dữ liệu đang có**

Cả hai seeder chỉ chạy khi bản ghi chưa tồn tại, nên phải sửa trực tiếp, khoá theo GUID chứ không theo email:
- `cloud_dms_auth` (cổng 3308): `UPDATE Identities SET NormalizedEmail = 'KAYT1206.JS@GMAIL.COM' WHERE UserId = 'a1b2c3d4-0000-0000-0000-000000000001';`
- `cloud_dms` (cổng 3307): `UPDATE Users SET Email = 'kayt1206.js@gmail.com' WHERE Id = 'a1b2c3d4-0000-0000-0000-000000000001';`

Nếu bảng `Identities` còn cột email dạng chưa chuẩn hoá thì cập nhật cùng lúc.

- [ ] **Step 4: Xác minh đăng nhập cả hai đường**

Đăng nhập bằng mật khẩu với `kayt1206.js@gmail.com` + `SYSADMIN_PASSWORD`, rồi đăng xuất và đăng nhập bằng Google SSO với cùng tài khoản đó.
Expected: cả hai vào được và đều mang quyền System Admin.
Nếu gặp HTTP 503, nguyên nhân đã biết là lệch giữa `OutboxMessages` và `Identities`; chạy `Reset-AuthOutbox` trong `scripts/dev/start.ps1` rồi thử lại. Nếu không khôi phục được, hoàn tác Step 3 và dừng — đây là điều kiện chặn.

- [ ] **Step 5: Khôi phục trạng thái provider cho giai đoạn B**

Bật lại đúng những provider đang active trước Task 3 (dùng đầu ra đã lưu ở Task 3 Step 2), giữ provider OAuth của Task 4.
Run: `node e2e/verify/env-providers.mjs`
Expected: `ACTIVE_COUNT >= 1` và provider OAuth của Task 4 có `IsActive=true`. Bất biến "đúng 1 provider" của giai đoạn A chấm dứt ở đây.

- [ ] **Step 6: Viết `drive-tree.mjs` và xác minh nó đọc được cây hiện có**

Run: `node e2e/verify/drive-tree.mjs <RootFolderId của provider Task 4>`
Expected: in ra cây có folder tenant của Task 5 làm con trực tiếp.

- [ ] **Step 7: Commit**

```bash
git add src/CloudDms.Auth.Infrastructure/Persistence/AuthDevSeeder.cs src/CleanArchCqrs.Infrastructure/Persistence/DbInitializer.cs
git commit -m "chore(seed): doi email System Admin dev sang kayt1206.js@gmail.com"
```

---

### Task 10: Kịch bản bước 1 — hiển thị dung lượng và thêm storage 2

**Files:**
- Create: `Cloud-DMS-FE/e2e/specs/acceptance-scenario.spec.ts`

**Interfaces:**
- Consumes: `StorageProviderPage` (Task 4), `drive-state.mjs`, `env-providers.mjs`, `drive-tree.mjs`.
- Produces: spec in `STORAGE2_PROVIDER_ID=<guid>`. Task 11 dùng giá trị này.

- [ ] **Step 1: Viết phép thử thất bại**

Test `'Bước 1: trang Storage Providers hiển thị dung lượng và thêm được storage 2'`:

```typescript
await new LoginPage(page).login('kayt1206.js@gmail.com', process.env.SYSADMIN_PASSWORD!);
await page.getByText('Storage Providers').click();

// Provider của System Admin hiển thị đúng dung lượng thật của Drive tài khoản đó
await expect(page.getByText('Nghiem Thu GDrive OAuth')).toBeVisible();
const shown = await providers.readListedCapacity('Nghiem Thu GDrive OAuth');
expect(shown.total).toBe(16106127360);

// Thêm storage 2
await providers.openConnectModal();
await providers.fillGoogleDrive(process.env.GDRIVE_OAUTH2_CONFIG_JSON!, 'Storage 2');
await providers.clickTest();
await providers.submit();
await expect(page.getByText('Storage 2')).toBeVisible({ timeout: 15_000 });
```

Thêm `readListedCapacity(name: string): Promise<{ total: number; used: number }>` vào `StorageProviderPage`.

- [ ] **Step 2: Chạy để xác nhận thất bại**

Run: `npx playwright test e2e/specs/acceptance-scenario.spec.ts -g "Bước 1"`
Expected: FAIL — `readListedCapacity` chưa tồn tại.

- [ ] **Step 3: Hiện thực `readListedCapacity` và chạy lại**

Run: `npx playwright test e2e/specs/acceptance-scenario.spec.ts -g "Bước 1"`
Expected: PASS, in `STORAGE2_PROVIDER_ID=<guid>`.

- [ ] **Step 4: Xác minh dung lượng hiển thị là số thật của tài khoản thứ hai**

Run: `node e2e/verify/drive-state.mjs root --account=2`
Expected: `DRIVE_LIMIT` khớp con số mà UI hiển thị cho `Storage 2`. Lệch nhau, hoặc đúng bằng `16106127360` của tài khoản thứ nhất, nghĩa là UI đang hiển thị sai provider.

- [ ] **Step 5: Commit**

```bash
git add e2e/specs/acceptance-scenario.spec.ts e2e/pages/StorageProviderPage.ts
git commit -m "test(e2e): kich ban buoc 1 - hien thi dung luong va them storage 2"
```

---

### Task 11: Kịch bản bước 2 — Tenant Admin Nguyễn Văn Đạt và 10 GB từ storage 2

Với 2 provider active, `CreateTenant` **không** tự cấp hạn mức (`CreateTenantCommand.cs:64`), và lựa chọn provider trên modal bị bỏ qua (`TenantsController.cs:47-50`). Hạn mức 10 GB phải cấp tường minh qua `POST /quota/grant` với `storageProviderId` của storage 2.

**Files:**
- Modify: `Cloud-DMS-FE/e2e/specs/acceptance-scenario.spec.ts`

**Interfaces:**
- Consumes: `STORAGE2_PROVIDER_ID` (Task 10); `SystemAdminPage.createTenantWithAdmin(...)`; `tenant-quota-state.mjs`, `drive-tree.mjs`.
- Produces: spec in `ACCEPT_TENANT_ID=<guid>` và `ACCEPT_TENANT_CODE=<code>`. Task 12, 13 dùng.

- [ ] **Step 1: Viết phép thử thất bại**

Test `'Bước 2: tạo Tenant Admin và cấp 10 GB từ storage 2'`:

```typescript
const TEN_GB = 10737418240;

await admin.navigateToTenants();
await admin.createTenantWithAdmin({
  tenantName: 'Cong ty Nguyen Van Dat',
  firstName: 'Đạt', lastName: 'Nguyễn Văn',
  email: 'smartbuyfpttechnology@gmail.com',
});

const tenant = await findTenantByName(page, 'Cong ty Nguyen Van Dat');
expect(tenant.storageQuotaBytes).toBe(0);           // 2 provider active → chưa tự cấp

await grantTenantQuota(page, tenant.id, storage2Id, TEN_GB);
const after = await findTenantByName(page, 'Cong ty Nguyen Van Dat');
expect(after.storageQuotaBytes).toBe(TEN_GB);
```

`grantTenantQuota(page, tenantId, providerId, bytes)` gọi `POST /api/admin/tenants/{tenantId}/quota/grant`.

- [ ] **Step 2: Chạy để xác nhận thất bại, rồi hiện thực và chạy lại**

Run: `npx playwright test e2e/specs/acceptance-scenario.spec.ts -g "Bước 2"`
Expected: FAIL trước khi có `grantTenantQuota`, PASS sau đó, và in `ACCEPT_TENANT_ID` + `ACCEPT_TENANT_CODE`.

- [ ] **Step 3: Xác minh hạn mức nằm đúng trên storage 2**

Run: `node e2e/verify/tenant-quota-state.mjs <ACCEPT_TENANT_ID>`
Expected: `TENANT_QUOTA=10737418240`; đúng một dòng `ALLOC Tenant "Storage 2" 10737418240 0`. Nếu tên provider là provider của Task 4 thì hạn mức đã cấp sai tài khoản — không đạt.

- [ ] **Step 4: Xác minh folder tenant tồn tại thật trên Drive của tài khoản thứ hai**

Run: `node e2e/verify/drive-tree.mjs <RootFolderId của Storage 2> --account=2`
Expected: có folder tên đúng `ACCEPT_TENANT_CODE` ở độ sâu 1. Đây là phần "folder được tạo trong Google Drive bên ngoài với tên của tenant" của kịch bản; tên folder là **mã tenant**, không phải tên đầy đủ — ghi vào báo cáo.

- [ ] **Step 5: Commit**

```bash
git add e2e/specs/acceptance-scenario.spec.ts
git commit -m "test(e2e): kich ban buoc 2 - tenant admin va cap 10GB tu storage 2"
```

---

### Task 12: Kịch bản bước 3 — Department Admin, kho chung và kho riêng

**Files:**
- Modify: `Cloud-DMS-FE/e2e/specs/acceptance-scenario.spec.ts`
- Create: `Cloud-DMS-FE/e2e/verify/file-location.mjs`

**Interfaces:**
- Consumes: `ACCEPT_TENANT_ID`, `ACCEPT_TENANT_CODE` (Task 11); `getInvitationLink`; `tenant-quota-state.mjs`, `drive-tree.mjs`, `uploaded-file-state.mjs` (Task 7).
- Produces: `e2e/verify/file-location.mjs` — `node e2e/verify/file-location.mjs <fileEntryId>` in `PARENT_FOLDER_NAME=<tên folder cha trên Drive>` và `PARENT_FOLDER_ID=<id>`, truy từ `StorageObjectKey` qua Drive API. Task 13 dùng lại.
- Produces: spec in `ACCEPT_DEPT_ID`, `ACCEPT_DEPT_CODE`, `ACCEPT_DEPTADMIN_USER_ID`.

- [ ] **Step 1: Tenant Admin kích hoạt lời mời (bước thủ công)**

`const link = await getInvitationLink('Tenant Admin Nguyễn Văn Đạt', 'TENANT_ADMIN_INVITE_LINK');` rồi đặt mật khẩu và đăng nhập.

- [ ] **Step 2: Viết phép thử thất bại cho tạo Department Admin và cấp 5 GB**

Test `'Bước 3: Department Admin Hoàng Văn An với kho chung 5 GB và kho riêng 2 GB'`, tạo qua `POST /api/tenant/{tenantId}/department-admins` với họ tên **Hoàng Văn An**, email `anhthichemquaroi@gmail.com`, ví hạn mức `5368709120`.

- [ ] **Step 3: Department Admin kích hoạt lời mời và thiết lập phòng ban (bước thủ công)**

`getInvitationLink('Department Admin Hoàng Văn An', 'DEPT_ADMIN_INVITE_LINK')`, rồi `POST /api/department/setup` với `{ Name, Code, RetentionDays: 30, AdminPersonalQuotaBytes: 2147483648 }`.

- [ ] **Step 4: Xác minh chuỗi hạn mức đủ ba cấp**

Run: `node e2e/verify/tenant-quota-state.mjs <ACCEPT_TENANT_ID>`
Expected: `ALLOC Tenant "Storage 2" 10737418240`, `ALLOC Department ... 5368709120`, `ALLOC User ... 2147483648`. Thiếu dòng `ALLOC User` thì upload kho riêng sẽ trả `QuotaMessages.NoPart`.

- [ ] **Step 5: Xác minh cấu trúc folder trên Drive**

Run: `node e2e/verify/drive-tree.mjs <RootFolderId của Storage 2> --account=2`
Expected, đúng theo cây mà mã nguồn tạo:
- độ sâu 1: `<ACCEPT_TENANT_CODE>`
- độ sâu 2: `<ACCEPT_TENANT_CODE>-<ACCEPT_DEPT_CODE>`
- độ sâu 3: `<...>-shared` (kho chung) và `<...>-<ACCEPT_DEPTADMIN_USER_ID không dấu gạch>` (kho riêng)

Folder kho riêng mang GUID, **không** mang tên "Hoàng Văn An", và nằm ở độ sâu 3 chứ không phải con trực tiếp của folder tenant. Hai điểm này đã được quyết định nghiệm thu như hiện trạng; ghi vào báo cáo.

- [ ] **Step 6: Upload lên kho riêng, xác minh tệp nằm đúng folder**

Tải `kho-rieng.txt` lên kho riêng qua UI.
Run: `node e2e/verify/file-location.mjs <fileEntryId>`
Expected: `PARENT_FOLDER_NAME` kết thúc bằng GUID của Department Admin, **không** phải `-shared`.

- [ ] **Step 7: Upload lên kho chung, xác minh tệp nằm đúng folder khác**

Tải `kho-chung.txt` lên kho chung.
Run: `node e2e/verify/file-location.mjs <fileEntryId>`
Expected: `PARENT_FOLDER_NAME` kết thúc bằng `-shared`, và `PARENT_FOLDER_ID` **khác** của Step 6. Hai tệp vào cùng một folder nghĩa là kho riêng và kho chung không tách thật — không đạt.

- [ ] **Step 8: Nghiệm thu 3.1 — sửa tệp ở kho chung**

Thay nội dung `kho-chung.txt` qua luồng thay thế tệp.
Run: `node e2e/verify/uploaded-file-state.mjs <fileEntryId>`
Expected: `SIZE_DRIVE` bằng `SIZE_DB` và bằng kích thước nội dung mới.

- [ ] **Step 9: Nghiệm thu 3.1 — xoá mềm tệp ở kho chung**

`DELETE /api/files/{id}` rồi `GET /api/files/trash`.
Expected: tệp xuất hiện trong thùng rác; `node e2e/verify/file-location.mjs <fileEntryId>` cho thấy tệp **vẫn còn** trên Drive (xoá mềm, chưa xoá vật lý). Sau đó khôi phục và xác minh nó trở lại kho chung.

- [ ] **Step 10: Commit**

```bash
git add e2e/specs/acceptance-scenario.spec.ts e2e/verify/file-location.mjs
git commit -m "test(e2e): kich ban buoc 3 - department admin, kho chung va kho rieng"
```

---

### Task 13: Kịch bản bước 4 — Employee Chử Hữu Thành

**Files:**
- Modify: `Cloud-DMS-FE/e2e/specs/acceptance-scenario.spec.ts`

**Interfaces:**
- Consumes: `ACCEPT_DEPT_ID`, `ACCEPT_DEPT_CODE`, `ACCEPT_TENANT_CODE` (Task 11, 12); `getInvitationLink`; `drive-tree.mjs`, `tenant-quota-state.mjs`.
- Produces: không.

- [ ] **Step 1: Viết phép thử thất bại**

Test `'Bước 4: tạo Employee Chử Hữu Thành và cấp 3 GB'`: Department Admin tạo nhân viên họ tên **Chử Hữu Thành**, email `thanhchhe161893@fpt.edu.vn`, hạn mức `3221225472`.

- [ ] **Step 2: Chạy, xác nhận có thư mời được phát hành**

Run: `npx playwright test e2e/specs/acceptance-scenario.spec.ts -g "Bước 4"`
Expected: PASS phần tạo; `CreateEmployeeCommandHandler.cs:236` phát hành token lời mời nên phải có thư gửi tới `thanhchhe161893@fpt.edu.vn`.

- [ ] **Step 3: Ghi nhận thời điểm folder được tạo (chênh lệch tiêu chí)**

Ngay sau Step 2, **trước** khi kích hoạt tài khoản:
Run: `node e2e/verify/drive-tree.mjs <RootFolderId của Storage 2> --account=2`
Expected: folder của nhân viên **đã tồn tại** — `CreateEmployeeCommandHandler.cs:284` tạo folder lúc tạo nhân viên, không phải sau khi kích hoạt. Ghi con số và thời điểm vào báo cáo; đây là chênh lệch đã quyết định nghiệm thu như hiện trạng, không phải lỗi.

- [ ] **Step 4: Nhân viên kích hoạt tài khoản (bước thủ công)**

`getInvitationLink('Employee Chử Hữu Thành', 'EMPLOYEE_INVITE_LINK')`, đặt mật khẩu, đăng nhập.
Expected: vào được hệ thống với vai trò nhân viên.

- [ ] **Step 5: Xác minh folder nhân viên ở đúng vị trí thực tế**

Run: `node e2e/verify/drive-tree.mjs <RootFolderId của Storage 2> --account=2`
Expected: folder `<tenantCode>-<deptCode>-<userId nhân viên>` ở **độ sâu 3**, cùng cha với `-shared`, tức **cạnh** kho chung chứ không nằm trong kho chung. Ghi vào báo cáo như chênh lệch so với mô tả "nằm trong folder chung của department".

- [ ] **Step 6: Xác minh hạn mức nhân viên trừ đúng từ phòng ban**

Run: `node e2e/verify/tenant-quota-state.mjs <ACCEPT_TENANT_ID>`
Expected: thêm dòng `ALLOC User ... 3221225472`; tổng hạn mức cấp xuống dưới không vượt `5368709120` của phòng ban.

- [ ] **Step 7: Nhân viên upload một tệp để chứng minh chuỗi hoạt động**

Tải `nhan-vien.txt` lên kho riêng của nhân viên.
Run: `node e2e/verify/file-location.mjs <fileEntryId>`
Expected: `PARENT_FOLDER_NAME` chứa GUID của nhân viên; tệp có thật trên Drive tài khoản thứ hai.

- [ ] **Step 8: Commit**

```bash
git add e2e/specs/acceptance-scenario.spec.ts
git commit -m "test(e2e): kich ban buoc 4 - employee va folder tren Drive"
```

---

### Task 14: Báo cáo nghiệm thu và phục hồi môi trường

**Files:**
- Create: `docs/superpowers/reports/2026-11-14-storage-provider-acceptance-report.md`

**Interfaces:**
- Consumes: đầu ra của mọi kịch bản `e2e/verify/*.mjs` ở Task 3-13.
- Produces: không.

- [ ] **Step 1: Viết báo cáo**

Mỗi hạng mục một dòng với: thao tác, cách xác minh, con số quan sát được, kết luận đạt/không đạt/không phủ. Bắt buộc có ba mục riêng:
- **Thật:** provider OAuth — `limit 16106127360` do Google trả, tệp hiện diện trên Drive với đúng số byte.
- **Ảo:** provider service account — `limit` thật là `0`, hệ thống báo 15 GiB; mọi hạn mức cấp trên nó là hạn mức trên dung lượng không tồn tại.
- **Không phủ được:** upload bằng service account. Google trả `403 storageQuotaExceeded`; hai đường thoát (Shared Drive, domain-wide delegation) đều cần Google Workspace trả phí, tài khoản đang dùng là Gmail cá nhân.

- [ ] **Step 2: Ghi các khiếm khuyết đã phát hiện nhưng không sửa trong phạm vi này**

Năm mục, mỗi mục một dòng kèm vị trí mã nguồn và con số quan sát được:

1. **Lựa chọn provider trên UI bị bỏ qua** — `CreateTenantModal.tsx:56` gửi `storageProviderId`, `TenantsController.cs:47-50` không chuyển nó vào `CreateTenantCommand`. Bằng chứng: Task 5 Step 7. Đây là khiếm khuyết nặng nhất phát hiện được, vì người dùng chọn một đằng mà hệ thống làm một nẻo mà không báo gì.
2. **Tenant ra đời với 0 byte trong im lặng** khi có nhiều provider active — `CreateTenantCommand.cs:58-71`. Bằng chứng: Task 5 Step 3.
3. **Dung lượng ảo 15 GiB** — `GoogleDriveStorageService.cs:197-199` và `ProviderCapacity.DefaultCapacityBytes`. Bằng chứng: Task 8 Step 3.
4. **Cấp hạn mức trả 200 dù không tạo được thư mục** — `GrantTenantStorageQuotaCommand.cs:83-99`. Bằng chứng: Task 6 Step 3.
5. **Kết quả cấp hạn mức vượt dung lượng thật** — hành vi quan sát được ở Task 6 Step 5.

- [ ] **Step 2b: Lập bảng kết quả kịch bản nghiệm thu 4 bước**

Một dòng cho từng bước 1, 2, 3, 3.1, 4, với: thao tác, con số quan sát được, cách xác minh phía Drive, kết luận. Kèm bảng cây folder thật mà `drive-tree.mjs` in ra ở Task 13 Step 5, để người đọc thấy cấu trúc thật thay vì phải tin lời văn.

- [ ] **Step 2c: Ghi 4 chênh lệch tiêu chí (không phải lỗi)**

Mỗi dòng nêu: mô tả trong kịch bản, hành vi thực tế, vị trí mã nguồn, bằng chứng.
1. Folder kho riêng mang GUID chứ không mang tên người — `ExternalFolderService.cs:116`. Bằng chứng: Task 12 Step 5.
2. Folder kho riêng nằm trong folder phòng ban, sâu hơn một cấp so với mô tả — `ExternalFolderService.cs:113-116`. Bằng chứng: Task 12 Step 5.
3. Folder nhân viên nằm **cạnh** kho chung, không nằm trong kho chung — `ExternalFolderService.cs:119-131`. Bằng chứng: Task 13 Step 5.
4. Folder nhân viên được tạo lúc tạo nhân viên, không phải sau khi kích hoạt — `CreateEmployeeCommandHandler.cs:284`. Bằng chứng: Task 13 Step 3.

Nêu rõ đây là lệch giữa tiêu chí và hiện trạng, đã được chủ dự án quyết định nghiệm thu theo hiện trạng, kèm chi phí nếu muốn sửa: đổi tên hoặc vị trí folder vật lý kéo theo `StorageMigrationProcessing`, `HandoverPhysicalRelocator` và toàn bộ cache `ExternalFolders`.

- [ ] **Step 3: Phục hồi trạng thái provider như trước Task 3**

Dựa vào đầu ra đã lưu ở Task 3 Step 2: `UPDATE StorageProviders SET IsActive = 1 WHERE Id IN (...);` cho đúng những provider trước đó đang active.

- [ ] **Step 4: Xác minh tenant `CONGTYTH` dùng lại được**

Run: `node e2e/verify/env-providers.mjs`
Expected: `ACTIVE_COUNT` khớp trạng thái gốc và `Default Local Storage` có `IsActive=true`. Sau đó đăng nhập một người dùng của `CONGTYTH` và tải lên một tệp nhỏ: phải thành công. Đây là nghĩa vụ của Task 3, không phải việc tùy chọn.

- [ ] **Step 5: Xóa mọi tệp tạm chứa thông tin xác thực thật**

Xóa toàn bộ `*.mjs` trong thư mục scratchpad của phiên làm việc (`add-provider.mjs`, `tenant-quota-flow.mjs`, `verify-raw-quota.mjs`, `test-service-account.mjs`, `sa-upload-probe.mjs`, `test-gdrive.mjs`, `check-old-secret.mjs`, `test-login-now.mjs`, `test-endpoints.mjs`).
Expected: thư mục scratchpad không còn tệp nào chứa `GOCSPX`, `refresh_token`, hay `private_key`.

- [ ] **Step 6: Xác minh không có secret nào bị commit**

Run: `git log -p --all -S "GOCSPX" -- . | head -20`
Expected: không có kết quả.

- [ ] **Step 7: Commit**

```bash
git add docs/superpowers/reports/2026-11-14-storage-provider-acceptance-report.md
git commit -m "docs: bao cao nghiem thu storage provider Google Drive"
```
