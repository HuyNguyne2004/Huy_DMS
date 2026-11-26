# Thiết kế: Cây folder phân cấp và phân bổ quota đa tài khoản lưu trữ

- Ngày: 2026-10-28
- Phạm vi: Backend `Cloud-DMS` (.NET 8, branch nền `feature/request-storage-quota`) và Frontend `Cloud-DMS-FE` (React 19)
- Trạng thái: PENDING HUMAN REVIEW

## 1. Mục đích và lý do

Cloud-DMS lưu file thật trên Google Drive hoặc OneDrive. MySQL chỉ giữ metadata. Hiện mỗi Tenant chỉ gắn với **một** tài khoản lưu trữ (`Tenant.StorageProviderId`). Khi tài khoản đó đầy, SystemAdmin không cấp thêm dung lượng cho Tenant từ một tài khoản khác được.

Tính năng này cho phép một Tenant nhận quota từ **nhiều tài khoản lưu trữ** (ví dụ Google #1, rồi OneDrive #1, rồi Google #2). Quota được chia xuống Department, User và kho chung của phòng. Mỗi file được tự động xếp vào tài khoản phù hợp. Song song, tính năng bổ sung **cây folder** mà người dùng tự quản lý (tạo, xem, đổi tên, di chuyển, xoá vào thùng rác). Người dùng không cần biết file nằm ở tài khoản nào.

Thành công khi:
- SystemAdmin cấp thêm quota cho Tenant từ một tài khoản lưu trữ khác mà không phải di chuyển dữ liệu cũ.
- TenantAdmin và DepartmentAdmin vẫn chỉ nhập **một con số** khi cấp quota.
- User và DepartmentAdmin thấy **một cây folder duy nhất** cho mỗi Drive, dù file nằm rải rác trên nhiều tài khoản.

## 2. Thuật ngữ

| Thuật ngữ | Nghĩa |
|---|---|
| Tài khoản lưu trữ | Một dòng `StorageProvider` (loại Google Drive / OneDrive / S3 / Local, thông tin kết nối, dung lượng). Có thể có nhiều dòng cùng loại. |
| Phần quota (allocation) | Một lượng byte mà một chủ sở hữu nhận được, gắn với **đúng một** tài khoản lưu trữ. Mỗi chủ sở hữu có thể có nhiều phần. |
| Chủ sở hữu quota | Tenant, Department, User (Employee hoặc DepartmentAdmin), hoặc Kho chung của một Department. |
| Drive | Không gian folder/file mà người dùng nhìn thấy. Có hai loại: **Drive cá nhân** (của một User) và **Kho chung phòng** (của một Department). |
| Folder logic | Dòng `Folder` trong DB, là thứ người dùng nhìn thấy. |
| Folder vật lý | Folder thật trên một tài khoản lưu trữ. Một folder logic có thể có 0..n bản vật lý, mỗi tài khoản tối đa một bản. |

## 3. Mục tiêu

1. Quota của Tenant gồm nhiều phần, mỗi phần gắn một tài khoản lưu trữ do SystemAdmin chọn.
2. Phân bổ quota xuống cấp dưới tự chọn phần theo thứ tự "phần cấp trước dùng trước", và chia nhỏ khi cần.
3. Khi upload, mỗi file được xếp vào phần quota sớm nhất **còn đủ chỗ cho riêng file đó**.
4. Có thể giảm quota ở mọi cấp, kể cả xuống dưới mức đã dùng. Khi đó upload bị khoá.
5. Cây folder vật lý: Tenant → Department → (User | Kho chung) → folder người dùng. Bản vật lý trên một tài khoản chỉ được tạo khi cần.
6. Drive cá nhân và Kho chung phòng hỗ trợ: tạo folder lồng nhiều cấp, xem cây, đổi tên, di chuyển, xoá vào thùng rác, khôi phục, xoá vĩnh viễn, dọn thùng rác, tự xoá hẳn sau 30 ngày. Các thao tác này áp dụng cho cả file và folder.
7. Có giao diện frontend cho tất cả các mục trên.

## 4. Ngoài phạm vi (non-goals)

- Chia sẻ folder/file, mục "Được chia sẻ với tôi" và chia sẻ từ Kho chung cho nhân viên. Phần này làm sau; luồng chia sẻ file hiện có giữ nguyên.
- DepartmentAdmin xem hoặc thao tác trong Drive cá nhân của nhân viên.
- TenantAdmin có Drive, upload file hoặc xem file của cấp dưới.
- Di chuyển hoặc sao chép giữa hai Drive khác nhau (Drive cá nhân ↔ Kho chung, hoặc giữa hai người).
- Tự động cân bằng hoặc di chuyển file cũ giữa các tài khoản lưu trữ.
- Sửa các lỗ hổng sẵn có không liên quan: OneDrive refresh token xoay vòng chưa được lưu lại, Drive chưa đặt `supportsAllDrives`. Ghi nhận ở mục 12.
- Thay đổi luồng offboard/bàn giao của DepartmentAdmin, ngoài việc giữ cho nó không hỏng.

## 5. Điều phải tránh (anti-goals)

- Người dùng phải biết hoặc chọn provider khi upload hay tạo folder.
- Cùng một byte bị trừ hai lần, hoặc không bao giờ được trả lại, khi có retry hoặc thao tác đồng thời.
- Thao tác trên folder/file trong thùng rác làm mất dữ liệu trước khi hết 30 ngày.
- DepartmentAdmin hoặc TenantAdmin đọc được nội dung Drive cá nhân của người khác.

## 6. Quyết định nghiệp vụ (đã chốt với chủ dự án)

### 6.1 Cấp quota cho Tenant (SystemAdmin)
- Mỗi lần cấp, SystemAdmin chọn **một tài khoản lưu trữ cụ thể** và một số byte.
- Có thể có nhiều tài khoản cùng loại (ví dụ Google #2 khi Google #1 đầy). Mỗi tài khoản được coi là một nguồn riêng.
- Khi Tenant nhận phần quota đầu tiên trên một tài khoản mới, hệ thống tạo ngay folder Tenant trên tài khoản đó. Các folder con chỉ được tạo khi cần (mục 6.5).

### 6.2 Chia quota xuống cấp dưới
- TenantAdmin cấp cho Department, DepartmentAdmin cấp cho User và cho Kho chung phòng. Người cấp chỉ nhập số byte, không chọn provider.
- Hệ thống lấy từ phần quota **chưa chia** của cấp trên, theo thứ tự "cấp trước dùng trước". Nếu phần đầu không đủ thì lấy tiếp phần sau. Cấp dưới có thể nhận nhiều phần, mỗi phần trên một tài khoản.
  - Ví dụ: Tenant còn chưa chia Google 1GB và OneDrive 49GB. TenantAdmin cấp 20GB cho Kế toán. Kế toán nhận `Google 1GB + OneDrive 19GB`.
- DepartmentAdmin cũng là một User: tự cấp cho mình từ quota phòng, như cấp cho nhân viên.
- Kho chung phòng nhận một mức quota riêng do DepartmentAdmin cấp, như cấp cho một nhân viên.
- TenantAdmin không có Drive. Quota của Tenant chỉ để chia cho các Department.

### 6.3 Giảm quota
- Áp dụng khi cấp trên giảm quota của cấp dưới, và khi quota tạm thời (`QuotaGrant`) hết hạn.
- Bớt từ **phần nhận sau cùng trước**. Số byte bớt ra được trả về phần chưa chia của đúng phần cha mà nó đến từ đó.
- **Được phép** giảm xuống dưới mức đã dùng. Khi đó chủ sở hữu bị **khoá upload** cho tới khi dung lượng dùng thấp hơn mức mới. Quy tắc này thay cho việc chặn giảm như hiện tại.
- *(Quyết định của tôi)* Việc giảm **không lan xuống** cấp dưới. Ví dụ Department đã chia 20GB cho nhân viên mà bị giảm còn 10GB: nhân viên vẫn giữ nguyên phần của mình, Department rơi vào trạng thái "chia vượt". Khi upload, hệ thống kiểm tra tổng ở **mọi cấp** trên đường từ chủ Drive lên Tenant (xem 6.4), nên toàn bộ phòng bị khoá upload cho tới khi dung lượng dùng của phòng xuống dưới 10GB. Muốn thu hồi thật sự thì cấp trên giảm quota của từng cấp dưới.

### 6.4 Chọn phần quota khi upload
- Với mỗi file, hệ thống xét các phần quota của chủ Drive theo thứ tự cấp trước → cấp sau, và chọn phần đầu tiên **còn đủ chỗ cho chính file đó**.
  - Ví dụ: Google còn 1GB, OneDrive còn 9GB. File 2GB vào OneDrive. Sau đó file 500MB vẫn vào Google.
- Upload bị từ chối khi tổng dung lượng đã dùng của chủ Drive cộng kích thước file vượt tổng quota (đây là trạng thái khoá), hoặc khi không có phần nào đủ chỗ.
- "Đủ chỗ" xét trên cả chuỗi: phần lá và mọi phần tổ tiên của nó (phần của Department, phần của Tenant) đều phải còn chỗ. Tổng của Department và Tenant cũng không được vượt.
- Nếu riêng một phần bị giảm xuống dưới mức đã dùng nhưng tổng vẫn còn dư, upload **không** bị khoá. Phần đó chỉ không được chọn nữa.

### 6.5 Folder vật lý: chỉ tạo khi cần
- Khi một file phải lưu trên tài khoản X mà đường dẫn folder chưa có trên X, hệ thống tạo đúng các folder còn thiếu trên X ngay lúc đó, từ trên xuống: Tenant → Department → User/Kho chung → các folder người dùng.
- Không tạo hàng loạt bản sao cây khi cấp quota.
- Cây vật lý trên các tài khoản khác nhau vì vậy có thể không giống hệt nhau. Người dùng vẫn chỉ thấy một cây logic.
- **Bổ sung 2026-11-07 (chủ dự án chốt):** khi tạo tài khoản hoặc thiết lập phòng ban, hệ thống tạo sẵn cây gốc trên **mọi tài khoản lưu trữ mà chủ sở hữu thực sự nhận quota**. Không dùng phần quota Tenant cấp sớm nhất nữa.
  - Folder Department được tạo trên các tài khoản có phần quota của Department.
  - Folder cá nhân được tạo trên các tài khoản có phần quota của User. Nếu User chưa có quota thì dùng các tài khoản của Department.
  - Kho chung (DepartmentAdmin) được tạo trên các tài khoản có phần quota `DepartmentShared`. Nếu chưa có thì dùng các tài khoản của Department.
  - TenantAdmin: folder Tenant được tạo trên mọi tài khoản Tenant có quota.
  - Tài khoản lưu trữ bị vô hiệu hoá thì bỏ qua. Lỗi trên một tài khoản không chặn các tài khoản khác; tài khoản người dùng bị đánh dấu `Failed` để retry.
  - Ví dụ: Google đã chia hết cho các phòng trước, phòng mới nhận quota OneDrive → cây `Tenant → Department → User/Kho chung` của phòng đó nằm trên OneDrive.
  - Áp dụng cả khi **đổi quota của chủ sở hữu đã có**: cấp quota Department (TenantAdmin/SystemAdmin), cấp quota User và Kho chung (DepartmentAdmin), duyệt yêu cầu quota. Sau khi commit, hệ thống tạo folder gốc của chủ nhận trên tài khoản mới, nếu phần tăng thêm nằm ở đó. Cấp cho Department chỉ tạo folder phòng ban, không tạo folder cá nhân của nhân viên. Bước này là best-effort: lỗi chỉ ghi log, lần upload sau vẫn tạo bù.
  - Folder người dùng tự tạo (`Folder`) vẫn chỉ được tạo vật lý khi cần, như trên.

### 6.6 Drive và quyền
| Vai trò | Drive cá nhân | Kho chung phòng mình | Drive người khác |
|---|---|---|---|
| Employee | Toàn quyền | Không thấy (chờ tính năng chia sẻ) | Không |
| DepartmentAdmin | Toàn quyền | Toàn quyền | Không |
| TenantAdmin | Không có | Không | Không |
| SystemAdmin | Không có | Không | Không |

- Folder gốc mang tên User và Kho chung không hiện trên giao diện. Nó đóng vai trò gốc của "Drive của tôi" / "Kho chung".

### 6.7 Thùng rác
- Xoá folder hoặc file thì đưa vào thùng rác. Xoá một folder sẽ kéo theo toàn bộ nội dung bên trong. Trong thùng rác, chỉ mục bị xoá trực tiếp được hiện ra, không hiện từng mục con.
- Mục trong thùng rác **vẫn tính vào dung lượng đã dùng** cho tới khi bị xoá hẳn. Đây cũng là hành vi hiện tại của file (`FileLifecycle.Binned`).
- Khi xoá vào thùng rác, chỉ đánh dấu trong DB. Không gọi provider.
- Khôi phục đưa mục về chỗ cũ. Nếu folder cha đã bị xoá hoặc không còn, mục được đưa về gốc của Drive. Việc đưa về gốc thực hiện cả trên provider, để lần xoá hẳn folder cha sau đó không kéo theo mục này.
- Khi xoá hẳn một folder, các mục con đã bị xoá **riêng từ trước** vẫn giữ thời hạn 30 ngày của chúng. Chúng được chuyển ra gốc Drive, vẫn nằm trong thùng rác, trước khi folder cha bị xoá trên provider.
- Người dùng có thể xoá vĩnh viễn từng mục, hoặc dọn sạch thùng rác.
- Sau **30 ngày** trong thùng rác, mục bị xoá hẳn tự động. Con số này cố định trong code, không có cấu hình.
- Xoá hẳn thì xoá trên provider và trả lại dung lượng cho đúng phần quota đã bị trừ.

### 6.8 Đổi tên và di chuyển
- Áp dụng cho cả file và folder, chỉ trong cùng một Drive.
- Không cho di chuyển một folder vào chính nó hoặc vào folder con của nó.

## 7. Thiết kế kỹ thuật (quyết định của tôi, chủ dự án có thể sửa)

### 7.1 Mô hình dữ liệu mới

**`QuotaAllocation`** (Domain entity mới): một phần quota.
- `Id`
- `TenantId`
- `OwnerKind`: enum `Tenant | Department | User | DepartmentShared`
- `OwnerId`: TenantId, DepartmentId, UserId, hoặc DepartmentId đối với `DepartmentShared`
- `StorageProviderId`
- `ParentAllocationId` (nullable): null ở cấp Tenant, ngược lại trỏ tới phần của cấp cha mà phần này lấy từ đó
- `RootAllocationId`: phần cấp Tenant gốc. Với phần cấp Tenant thì bằng chính `Id`.
- `GrantedBytes`: số byte được cấp
- `AllocatedToChildrenBytes`: đã chia cho cấp dưới
- `UsedBytes`: đã dùng, kể cả file trong thùng rác. Chỉ có ý nghĩa với `User` và `DepartmentShared`. Ở cấp Tenant/Department, trường này là tổng `UsedBytes` của các phần con, được cập nhật cùng lúc.
- `CreatedAt`, `RowVersion` (hoặc dùng conditional `ExecuteUpdate` như `UploadQuota` hiện có)

Ràng buộc: mỗi bộ `(OwnerKind, OwnerId, StorageProviderId)` chỉ có một dòng (unique index).
- Cấp thêm trên cùng tài khoản, hoặc từ cùng phần cha, thì cộng dồn vào dòng có sẵn và giữ nguyên thứ tự.
- Vì Tenant chỉ có một phần trên mỗi tài khoản, mỗi chủ cấp dưới cũng chỉ có tối đa một phần trên mỗi tài khoản. Do đó bộ này cũng xác định duy nhất phần cha.

**Thứ tự "cấp trước dùng trước"** của các phần quota thuộc một chủ sở hữu: sắp theo `CreatedAt` của phần gốc (`RootAllocationId`), rồi theo `CreatedAt` của chính phần đó. Lý do: hai phần con sinh ra trong cùng một lần cấp (do chia nhỏ) vẫn giữ đúng thứ tự cấp của tài khoản ở cấp Tenant.

**`ExternalFolder`** (Domain entity mới): ánh xạ một nút trong cây sang folder vật lý trên một tài khoản.
- `Id`, `TenantId`, `StorageProviderId`
- `NodeKind`: enum `Tenant | Department | UserRoot | DepartmentSharedRoot | Folder`
- `NodeId`: TenantId, DepartmentId, UserId, DepartmentId, hoặc `Folder.Id`
- `ExternalFolderId`: Id folder trên provider
- Unique `(StorageProviderId, NodeKind, NodeId)`

Bảng này thay cho `Tenant/Department/User.ExternalStorageFolderId` và `Folder.CloudFolderId`, vốn chỉ chứa được một provider. Migration sẽ chép các giá trị cũ sang, dùng `Tenant.StorageProviderId` làm tài khoản. Sau đó bỏ các cột cũ khỏi code (giữ hoặc drop cột là lựa chọn của builder).

**Sửa `Folder`:**
- Thêm `DriveKind`: enum `Personal | DepartmentShared`
- Thêm `DriveOwnerId`: UserId hoặc DepartmentId
- Thêm `IsDeleted`, `DeletedAt`, `DeletedByUserId`, `TrashedWithFolderId` (nullable: Id của folder bị xoá trực tiếp đã kéo mục này vào thùng rác; null nếu chính mục này bị xoá trực tiếp)
- `ParentFolderId = null` nghĩa là nằm ở gốc Drive. **Không** có dòng `Folder` nào đại diện cho gốc Drive.
- Tên folder là duy nhất trong cùng folder cha **của cùng Drive**, không phân biệt hoa thường, chỉ xét các mục chưa bị xoá. Kiểm tra ở tầng Application.
- **Phải bỏ unique index hiện có `(TenantId, ParentFolderId, Name)`** trong `FolderConfiguration.cs`. Có ba lý do:
  - Index này tính cả mục trong thùng rác, nên sẽ báo lỗi khi người dùng xoá folder "A" rồi tạo lại "A".
  - Không phân biệt Drive.
  - Với `ParentFolderId = null`, MySQL coi các giá trị NULL là khác nhau, nên index không bảo vệ được gốc Drive.
  
  Thay bằng index thường `(DriveKind, DriveOwnerId, ParentFolderId)` để phục vụ truy vấn.

**Sửa `FileEntry`:**
- Thêm `DriveKind`, `DriveOwnerId` (giống `Folder`)
- Thêm `QuotaAllocationId`: phần quota đã bị trừ khi upload. Dùng để trả lại đúng chỗ khi xoá hẳn.
- Thêm `TrashedWithFolderId`
- Giữ `StorageProviderId`; nó phải bằng `StorageProviderId` của phần quota.

**Tổng hợp cũ giữ nguyên làm số tổng:** `Tenant.StorageQuotaBytes/StorageUsedBytes`, `Department.QuotaBytes/UsedBytes` và `UserStorageQuota.QuotaBytes/UsedBytes` tiếp tục tồn tại, và luôn bằng tổng các phần tương ứng. Chúng được cập nhật trong cùng transaction. Lý do: nhiều nơi đang đọc các trường này (`ApproverRemainingQuotaCalculator`, các DTO quota, FE). Kho chung phòng có bản tổng riêng, do builder chọn cách lưu (ví dụ thêm `Department.SharedQuotaBytes/SharedUsedBytes`).

**`Tenant.StorageProviderId`:** không còn là nguồn quyết định. Mọi luồng cấp quota, upload và tạo folder phải đọc từ `QuotaAllocation`.

### 7.2 Tên folder vật lý
- Tenant: `{Tenant.Code}`, nằm trong `StorageProvider.RootFolderId`. Sửa lỗi hiện tại là đang tạo ở gốc Drive.
- Department: `{T}-{D}`. User: `{T}-{D}-{UserId}`. Giữ đúng quy ước Q-9 hiện có.
- Kho chung: `{T}-{D}-shared`, nằm trong folder Department.
- Folder người dùng: **tên vật lý = `Folder.Id`** (GUID), không dùng tên hiển thị. Lý do:
  - `CreateFolderAsync` hiện trả về folder có sẵn nếu trùng tên. Dùng tên hiển thị sẽ khiến hai folder logic (ví dụ một cái trong thùng rác và một cái mới cùng tên) dùng chung một folder vật lý.
  - Đổi tên chỉ cần sửa DB, không cần gọi provider.
  - File hiện đã được lưu theo tên intent/GUID, nên cách đặt tên này là nhất quán.
  - Hệ quả: khi mở thẳng Google Drive/OneDrive, folder người dùng hiện dưới dạng GUID.
- Folder vật lý lồng nhau giống cây logic, nên di chuyển folder/file phải gọi provider để đổi folder cha trên mọi tài khoản có bản vật lý.

### 7.3 Mở rộng `IStorageService`
Thêm hai thao tác: di chuyển một item (file hoặc folder) sang folder cha khác, và xoá một folder (kể cả nội dung). Cài đặt cho Google Drive, OneDrive và Local. Với S3, folder chỉ là prefix: di chuyển và xoá thao tác trên các object theo prefix, hoặc builder có thể chọn không hỗ trợ cây cho S3 và báo lỗi rõ ràng.

### 7.4 Các luồng chính

**Cấp quota cho Tenant** (thay `AllocateTenantStorageQuotaCommand` và API `PUT api/admin/tenants/{id}/quota`):
- **Cấp thêm** `(tenantId, storageProviderId, bytes)`. Kiểm tra dung lượng còn cấp được của tài khoản: `min(cap − Σ GrantedBytes của mọi phần cấp Tenant trên tài khoản, cap − UsedCapacity)`. Không trừ `UsedCapacity` chồng lên `Σ Granted`, vì phần đã dùng nằm bên trong phần đã cấp. Màn hình hiển thị "dung lượng còn cấp được" của tài khoản cũng dùng đúng công thức này. Sau đó cộng dồn hoặc tạo phần mới, và tạo `ExternalFolder` cấp Tenant nếu chưa có.
- **Giảm** `(tenantId, bytes)` theo quy tắc 6.3.
- Tạo Tenant (`CreateUserCommandHandler`) với quota ban đầu là một lần "cấp thêm".

**Cấp quota cho Department / User / Kho chung**: giữ kiểu API hiện tại là **đặt tổng mới**. Hệ thống tính chênh lệch so với tổng cũ: tăng thì chia nhỏ theo 6.2, giảm thì bớt theo 6.3. Bỏ các kiểm tra hiện có đang chặn giảm xuống dưới mức đã dùng hoặc dưới tổng đã chia cho cấp dưới. Vẫn chặn **tăng** vượt phần chưa chia của cấp trên.

**Duyệt yêu cầu quota** (`DecideQuotaRequestCommandHandler`): khi người yêu cầu là TenantAdmin, SystemAdmin phải chọn thêm `StorageProviderId`. Các trường hợp khác thì chia nhỏ tự động. Quota tạm thời hết hạn (`QuotaGrantExpiryWorker`) dùng luồng giảm 6.3 với đúng `GrantedBytes`.

**Upload** (cả `UploadFileCommandHandler` và upload-session/resumable trong `MultipartUploadService`):
1. Xác định Drive đích: folder đích, hoặc gốc Drive cá nhân của người gọi nếu không chỉ định. Kiểm tra quyền theo 6.6. Từ chối nếu người gọi là TenantAdmin hoặc SystemAdmin.
2. Chọn phần quota theo 6.4 **trước khi** gửi byte nào lên provider. Phần đã chọn được cố định cho lần upload này: lưu vào `LegacyUploadIntent` (upload thường) hoặc vào upload session (resumable, đã reserve ngay lúc bắt đầu như hiện tại).
3. Đảm bảo đường dẫn folder vật lý trên tài khoản của phần đó (6.5), sau đó upload.
4. Reserve bằng conditional update trên phần lá và mọi phần tổ tiên của nó. Đồng thời cập nhật các số tổng và `StorageProvider.UsedCapacityBytes`. Nếu reserve lúc commit thất bại (vì upload khác vừa chiếm chỗ), upload thất bại với lỗi hết dung lượng, intent bị đánh dấu `Abandoned` và object mồ côi được dọn bởi cơ chế hiện có. **Không** chọn lại sang phần khác, vì như thế phải upload lại.
5. Ghi `FileEntry.QuotaAllocationId`.
6. Upload **phiên bản mới** của một file đã có (`ReplaceFileId`) luôn dùng `QuotaAllocationId` của file đó, tức là cùng tài khoản. Nếu phần đó không đủ cho phần chênh lệch kích thước thì báo hết dung lượng. Bản cũ được giữ lại theo `RetainedStagingBytes` như hiện tại.

**Trả quota** (`MySqlQuotaReleaseWriter`, `UploadQuota.ReleaseAsync`): trừ `UsedBytes` trên `FileEntry.QuotaAllocationId` và chuỗi tổ tiên của nó, thay vì theo user/department/tenant như hiện tại.

**Folder**: thêm command/query MediatR mới:
- tạo folder
- xem cây hoặc danh sách con theo `folderId` (null = gốc), kèm breadcrumb
- đổi tên, di chuyển (folder và file)
- xoá vào thùng rác, khôi phục, xoá vĩnh viễn, dọn thùng rác
- xem thùng rác của một Drive

Thao tác folder kiểm tra quyền trực tiếp theo bảng 6.6, không đi qua ACL/ResourceGrant (phần đó dành cho chia sẻ, làm sau). Các thao tác file đã có (xoá, khôi phục, xoá vĩnh viễn qua `FileMutationService`) giữ nguyên, nhưng phải tôn trọng `TrashedWithFolderId`. Khôi phục một folder sẽ khôi phục các file bị kéo theo cùng nó.

**Di chuyển và quyền chia sẻ sẵn có:** `FileAclQuery` hiện cho file thừa hưởng grant của folder cha (`ResourceKind.Folder`). Mục được di chuyển sẽ theo grant của folder cha **mới**, giống cách Google Drive xử lý. Vì thế lệnh di chuyển và xoá/khôi phục phải tăng `AuthorizationVersion` của mọi file bị ảnh hưởng (kể cả file trong cây con), và ghi `DocumentOutboxMessage` để ACL snapshot và chỉ mục tìm kiếm cập nhật lại.

**Chủ file trong Kho chung:** `FileEntry.OwnerId` vẫn là người upload, vì đây là cột bắt buộc. Tuy nhiên, quyền đối với file trong Kho chung xác định theo `DriveKind/DriveOwnerId`, không theo `OwnerId`:
- Quy tắc "chủ file được đọc" trong `FileAclQuery` chỉ áp dụng cho file thuộc `Personal`.
- **Thêm quy tắc mới** vào `AccessPolicyEvaluator` và `FileAclQuery` (dùng cho download, preview, text, search, xoá/khôi phục): file `DepartmentShared` của phòng D cho phép đọc/sửa/xoá/khôi phục/xoá hẳn đối với **DepartmentAdmin hiện tại của D**. Không có quy tắc này thì Trưởng phòng mới không mở được file do Trưởng phòng cũ upload.
- Luồng offboard khi gom file theo `OwnerId` chỉ lấy file `Personal`.
- Như vậy DepartmentAdmin cũ mất quyền với Kho chung ngay khi mất vai trò.

**Di chuyển khi provider lỗi giữa chừng:** thực hiện trên từng tài khoản có bản vật lý. Nếu một tài khoản lỗi, hoàn tác các tài khoản đã di chuyển xong, không đổi DB, và báo lỗi. Nếu hoàn tác cũng lỗi, ghi log cảnh báo kèm Id folder để xử lý tay.

**Worker xoá hẳn sau 30 ngày** (Infrastructure, theo mẫu `QuotaGrantExpiryWorker`): quét các mục có `DeletedAt <= now - 30 ngày` và `TrashedWithFolderId = null`, sau đó xoá hẳn cả cây con. File đi qua `Lifecycle = Purging` để dùng lại pipeline xoá vật lý và trả quota hiện có. Folder vật lý bị xoá trên provider sau khi file bên trong đã được xử lý, rồi xoá dòng DB.

### 7.5 Dữ liệu hiện có và migration
- **Dữ liệu trong DB hiện chỉ là dữ liệu test** (chủ dự án xác nhận). Migration chỉ cần đổi schema, không cần chuyển đổi dữ liệu cũ. Môi trường dev/test được reset DB và seed lại. `DbInitializer` phải seed dữ liệu khớp mô hình mới: có phần quota cấp Tenant gắn tài khoản lưu trữ, các phần con, và không còn dòng folder "gốc".
- Bỏ các dòng `Folder` đóng vai trò gốc như hiện nay (gốc Tenant, gốc Department, "thư mục cá nhân" của user). Gốc Drive là `ParentFolderId = null` trong Drive tương ứng. Các chỗ đang tra cứu những dòng này phải đổi theo:
  - fallback trong `UploadFileCommandHandler`
  - `GetMyFilesQueryHandler`
  - `GetDepartmentFilesQueryHandler`
  - offboard/assign-lead
- Bỏ ngữ nghĩa "`UserStorageQuota.QuotaBytes = 0` nghĩa là không giới hạn" trong `UploadQuota.ReserveAsync`. Từ nay quota 0 nghĩa là không được upload.
- TenantAdmin không còn upload được (6.6). Phải bỏ fallback "upload vào gốc Tenant". `DbInitializer` hiện seed `UserStorageQuota` 50GB cho TenantAdmin; phải bỏ.
- **Siết các quyền đọc file hiện có đang mâu thuẫn với 6.6** (đã kiểm chứng trong code):
  - `GET api/files` (`GetTenantFilesQueryHandler`): TenantAdmin đang xem được danh sách mọi file của Tenant. Phải bỏ nhánh này. TenantAdmin chỉ còn xem số liệu dung lượng tổng hợp, không xem danh sách file.
  - `GET api/department/{id}/files` (`GetDepartmentFilesQueryHandler`): đang trả mọi file có `DepartmentId` của phòng, **kể cả file cá nhân của nhân viên**. Phải giới hạn chỉ trả file và folder của Kho chung phòng đó, và chỉ cho DepartmentAdmin của phòng gọi.
  - `AccessPolicyEvaluator`: bỏ quyền `BinPurge` của TenantAdmin (hiện cho TenantAdmin xoá hẳn file trong thùng rác của bất kỳ ai trong Tenant) và quyền `FileMetadataRead` theo vai trò TenantAdmin.
- *(Quyết định của tôi)* **Folder bàn giao khi offboard DepartmentAdmin** được tạo trong **Kho chung của phòng đó** (`DriveKind = DepartmentShared`), không treo dưới gốc Tenant hay gốc Department nữa. Lý do:
  - TenantAdmin không có Drive và không quản lý file của DepartmentAdmin.
  - DepartmentAdmin mới mặc nhiên có toàn quyền với Kho chung.
  - **Quota đi theo file.** Toàn bộ phần quota của Trưởng phòng cũ chuyển sang Kho chung của phòng: cùng tài khoản thì gộp, file được trỏ lại phần đã gộp. Thay cho việc hiện nay cộng tay quota và dung lượng đã dùng cho người tiếp nhận, vốn sẽ làm số tổng lệch khỏi bảng phân bổ.
  - Người tiếp nhận không nhận thêm quota cá nhân. `VacantLeadQuotaBytes` không còn dùng.
  - Các bước khác của luồng offboard giữ nguyên.

### 7.6 Frontend (`Cloud-DMS-FE`)
- **SystemAdmin:**
  - `AllocateQuotaModal` / `TenantDetailsModal`: hiện danh sách phần quota của Tenant theo từng tài khoản (tài khoản, đã cấp, đã chia, đã dùng). Có nút "Cấp thêm" (chọn tài khoản + dung lượng) và "Giảm".
  - `CreateTenantModal`: giữ chọn tài khoản và quota ban đầu.
  - `StorageProvidersView` / `ConnectProviderModal`: đã kiểm chứng là backend và FE **không** chặn việc kết nối nhiều tài khoản cùng loại, nên không cần sửa.
  - `DecideQuotaModal`: thêm chọn tài khoản khi duyệt yêu cầu của TenantAdmin.
- **TenantAdmin:** giao diện cấp quota cho Department giữ một con số, không hiện provider.
- **DepartmentAdmin:**
  - Thêm dòng "Kho chung phòng" vào bảng cấp quota nhân viên.
  - Thêm màn hình Kho chung với cây folder đầy đủ thao tác (dùng chung component với Drive cá nhân).
  - Có Drive cá nhân như Employee.
- **Employee và DepartmentAdmin, trong Drive cá nhân (`DriveView`):**
  - breadcrumb, danh sách folder/file con
  - tạo folder (`NewFolderModal` hiện có), đổi tên, di chuyển (hộp chọn folder đích), xoá
  - upload vào folder đang mở
  - màn hình thùng rác: khôi phục, xoá vĩnh viễn, dọn sạch, hiện số ngày còn lại
  - banner "Đã vượt hạn mức, không thể tải lên" khi bị khoá
- Theo nguyên tắc 6.6, User và DepartmentAdmin không thấy tên provider.

## 8. Ràng buộc
- Tuân thủ `CLAUDE.md`, `AGENTS.md`, `ARCHITECTURE.md` và `SECURITY.md` của `Cloud-DMS`:
  - 4 tầng Clean Architecture
  - use case qua MediatR Command/Query
  - interface tích hợp ở `Application/Common/Interfaces`
  - tài liệu và thông báo lỗi viết bằng tiếng Việt
- Không thêm NuGet/npm package mới khi chưa được duyệt.
- Mọi thay đổi bộ đếm quota phải theo giao thức conditional SQL update hiện có, nhằm chống race và chống trừ trùng khi retry.
- Thay đổi schema dùng EF Core migration mới, không sửa migration cũ.
- Test: xUnit trong `tests/CleanArchCqrs.Tests` (EF InMemory, mock `IStorageService`). Logic cần conditional update thật thì test trong `tests/CloudDms.IntegrationTests` (MySQL qua Docker). FE hiện chưa có test framework, nên FE được kiểm tra bằng build và chạy thử.

## 9. Trường hợp biên cần xử lý
- Hai upload đồng thời cùng nhắm vào một phần quota chỉ còn chỗ cho một file: đúng một upload thắng, upload kia báo hết dung lượng. Upload kia **không** chọn lại phần khác (xem 7.4 bước 4); người dùng tải lại thì hệ thống sẽ chọn phần khác.
- Một upload đang chạy thì quota bị giảm:
  - Upload thường: reserve lúc commit quyết định kết quả. Nếu không còn đủ chỗ thì upload thất bại.
  - Upload resumable: đã reserve từ lúc bắt đầu session, nên vẫn hoàn tất. Dung lượng dùng sau đó có thể vượt mức mới, và khi đó upload bị khoá theo 6.3.
- Tạo folder vật lý lỗi giữa chừng khi upload: upload thất bại, các `ExternalFolder` đã tạo xong vẫn được giữ, lần sau tiếp tục từ đó.
- Khôi phục mục khi folder cha cũng đang trong thùng rác hoặc đã bị xoá hẳn: đưa về gốc Drive.
- Khôi phục hoặc di chuyển gây trùng tên trong cùng folder cha: thêm hậu tố ` (1)`, ` (2)`...
- Tài khoản lưu trữ bị vô hiệu hoá (`IsActive = false`): bỏ qua các phần quota trên tài khoản đó khi chọn phần để upload.
- Người dùng chuyển phòng ban, hoặc DepartmentAdmin bị offboard: không thuộc phạm vi thay đổi. Builder giữ các luồng hiện có chạy được với schema mới.

## 10. Phần để builder tự quyết
- Tên lớp, endpoint và DTO cụ thể, theo quy ước route hiện có (`api/users/me/...`, `api/department/{id}/...`).
- Cách lưu số tổng của Kho chung phòng.
- Giữ hay drop các cột `ExternalStorageFolderId` / `CloudFolderId` / `Tenant.StorageProviderId` sau migration.
- Cách trình bày cây folder trên FE (cây bên trái hay chỉ breadcrumb), miễn là bám style hiện có.
- Cách cài đặt di chuyển/xoá cho S3/Local.

## 11. Cách kiểm chứng
- Unit test cho thuật toán chia nhỏ (6.2), bớt theo thứ tự ngược (6.3) và chọn phần khi upload (6.4), dùng đúng các ví dụ trong tài liệu này.
- Integration test cho reserve đồng thời và trả quota theo `QuotaAllocationId`.
- Test cho cây folder: tạo, đổi tên, di chuyển (chặn vòng lặp), xoá và khôi phục cả cây, worker 30 ngày, tạo folder vật lý khi cần (mock `IStorageService` ghi lại các lời gọi).
- Chạy thử FE với Google Drive và OneDrive thật: cấp Tenant từ hai tài khoản, upload file vượt phần đầu, kiểm tra file nằm đúng tài khoản và đúng đường dẫn.

## 12. Rủi ro đã biết, không xử lý trong phạm vi này
- Refresh token OneDrive sau khi xoay vòng chỉ giữ trong bộ nhớ, nên kết nối có thể hỏng sau khi restart.
- Drive API chưa đặt `supportsAllDrives`, nên chưa dùng được Shared Drive.
- Khoá mã hoá AES có giá trị fallback hard-code trong `AesEncryptionService.cs`.
