# Thiết kế: Nghiệm thu Storage Provider Google Drive (cloud thật)

**Ngày:** 2026-11-14
**Trạng thái:** chờ phê duyệt

## Ý định và lý do

Cần nghiệm thu chuỗi nghiệp vụ lưu trữ đám mây bằng **cloud thật**, không phải mock
và không phải "HTTP 200 là xong": thêm tài khoản lưu trữ → tạo tổ chức → tạo thư mục
trên Drive → cấp hạn mức → tải tệp lên. Mỗi bước phải đối chiếu được với Google Drive API
hoặc với bảng dữ liệu, vì nhiều nhánh trong mã nguồn trả về thành công dù thao tác phía
cloud thất bại.

Tài khoản Google Drive do chủ dự án cung cấp là **đối tượng nghiệm thu lần này**, không
dùng cho hệ thống chạy thật sau này.

## Kết quả điều tra (đã kiểm chứng thực nghiệm)

| Phát hiện | Bằng chứng |
|---|---|
| OAuth user credential cho dung lượng **thật** | Google trả `storageQuota.limit = 16106127360`, `usage = 4145286778` |
| Service account **không có** dung lượng và **không thể** upload | Google trả `403 storageQuotaExceeded`: *"Service Accounts do not have storage quota. Leverage shared drives, or use OAuth delegation instead."*, `storageQuota.limit = "0"` |
| Cả hai đường thoát của Google đều cần **Google Workspace trả phí** | Shared Drive và domain-wide delegation đều là tính năng Workspace; tài khoản đang dùng là Gmail cá nhân |
| Hệ thống **bịa** 15 GiB khi provider báo 0 | `GoogleDriveStorageService.cs:197-199` (`rawLimit > 0 ? rawLimit : 15GB`) và `ProviderCapacity.DefaultCapacityBytes` |
| `UploadFileAsync` **thiếu** `SupportsAllDrives` | `GoogleDriveStorageService.cs:92-93`; các chỗ khác (dòng 145, 232, 253) đều đặt `true` |
| `CreateTenant` chỉ tự cấp hạn mức khi có **đúng 1** provider active | `CreateTenantCommand.cs:58-71`; nhiều hơn 1 thì tenant ra đời với hạn mức 0 trong im lặng |
| Giao diện cho chọn provider nhưng **lựa chọn bị bỏ qua** | `CreateTenantModal.tsx:56` gửi `storageProviderId`; `TenantsController.cs:47-50` chỉ chuyển `Name`, `StorageAllocated`, `Description` vào `CreateTenantCommand` |
| Cấp hạn mức tenant **không** đảm bảo thư mục Drive tồn tại | `GrantTenantStorageQuotaCommand.cs:83-99` bọc `EnsureFolderAsync` trong `try/catch` best-effort |
| Upload cần **chuỗi đủ 3 cấp** mới có chỗ đặt tệp | `QuotaPlacementService.PickAsync` chỉ nạp allocation lá `OwnerKind ∈ {User, DepartmentShared}`; không có lá → `QuotaMessages.NoPart` |

## Kịch bản nghiệm thu cuối (bắt buộc đạt)

Chạy sau khi các mục tiêu kỹ thuật bên dưới đã xong. Dùng đúng tên và email này.

| Vai trò | Họ tên | Email | Hạn mức |
|---|---|---|---|
| System Admin | — | `kayt1206.js@gmail.com` | — |
| Tenant Admin | Nguyễn Văn Đạt | `smartbuyfpttechnology@gmail.com` | 10 GB từ **storage 2** |
| Department Admin | Hoàng Văn An | `anhthichemquaroi@gmail.com` | 5 GB từ tenant; kho riêng 2 GB |
| Employee | Chử Hữu Thành | `thanhchhe161893@fpt.edu.vn` | 3 GB từ phòng ban |

1. System Admin đăng nhập, trang **Storage Providers** hiển thị dung lượng Drive của tài khoản
   System Admin; bấm **Kết nối Cloud Provider** thêm được **storage 2**.
2. System Admin tạo Tenant Admin và cấp 10 GB từ storage 2. Hạn mức có trong CloudDMS **và**
   folder mang tên tenant được tạo trên Google Drive.
3. Tenant Admin tạo Department Admin và cấp 5 GB. Folder phòng ban (kho chung) nằm trong folder
   tenant. Department Admin tạo kho riêng 2 GB và tải tài liệu lên được **cả kho riêng và kho chung**,
   mỗi tệp nằm đúng folder tương ứng.
   - 3.1. Ở kho chung: thêm tệp, sửa tệp, xoá tệp (xoá mềm vào thùng rác).
4. Department Admin tạo Employee và cấp 3 GB. Có thư kích hoạt gửi về; sau khi kích hoạt, folder
   của nhân viên tồn tại trong cây folder của tenant.

