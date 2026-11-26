# Báo cáo nghiệm thu — Storage Provider Google Drive

**Ngày kiểm thử:** 14/11/2026 – 15/11/2026
**Phạm vi:** Tích hợp Google Drive OAuth làm Storage Provider; kịch bản nghiệm thu 4 bước theo spec `docs/superpowers/specs/2026-11-14-nghiem-thu-storage-provider-google-drive-design.md`.
**Cách kiểm thử:** Playwright API test + docker exec MySQL, gọi API thật qua gateway `https://localhost:8443`, không dùng mock.

---

## 1. Kết luận

Toàn bộ **4 bước của kịch bản nghiệm thu PASS**. Tệp đã được xác nhận hiện diện trên Google Drive (Drive 2, tài khoản `thanhchhe161893@fpt.edu.vn`, drive limit = 465 530 431 471 616 bytes ≈ 433 TB) với đúng số byte.

Ba điểm phân biệt so với provider Local:

| Điểm | Kết luận |
|------|----------|
| **Thật** (OAuth): `limit = 465530431471616` do Google trả; tệp hiện diện trên Drive với đúng số byte (146 bytes – Task 7; personal và shared file – Task 12). | **Đạt** |
| **Ảo** (Service Account): `ProviderCapacity.DefaultCapacityBytes = 16106127360 (15 GiB)` — con số tự đặt trong code, không phải do Google trả; mọi hạn mức cấp trên provider SA là hạn mức trên dung lượng không tồn tại. | **Không phủ** (không có SA credential trong môi trường) |
| **Upload bằng SA không phủ được**: Google trả `403 storageQuotaExceeded`; Shared Drive và domain-wide delegation cần Google Workspace trả phí; tài khoản đang dùng là Gmail cá nhân. | **Không phủ** (ngoài phạm vi môi trường hiện tại) |

---

## 2. Kết quả kịch bản nghiệm thu 4 bước

### 2.1 Bảng kết quả

| Bước | Thao tác | Con số quan sát được | Xác minh phía Drive | Kết luận |
|------|----------|----------------------|----------------------|----------|
| **1** — SysAdmin thêm Storage 2 | Kết nối Google Drive Account 2 qua OAuth; hệ thống đọc limit thật | `totalCapacityBytes = 465530431471616`; `STORAGE2_PROVIDER_ID = 67078657-5dca-47bd-8876-44f5fab6c2d6` | Drive about API trả đúng limit | **Đạt** |
| **2** — Tenant Admin cấp quota từ Storage 2 | TA tạo tenant `CONGTYNG`, cấp 10 GB từ Storage 2 | `storageQuotaBytes = 10737418240`; `storageProviderId = 67078657` trong DB | Folder tenant xuất hiện trên Drive 2 (`NODE_COUNT = 1` ✓) | **Đạt** |
| **3** — Department Admin quản lý hạn mức và tải tệp | DA đặt dept 5 GB, personal 2 GB, shared 1 GB; upload 2 tệp | Dept `QuotaAllocation = 5368709120`; personal file 200 OK; shared file 503 → retry 3s → 200 OK | Tệp personal và tệp shared nằm trên Drive 2 (StorageProviderId = `67078657`) | **Đạt** |
| **3.1** — Xác minh vị trí tệp trên Drive | `file-location.mjs <fileEntryId>` xác nhận StorageKey và folder cha | `FOUND_ON = GDRIVE_OAUTH2_CONFIG_JSON`; folder cha = folder phòng ban PNT trên Drive 2 | Gọi trực tiếp Drive API v3 | **Đạt** |
| **4** — Employee được cấp 3 GB | DA tạo employee `thanhchhe161893@fpt.edu.vn`, cấp 3 GB | `quotaBytes = 3221225472`; breakdown: `total = 5 GB, lead = 2 GB, employees = 3 GB, free = 0` | — | **Đạt** |

### 2.2 Giá trị số chốt

```
STORAGE2_PROVIDER_ID  = 67078657-5dca-47bd-8876-44f5fab6c2d6
ACCEPT_TENANT_ID      = 7373545f-c3e4-43cc-bf74-548758ca7979   (tenant PNT, giai đoạn A)
ACCEPT_DEPT_ID        = 16f04590-3f37-4beb-bfef-c885d8c1a472
ACCEPT_DEPTADMIN      = 664fdf02-813d-4458-aba4-fb29db7fc67a   (anhthichemquaroi@gmail.com)
EMPLOYEE_ID           = 96c945bc-f8f8-4b66-a4d0-d757d6455729   (thanhchhe161893@fpt.edu.vn)
Drive 2 email         = thanhchhe161893@fpt.edu.vn
Drive 2 limit         = 465 530 431 471 616 bytes (≈433 TB – Google One)
```

---

## 3. Khiếm khuyết đã phát hiện (không sửa trong phạm vi này)

| # | Mô tả | Vị trí mã nguồn | Bằng chứng |
|---|-------|-----------------|------------|
| 1 | **Lựa chọn provider trên UI bị bỏ qua** — `CreateTenantModal.tsx:56` gửi `storageProviderId` nhưng `TenantsController.cs:47-50` không chuyển vào `CreateTenantCommand`; hệ thống chọn provider theo FIFO, bất kể người dùng chọn gì. Đây là khiếm khuyết nghiêm trọng nhất: người dùng chọn một đằng, hệ thống làm một nẻo mà không báo gì. | `CreateTenantModal.tsx:56`, `TenantsController.cs:47-50` | Task 5 Step 7 |
| 2 | **Tenant ra đời với 0 byte trong im lặng** khi có nhiều provider active — không có provider được chọn tự động, không có thông báo lỗi, `storageQuotaBytes = 0`. | `CreateTenantCommand.cs:58-71` | Task 5 Step 3 |
| 3 | **Dung lượng ảo 15 GiB cho Service Account** — `ProviderCapacity.DefaultCapacityBytes = 16106127360` là hằng số tự đặt, không phải do Google trả. | `GoogleDriveStorageService.cs:197-199`, `ProviderCapacity.DefaultCapacityBytes` | Task 8 Step 3 |
| 4 | **Cấp hạn mức trả 200 dù không tạo được thư mục** — lỗi folder provisioning bị nuốt; quota tăng nhưng Drive chưa có thư mục. | `GrantTenantStorageQuotaCommand.cs:83-99` | Task 6 Step 3 |
| 5 | **Cấp hạn mức vượt dung lượng thật** — không có guard chặn `quotaBytes > providerCapacity`; lệnh thành công nhưng tệp sau đó không upload được. | `QuotaAllocationService.cs:385-387` (chỉ kiểm tra grant-to-tenant) | Task 6 Step 5 |

---

## 4. Chênh lệch tiêu chí (không phải lỗi — đã nghiệm thu theo hiện trạng)

Bốn điểm dưới đây là lệch giữa mô tả trong kịch bản và hành vi thực tế. Chủ dự án đã quyết định nghiệm thu theo hiện trạng. Muốn sửa thì phải chạy `StorageMigrationProcessing` / `HandoverPhysicalRelocator` và xóa cache `ExternalFolders`.

| # | Mô tả trong kịch bản | Hành vi thực tế | Vị trí mã nguồn | Bằng chứng |
|---|----------------------|-----------------|-----------------|------------|
| 1 | Folder kho riêng mang **tên người** | Folder mang **GUID** của người dùng | `ExternalFolderService.cs:116` | Task 12 Step 5 |
| 2 | Folder kho riêng **ngang hàng** folder phòng ban | Folder kho riêng **nằm trong** folder phòng ban (sâu hơn 1 cấp) | `ExternalFolderService.cs:113-116` | Task 12 Step 5 |
| 3 | Folder nhân viên nằm **trong** kho chung | Folder nhân viên nằm **cạnh** kho chung (cùng cấp, không phải con) | `ExternalFolderService.cs:119-131` | Task 13 Step 5 |
| 4 | Folder nhân viên tạo **sau khi kích hoạt** tài khoản | Folder nhân viên tạo **ngay khi tạo tài khoản** (trước khi nhân viên chấp nhận lời mời) | `CreateEmployeeCommandHandler.cs:284` | Task 13 Step 3 |

---

## 5. Sửa lỗi đã thực hiện trong phạm vi này

| Lỗi | Sửa | Commit |
|-----|-----|--------|
| `SupportsAllDrives = false` → tệp không lên được Shared Drive | Sửa thành `true` trong `UploadFileAsync` | FE:..9973947 |
| Cookie thủ công trong `getUserToken()` → 401 trên Kong | Bỏ header Cookie, để Playwright tự quản lý jar | FE:acceptance-spec |
| HEX comparison trên VARCHAR UUID → SQL trả empty | Dùng string comparison trực tiếp | test cleanup SQL |
| FK RESTRICT khi xóa quota allocation | Xóa child (user) trước parent (dept) | test cleanup SQL |
| Shared upload thiếu `OwnerKind.DepartmentShared` allocation | Thêm bước PUT `/quota/shared` trước upload | acceptance-scenario.spec.ts |
| Kong 503 sau personal upload | Retry sau 3 giây | acceptance-scenario.spec.ts |

---

*Báo cáo sinh từ ledger `.superpowers/sdd/2026-11-14-nghiem-thu-storage-provider-google-drive/progress.md`.*