### Chênh lệch giữa mô tả và mã nguồn — đã quyết định nghiệm thu hiện trạng

Cây folder mà [`ExternalFolderService.ResolveParentAndNameAsync`](../../../src/CleanArchCqrs.Application/Features/Drive/Services/ExternalFolderService.cs) thực sự tạo:

```
provider.RootFolderId
└── {tenant.Code}                                   ← folder tenant
    └── {tenant.Code}-{dept.Code}                   ← folder phòng ban
        ├── {tenant.Code}-{dept.Code}-shared        ← kho chung
        └── {tenant.Code}-{dept.Code}-{userId:N}    ← kho riêng mỗi người
```

| Mô tả trong kịch bản | Mã nguồn thực tế | Quyết định |
|---|---|---|
| Folder kho riêng mang **tên người** | `{tenantCode}-{deptCode}-{userId:N}` — GUID 32 hex (`ExternalFolderService.cs:116`) | Giữ GUID. Phép thử truy ngược chủ sở hữu qua bảng `ExternalFolders`, không qua tên folder. |
| Folder kho riêng nằm **trong folder tenant** | Nằm trong folder phòng ban, sâu hơn một cấp (`ExternalFolderService.cs:113-116`) | Nghiệm thu hiện trạng. |
| Folder nhân viên nằm **trong kho chung** | Nằm **cạnh** kho chung, cùng cha là folder phòng ban (`ExternalFolderService.cs:119-131`) | Nghiệm thu hiện trạng. |
| Folder nhân viên tạo **sau khi kích hoạt** | Tạo ngay lúc tạo nhân viên, trước kích hoạt (`CreateEmployeeCommandHandler.cs:284`) | Nghiệm thu hiện trạng. |

Bốn dòng này vào báo cáo nghiệm thu dưới dạng chênh lệch tiêu chí, **không** phải lỗi, và
**không** sửa mã trong phạm vi này — đổi cách đặt tên hoặc vị trí folder vật lý sẽ kéo theo
di chuyển dữ liệu (`StorageMigrationProcessing`), chuyển giao phòng ban (`HandoverPhysicalRelocator`)
và toàn bộ cache `ExternalFolders` đã có.

**Storage 2 là một tài khoản Google thứ hai thật, dùng OAuth refresh token** (chủ dự án đã chọn).
Service account không dùng làm storage 2 vì không upload được, mà bước 3 và 4 bắt buộc upload.

## Mục tiêu

1. Google SSO đăng nhập lại được (client secret đã bị luân chuyển).
2. Thêm provider Google Drive bằng **OAuth refresh token** qua UI thật, dung lượng hiển thị
   là số thật của Google.
3. `CreateTenant` với **đúng 1 provider = Google Drive** tự cấp hạn mức và tạo thư mục thật.
4. Cấp / điều chỉnh hạn mức tenant, đối chiếu với `QuotaAllocation`, `ExternalFolders` và Drive.
5. **Tải tệp lên thật** lên Google Drive, xác minh bằng file ID trên Drive.
6. Phủ nhánh **service account**: thêm provider, tạo thư mục, cấp hạn mức — có ghi nhận rõ
   rằng dung lượng là ảo và upload bất khả thi.
7. Chạy trọn **kịch bản nghiệm thu cuối** ở trên, 4 bước, với đúng tên và email đã nêu.
8. Báo cáo nghiệm thu nêu đúng cái gì thật, cái gì ảo, cái gì chưa phủ, và 4 chênh lệch tiêu chí.

## Ngoài mục tiêu

- Mua Google Workspace. Nếu không mua, upload bằng service account **không nằm trong phạm vi
  nghiệm thu** — đây là giới hạn nền tảng của Google, không phải lỗi cấu hình.
- Sửa dung lượng ảo 15 GiB. Chỉ ghi nhận thành khiếm khuyết kèm đề xuất, vì sửa ngay sẽ làm
  nhánh service account không cấp được hạn mức và phá chính phép thử đang cần phủ.
- Sửa hành vi `CreateTenant` khi có nhiều provider active, và sửa việc `storageProviderId` từ
  giao diện bị bỏ qua. Cả hai được nghiệm thu như hiện trạng và ghi vào báo cáo; sửa chúng là
  việc riêng vì phải đổi `CreateTenantCommand`, controller và hợp đồng API.
- Kịch bản E2E `demo-path` lệch hạn mức 0 — tách thành việc riêng.
- Microsoft OneDrive, S3.

## Phản mục tiêu (coi là thất bại dù chạy xong)

- Kết luận "đạt" chỉ dựa trên mã trạng thái HTTP.
- Dùng con số 15 GiB của service account như bằng chứng đo dung lượng thật.
- Để lại môi trường ở trạng thái mà tenant `CONGTYTH` không upload được.
- Để lại thông tin xác thực thật trong mã nguồn hoặc trong tệp được commit.

## Ràng buộc

- Tài khoản Drive: Gmail cá nhân, 15 GiB, đã dùng ~3,86 GiB → hạn mức cấp cho tenant phải
  nhỏ (dùng 5 GiB).
- Mọi thông tin xác thực truyền qua biến môi trường, không ghi vào tệp trong repo.
- Hai bước phải do con người làm: mở liên kết thư mời của Tenant Admin và của Department Admin.
  Trợ lý không truy cập được hộp thư. Đã có `e2e/helpers/invitationPrompt.ts` cho việc này.
- Tắt `Default Local Storage` để đạt điều kiện 1 provider sẽ khiến tenant `CONGTYTH` tạm
  không upload/download được (toàn bộ chuỗi allocation của nó nằm trên Local). Phải khôi phục.
- Đổi email System Admin seed phải sửa **cả hai** nơi và giữ nguyên GUID cố định
  `a1b2c3d4-0000-0000-0000-000000000001`: `AuthDevSeeder.cs:26` (dạng chuẩn hoá chữ hoa) và
  `DbInitializer.cs:387`. Cả hai seeder đều chỉ chạy khi bản ghi chưa tồn tại, nên cơ sở dữ liệu
  đang có phải cập nhật bằng SQL theo GUID đó, trên cả `cloud_dms_auth` (cổng 3308) và
  `cloud_dms` (cổng 3307).
- Kịch bản cuối cần **ít nhất 2 provider active**, ngược với bất biến "đúng 1 provider active"
  mà phép thử tự cấp hạn mức của `CreateTenant` đòi. Hai giai đoạn phải chạy tách nhau, và
  giai đoạn sau khôi phục trạng thái provider trước khi bắt đầu.
- Storage 2 cần refresh token của một tài khoản Google thứ hai. Đây là điều kiện tiên quyết do
  chủ dự án cung cấp; không có nó thì bước 2, 3, 4 của kịch bản cuối không chạy được.
- Giữ quy tắc Clean Architecture và CQRS qua MediatR.

## Các phương án đã cân nhắc

**A. Nghiệm thu thủ công, chụp ảnh màn hình.**
Nhanh, không viết mã. Nhưng không lặp lại được, và không chứng minh được phía Drive —
đúng thứ chủ dự án nói là "kết quả ảo". Loại.

**B. Viết kịch bản Playwright cho luồng UI + kịch bản xác minh gọi thẳng Drive API.** ← chọn
Luồng người dùng đi qua UI thật như yêu cầu; phần khẳng định "có thật" do kịch bản đọc
trực tiếp Google Drive API và cơ sở dữ liệu, nên không thể đạt bằng một HTTP 200 giả.
Lặp lại được, và đặt cạnh 8 spec E2E đã có. Hai bước thư mời vẫn cần con người, dùng
helper đã có sẵn.

**C. Viết integration test .NET gọi Drive API thật.**
Khẳng định mạnh nhất, nhưng bỏ qua toàn bộ tầng UI — mà "luồng UI thật" là yêu cầu rõ ràng.
Giữ lại một phần nhỏ của C: dùng unit test cho khiếm khuyết `SupportsAllDrives`, vì đó là
lỗi ở tầng hạ tầng, không quan sát được qua UI.

## Quyết định về cách làm

- Kịch bản UI: Playwright, đặt tại `Cloud-DMS-FE/e2e/specs/`, theo mẫu page-object đang dùng.
- Kịch bản xác minh Drive/DB: Node ESM, đặt tại `Cloud-DMS-FE/e2e/verify/`, chạy độc lập được
  để báo cáo nghiệm thu dẫn lại kết quả.
- Thông tin xác thực đọc từ `GDRIVE_OAUTH_CONFIG_JSON`, `GDRIVE_SA_CONFIG_JSON`,
  `SYSADMIN_PASSWORD`.
- Hạn mức nghiệm thu: tenant 5 GiB → phòng ban 2 GiB → ví cá nhân Trưởng phòng 1 GiB.
- Sửa `SupportsAllDrives`: tách phần dựng request thành phương thức `internal` để kiểm thử
  được, thêm `InternalsVisibleTo("CleanArchCqrs.Tests")` theo đúng mẫu đã dùng ở
  `CloudDms.Auth.Infrastructure/Properties/AssemblyInfo.cs`.
- Khôi phục môi trường là một hạng mục riêng, không phải việc dọn dẹp tùy ý.

## Để lại cho người thực hiện

- Tên tenant, mã phòng ban, tên tệp thử.
- Bố cục tệp báo cáo nghiệm thu.
- Cách chọn selector cụ thể trong Playwright, miễn khớp với giao diện hiện tại.
