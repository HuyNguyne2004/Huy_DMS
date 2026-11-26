# Bàn giao Trưởng phòng: file cá nhân vào "Tài liệu của tôi", quota cá nhân chuyển cho Trưởng phòng mới, sửa quyền quản lý nhân viên

- **Ngày:** 2026-11-01
- **Phạm vi:** Backend `Cloud-DMS` và Frontend `Cloud-DMS-FE`
- **Liên quan:** `2026-10-28-multi-provider-folder-tree-design.md` (cây quota nhiều tầng, drive cá nhân và Kho chung).
- **Spec tiếp theo (làm sau spec này):**
  - **Spec 2** `2026-11-01-tenant-admin-interim-and-department-report-design.md`: quyền tạm thời của Tenant Admin khi phòng khuyết Trưởng phòng, và trang báo cáo phòng ban.
  - **Spec 3** `2026-11-01-share-to-department-shared-design.md`: "chia sẻ vào Kho chung".

Các điểm đánh dấu *(Quyết định của Claude)* là do Claude chọn trong lúc làm rõ yêu cầu. Chủ dự án chưa trực tiếp quyết các điểm đó.

## 1. Mục đích

Khi Trưởng phòng (DepartmentAdmin) nghỉ việc, người thay thế phải nhận lại đúng **phần cá nhân** của người cũ, gồm file cá nhân và quota cá nhân. Phần chung của phòng (Kho chung) giữ nguyên. Cây thư mục của phòng trên Google Drive/OneDrive cũng giữ nguyên. Sau khi bàn giao, Trưởng phòng mới phải có đúng các quyền của Trưởng phòng cũ, trong đó có quyền tạo nhân viên.

Hiện tại (`OffboardDepartmentAdminCommandHandler`):

- Toàn bộ file cá nhân của Trưởng phòng cũ được gom vào thư mục `[Bàn giao] <tên> - <ngày>` đặt **trong Kho chung** (`TransferUserAssetsAsync` với `DestinationDriveKind = DepartmentShared`). Mọi nhân viên trong phòng đều thấy thư mục này.
- Quota cá nhân của Trưởng phòng cũ bị **nhập vào quota Kho chung** (`TransferOwnerAsync(User → DepartmentShared)`). Trưởng phòng mới không nhận được phần quota này.
- Kịch bản Tenant Admin tạm giữ cũng đặt thư mục bàn giao trong Kho chung (`Department.InterimHandoverFolderId`). Khi bổ nhiệm (`AssignVacantDepartmentLeadCommandHandler`), thư mục vẫn nằm trong Kho chung và `NewAdminTotalQuotaBytes` luôn bằng 0.
- Các file mà Trưởng phòng cũ đã chia sẻ cho người khác (`FileShare`) vẫn giữ chia sẻ sau bàn giao. Engine chỉ xoá các chia sẻ *tới* người nghỉ việc.
- Tài khoản Trưởng phòng mới tạo qua lời mời email, ở cả lúc offboard và lúc bổ nhiệm, **không** gọi `IAccountFolderProvisioningService.ProvisionAsync`. Vì vậy tài khoản đó không có thư mục trên nhà cung cấp lưu trữ, và việc di chuyển file thật sang tài khoản này sẽ thất bại.
- Khi `TransferOwnerAsync` chuyển quota sang một `User`, hàm chỉ cập nhật `UserStorageQuota.QuotaBytes` của người nhận, **không** cộng `UsedBytes`. Ví dụ người nhận có 2GB/1GB đã dùng, nhận thêm 5GB/3GB đã dùng: kết quả đúng phải là 7GB/4GB, nhưng hệ thống ghi 7GB/1GB. Màn hình báo còn trống 6GB trong khi thực tế chỉ còn 3GB, và kiểm tra khoá upload cũng tính sai.
- Theo chủ dự án, sau khi bàn giao (lần gần nhất là ngày 2026-10-31), Trưởng phòng mới **không tạo được nhân viên** cho phòng mình. Chưa rõ lỗi xảy ra ở kịch bản nào và thông báo lỗi là gì.

## 2. Mục tiêu

1. **Công thức quota phòng luôn đúng:** tổng quota phòng = quota cá nhân Trưởng phòng + tổng quota nhân viên + quota Kho chung + phần còn trống.
2. **File cá nhân** của Trưởng phòng cũ vào thư mục `[Bàn giao]` trong **"Tài liệu của tôi"** của Trưởng phòng mới.
3. **File Trưởng phòng cũ đã chia sẻ** cho người khác được chuyển vào **Kho chung**. Chỉ nhân viên cùng phòng xem được, nhân viên phòng khác không xem được.
4. **Nhân viên được vào Kho chung của phòng mình để xem và tải file** (chỉ đọc). Hiện nhân viên hoàn toàn không vào được Kho chung.
5. File đang nằm trong **Kho chung** giữ nguyên ở Kho chung.
6. **Quota cá nhân** của Trưởng phòng cũ chia hai: phần tương ứng với file chuyển vào Kho chung đi theo file sang Kho chung, phần còn lại chuyển cho Trưởng phòng mới. Tổng quota phòng không đổi.
7. **Cây thư mục của phòng** trên nhà cung cấp lưu trữ giữ nguyên. Chỉ tạo thêm thư mục riêng của Trưởng phòng mới, và xoá thư mục riêng (đã rỗng) của Trưởng phòng cũ.
8. Trưởng phòng mới **xác nhận tiếp nhận** bằng một nút. Sau đó nội dung thư mục `[Bàn giao]` được chuyển ra cấp gốc "Tài liệu của tôi".
9. Trưởng phòng mới có **đúng các quyền của Trưởng phòng cũ**, trong đó có quyền tạo nhân viên cho phòng mình.
10. **Đổi tên file trên giao diện:** frontend có thao tác đổi tên file, dùng API backend đã có.

## 3. Ngoài phạm vi

- Luồng **nhân viên** nghỉ việc (`OffboardEmployeeCommandHandler`) giữ nguyên.
- **Không** thêm quyền sửa hoặc xoá thông tin nhân viên cho Trưởng phòng. Hiện chỉ SystemAdmin có quyền này qua `api/admin/users`. Mục tiêu chỉ là ngang quyền với Trưởng phòng cũ.
- Quyền tạm thời của Tenant Admin khi phòng khuyết Trưởng phòng, và trang báo cáo phòng ban: để cho **Spec 2**.
- Nhân viên "chia sẻ vào Kho chung" (file vẫn nằm trong thư mục cá nhân nhưng hiển thị cả ở Kho chung kèm tên tác giả): để cho **Spec 3**.
- Không di chuyển dữ liệu của các lần bàn giao cũ đã nằm trong Kho chung. *(Quyết định của Claude)*

## 4. Không được xảy ra

- Nhân viên trong phòng thấy file cá nhân **chưa chia sẻ** của Trưởng phòng cũ.
- Nhân viên phòng khác thấy file Trưởng phòng cũ đã chia sẻ, sau khi file đó vào Kho chung.
- Tổng quota phòng thay đổi sau bàn giao, hoặc có byte quota "biến mất" hay "sinh ra".
- Quota hoặc dung lượng đã dùng hiển thị sai sau khi chuyển. Ví dụ: màn hình báo còn trống nhưng upload bị từ chối.
- File trong Kho chung bị kéo vào thư mục `[Bàn giao]`.
- Cây thư mục của phòng trên nhà cung cấp lưu trữ bị đổi cấu trúc, ngoài việc thêm thư mục Trưởng phòng mới và xoá thư mục Trưởng phòng cũ.
- Trưởng phòng mới thiếu quyền so với Trưởng phòng cũ.

## 5. Phần A: Công thức quota phòng

Cây quota hiện có đã đúng hình dạng: `Department` → (`User` cho Trưởng phòng, `User` cho từng nhân viên, `DepartmentShared`). Trưởng phòng đã có drive cá nhân và quota cá nhân riêng (`SetupDepartmentCommandHandler` cấp `QuotaOwnerKind.User`).

Yêu cầu: mọi thao tác cấp hoặc đổi quota trong phòng phải kiểm tra phần còn trống theo đúng công thức ở mục 2.1. Phần còn trống = quota phòng − (Trưởng phòng + nhân viên + Kho chung).

Chỗ sai đã biết: `CreateEmployeeCommandHandler` tính phần trống bằng `department.StorageQuotaBytes − tổng UserStorageQuotas.QuotaBytes`, **không trừ Kho chung**, và ghi `UserStorageQuota` trực tiếp thay vì đi qua `IQuotaAllocationService`. Người làm cần rà và sửa cho đúng công thức ở các luồng sau:

- Tạo nhân viên (`CreateEmployee`)
- Cấp quota nhân viên (`AllocateUserStorageQuota`)
- Cấp quota Kho chung (`AllocateDepartmentSharedQuota`)
- Duyệt yêu cầu quota (`DecideQuotaRequest`)
- Các luồng bàn giao ở Phần B

Ưu tiên dùng `QuotaAllocationService` (đã có `AllocatedToChildrenBytes` ở cấp phòng) làm nguồn sự thật.

**Sửa `TransferOwnerAsync`:** khi đích là `User`, cập nhật cả `UserStorageQuota.UsedBytes` của người nhận bằng tổng `UsedBytes` của các phần quota sau khi gộp, giống cách hàm đang làm với `SharedUsedBytes` khi đích là Kho chung.

## 6. Phần B: Bàn giao khi Trưởng phòng nghỉ việc

### 6.1 Chia file của Trưởng phòng cũ

Chỉ xét file và thư mục trong **drive cá nhân** của Trưởng phòng cũ (`DriveKind.Personal`, `DriveOwnerId = Trưởng phòng cũ`). File trong Kho chung không đụng tới.

| Nhóm | Điều kiện | Đi đâu |
|---|---|---|
| **Đã chia sẻ** | File đang có ít nhất một chia sẻ còn hiệu lực tới người khác (`FileShare`, hoặc `ResourceGrant` cho người dùng nếu luồng chia sẻ dùng bảng này) | Vào Kho chung của phòng, trong thư mục `[Chia sẻ từ] <tên TP cũ> - <ngày>` ở cấp gốc Kho chung, **giữ nguyên đường dẫn thư mục cha** để biết file đến từ đâu. Các chia sẻ cá nhân cũ trên những file này được xoá: file không còn hiện trong mục "Được chia sẻ" của người nhận cũ, vì cả phòng đã xem được qua Kho chung. |
| **Còn lại** | Mọi file và thư mục cá nhân khác | Vào thư mục `[Bàn giao] <tên TP cũ> - <ngày>` ở cấp gốc "Tài liệu của tôi" của Trưởng phòng mới, giữ nguyên cấu trúc thư mục bên trong. |

Ví dụ (TP cũ tên An):

```
Trước:                                   Sau:
Tài liệu của tôi (An)                    Kho chung
├── Báo cáo/                             └── [Chia sẻ từ] An - 2026-11-01/
│   ├── Q1.xlsx   (đã chia sẻ cho Bình)      ├── Báo cáo/
│   └── Q2.xlsx                              │   └── Q1.xlsx
├── Hợp đồng/                                └── Hợp đồng/
│   └── HD-01.pdf (đã chia sẻ cho Chi)           └── HD-01.pdf
└── Ghi chú.docx
                                         Tài liệu của tôi (TP mới)
                                         └── [Bàn giao] An - 2026-11-01/
                                             ├── Báo cáo/
                                             │   └── Q2.xlsx
                                             ├── Hợp đồng/   (rỗng)
                                             └── Ghi chú.docx
```

- Một thư mục có file đã chia sẻ thì xuất hiện ở **cả hai nơi**. Bên Kho chung chỉ chứa các file đã chia sẻ, bên `[Bàn giao]` chứa phần còn lại.
- Thư mục chỉ có file đã chia sẻ thì vẫn giữ lại bên `[Bàn giao]` dưới dạng rỗng (ví dụ `Hợp đồng/`), để nguyên cấu trúc. *(Quyết định của Claude)*
- Bên Kho chung chỉ tạo những thư mục cha thật sự cần để chứa file đã chia sẻ.

Người làm kiểm tra xem hệ thống hiện ghi nhận chia sẻ qua `FileShare`, `ResourceGrant` hay cả hai, và áp quy tắc trên cho đúng nguồn. Chia sẻ cả thư mục (nếu có) thì coi mọi file trong thư mục đó là "đã chia sẻ". *(Quyết định của Claude)*

**Liên kết với Spec 3:** nếu Spec 3 đã có khi làm spec này, thì file TP cũ đã "chia sẻ vào Kho chung" (có liên kết Kho chung) cũng thuộc nhóm **Đã chia sẻ**. Khác ở chỗ đích: file đó được chuyển thật vào **đúng thư mục Kho chung nơi nó đang hiện**, không vào `[Chia sẻ từ]`. Sau đó xoá liên kết. Quota đi theo file như 6.2. Nếu Spec 1 làm trước Spec 3, phần này do Spec 3 bổ sung.

### 6.2 Chia quota của Trưởng phòng cũ

- Gọi tổng byte đang dùng của nhóm "đã chia sẻ" là **S**.
- **S byte quota** (cả phần cấp và phần đã dùng) chuyển sang Kho chung (`QuotaOwnerKind.DepartmentShared`) theo đúng các phần quota (`QuotaAllocation`) mà các file đó đang trỏ tới. `FileEntry.QuotaAllocationId` của các file này phải trỏ sang phần quota của Kho chung.
- **Toàn bộ phần còn lại** chuyển sang Trưởng phòng mới (`QuotaOwnerKind.User`), gồm cả phần chưa dùng.
- Ví dụ: TP cũ có 5GB, đã dùng 3GB, trong đó 1GB là file đã chia sẻ. Kết quả: Kho chung +1GB (đã dùng +1GB). TP mới nhận 4GB (đã dùng 2GB), cộng dồn vào quota sẵn có của TP mới nếu có.
- Sau khi chuyển: quota và dung lượng đã dùng của TP cũ bằng 0. Tổng quota phòng không đổi. `UserStorageQuota` của TP mới và `Department.SharedQuotaBytes` / `SharedUsedBytes` khớp với tổng các phần quota tương ứng.
- `TransferOwnerAsync` hiện chỉ chuyển nguyên khối. Người làm cần thêm cách chuyển **một phần** (theo từng `QuotaAllocation`, đúng nhà cung cấp lưu trữ), hoặc cách tương đương mà vẫn giữ đúng các ràng buộc của cây quota.

### 6.3 Cây thư mục trên nhà cung cấp lưu trữ

Cây hiện tại (`ExternalFolderService`):

```
TENANT/
└── TENANT-PHONG/                            (giữ nguyên)
    ├── TENANT-PHONG-shared/                 Kho chung (giữ nguyên)
    │   └── [Chia sẻ từ] <tên TP cũ> - <ngày>/   ← mới
    ├── TENANT-PHONG-<id nhân viên>/         (giữ nguyên)
    ├── TENANT-PHONG-<id TP cũ>/             ← xoá sau khi đã chuyển hết
    └── TENANT-PHONG-<id TP mới>/            ← tạo mới nếu chưa có
        └── [Bàn giao] <tên TP cũ> - <ngày>/
```

- **TP mới qua lời mời email** (khi offboard và khi bổ nhiệm): phải tạo thư mục riêng của TP mới (provisioning, như luồng tạo tài khoản thường) **trước** khi di chuyển file thật. Tài khoản chưa kích hoạt vẫn phải được tạo thư mục.
- **TP mới là nhân viên được thăng chức:** thư mục riêng `TENANT-PHONG-<id>` đã có sẵn, giữ nguyên. File cũ của người đó giữ nguyên.
- **Di chuyển file thật:** giữ cách làm hiện tại (best-effort sau commit qua `IPhysicalMoveService`), nhưng đổi đích theo bảng ở 6.1.
- **Xoá thư mục cũ:** chỉ xoá `TENANT-PHONG-<id TP cũ>` trên nhà cung cấp lưu trữ (và bản ghi `ExternalFolder` tương ứng) khi mọi bước di chuyển file thật đã thành công và thư mục đã rỗng. Nếu có bước lỗi thì giữ lại và ghi log, để không mất file. *(Quyết định của Claude)*

### 6.4 Theo từng kịch bản

| Kịch bản | File | Quota phần còn lại |
|---|---|---|
| **Thăng chức nhân viên trong phòng** (`DesignatedEmployee`) | Theo 6.1. `[Bàn giao]` vào "Tài liệu của tôi" của người được thăng chức. | **Cộng dồn** vào quota cá nhân hiện có của người được thăng chức. |
| **Mời TP mới qua email** (`InviteNewLead`) | Theo 6.1. Thực hiện ngay lúc tạo tài khoản, người đó kích hoạt xong là thấy. *(Quyết định của Claude)* | Chuyển ngay cho tài khoản mới. *(Quyết định của Claude)* |
| **Tenant Admin tạm giữ** (`InterimHold`) | Nhóm "đã chia sẻ" vào Kho chung **ngay**. Nhóm còn lại được **giữ riêng** (nhân viên không thấy). Khi bổ nhiệm TP mới (`AssignVacantDepartmentLead`, cả thăng chức lẫn mời), nhóm này vào `[Bàn giao]` của người đó. | Phần S chuyển sang Kho chung ngay. Phần còn lại giữ riêng (vẫn nằm trong tổng quota phòng, không ai dùng được), rồi chuyển cho TP mới khi bổ nhiệm. |

**Cách "giữ riêng" trong kịch bản tạm giữ** do người làm chọn. Gợi ý *(Quyết định của Claude)*:

- Để nguyên file và quota ở drive cá nhân và `QuotaOwnerKind.User` của TP cũ. Tài khoản này đã bị khoá nên không ai upload được.
- Lưu Id của TP cũ trên `Department` để luồng bổ nhiệm biết cần chuyển gì.
- Việc chuyển file thật và xoá thư mục cũ thực hiện lúc bổ nhiệm.

Lưu ý: bước offboard hiện đặt `oldAdmin.DepartmentId = null`, nên phải đảm bảo các hàm quota vẫn tìm được cấp cha của phần quota đang giữ (hiện `ResolveParentAsync` đọc `user.DepartmentId`).

Việc Tenant Admin xem hoặc quản lý nội dung đang tạm giữ thuộc **Spec 2**. Spec này chỉ cần đảm bảo nội dung đó được giữ nguyên và chuyển đúng khi bổ nhiệm.

### 6.5 Quy tắc chung

- Thư mục `[Bàn giao]` được đánh dấu là "bàn giao chưa xác nhận". Cách đánh dấu do người làm chọn (ví dụ thêm cột vào `Folder`).
- `OffboardDepartmentAdminResultDto` và `AssignVacantDepartmentLeadResultDto` trả về số file và byte của từng nhóm, cùng số quota đã chuyển cho TP mới và cho Kho chung (thay cho `ReclaimedQuotaBytes` / `NewAdminTotalQuotaBytes = 0` hiện tại).
- `AuditLog` ghi đúng hành vi mới, không còn ghi "toàn bộ vào Kho chung".

### 6.6 Xác nhận tiếp nhận

- Trên thư mục `[Bàn giao]` chưa xác nhận có nút **"Xác nhận tiếp nhận"**.
- **Trước khi xác nhận:**
  - TP mới mở xem và tải file được.
  - TP mới **không** sửa, đổi tên, xoá, di chuyển, upload vào, hay chia sẻ bất kỳ thứ gì bên trong thư mục.
  - Backend phải chặn các thao tác này, không chỉ ẩn nút ở frontend.
- **Khi bấm xác nhận:**
  - Toàn bộ nội dung trực tiếp của `[Bàn giao]` chuyển ra cấp gốc "Tài liệu của tôi", giữ nguyên cấu trúc bên trong.
  - Trùng tên thì dùng quy tắc hiện có `FolderNameRules.NextFreeName`.
  - Di chuyển cả file thật trên nhà cung cấp lưu trữ.
  - Thư mục `[Bàn giao]` đã rỗng thì bị xoá hẳn (cả trên nhà cung cấp lưu trữ).
  - Ghi `AuditLog` "đã tiếp nhận bàn giao" gồm người tiếp nhận, thời gian, số file và tổng byte.
- Chỉ chủ drive được bấm xác nhận. Đây là thao tác một lần, không hoàn tác.

## 7. Phần C: Quyền của Trưởng phòng mới

TP mới phải làm được **đúng những gì TP cũ làm được** với phòng mình, ít nhất gồm:

- tạo nhân viên
- xem danh sách nhân viên
- cho nhân viên nghỉ việc
- khoá/mở tài khoản nhân viên (nếu TP cũ có quyền này)
- cấp quota nhân viên và Kho chung
- duyệt yêu cầu quota
- dùng Kho chung

Nhân viên do TP tạo mặc định thuộc phòng của TP và được tạo thư mục riêng `TENANT-PHONG-<id>` dưới thư mục phòng. Code hiện đã làm vậy; cần giữ đúng sau khi sửa.

Nguyên nhân lỗi tạo nhân viên chưa xác định. Người làm cần:

1. Tái hiện ở **cả 3 kịch bản**: thăng chức; mời qua email rồi kích hoạt; tạm giữ rồi bổ nhiệm (thăng chức và mời). Thử cả khi TP mới đăng nhập lại và khi đang dùng phiên cũ.
2. Tìm nguyên nhân gốc trước khi sửa. Các chỗ đáng xem:
   - quyền theo policy (`user.create`, `user.manage`, `user.read`) và `RolePermissions` của vai trò `DepartmentAdmin`
   - claim `DepartmentId` / vai trò trong token sau khi `AuthorizationVersion` tăng
   - `CreateEmployeeCommandHandler` kiểm tra `callerDeptId` và phần quota trống (Phần A)
   - tài khoản mời qua email chưa được provisioning (`ProvisioningState`)
   - trạng thái frontend lưu từ phiên trước
3. Sửa tận gốc và thêm test cho từng kịch bản.

## 7b. Phần D: Nhân viên xem Kho chung (chỉ đọc)

Hiện nhân viên không vào được Kho chung:
- Backend: `DriveAccessService.ResolveAsync` từ chối mọi vai trò khác `DepartmentAdmin` với `DriveKind.DepartmentShared`.
- Frontend: menu của nhân viên trong `Sidebar.tsx` không có mục "Kho chung".

Yêu cầu:

- Nhân viên (`Employee`) **xem danh sách, mở xem trước và tải** file trong Kho chung của **chính phòng mình**.
- Nhân viên **không** được upload, tạo thư mục, đổi tên, di chuyển, xoá, khôi phục hay chia sẻ trong Kho chung. Backend phải chặn các thao tác này, không chỉ ẩn nút.
- Nhân viên phòng khác và Tenant Admin **không** xem được Kho chung của phòng này. Quyền tạm thời của Tenant Admin để cho Spec 2.
- Quyền của Trưởng phòng với Kho chung giữ nguyên.
- Người làm tách rõ "quyền đọc" và "quyền sửa" trong `DriveAccessService` (hoặc tương đương), thay vì mở rộng hàm hiện tại cho mọi thao tác. Spec 3 sẽ dùng lại quyền đọc này.

## 8. Frontend

- Modal offboard (`OffboardDepartmentAdminModal.tsx`) và modal bổ nhiệm (`AssignVacantDepartmentLeadModal.tsx`): sửa nội dung mô tả cho đúng hành vi mới. Cụ thể: file chưa chia sẻ vào "Tài liệu của tôi" của người tiếp nhận; file đã chia sẻ vào Kho chung; quota chia tương ứng; Kho chung hiện có giữ nguyên.
- Màn hình kết quả hoặc thông báo sau offboard và bổ nhiệm: hiển thị số liệu từng nhóm theo 6.5.
- "Tài liệu của tôi" (`DriveView.tsx`):
  - thư mục `[Bàn giao]` chưa xác nhận hiển thị khác thư mục thường (nhãn hoặc biểu tượng)
  - có nút "Xác nhận tiếp nhận" kèm hộp xác nhận
  - ẩn các thao tác bị chặn bên trong thư mục này
- Màn hình quota phòng (`DepartmentQuotaView.tsx`): hiển thị đủ 4 phần của công thức (Trưởng phòng, nhân viên, Kho chung, còn trống). *(Quyết định của Claude)*
- **Đổi tên file:**
  - Menu của file trong "Tài liệu của tôi" và trong Kho chung (với TP) có `"Đổi tên"`. Bấm vào mở hộp nhập tên, điền sẵn tên hiện tại, rồi gọi API có sẵn `PATCH api/files/{id}` với body `{ "name": "<tên mới>" }`.
  - Backend chỉ đổi tên trong hệ thống, không đổi tên file trên Google Drive/OneDrive. Giữ nguyên như vậy.
  - Hộp nhập chọn sẵn phần tên, không chọn đuôi file, để người dùng không vô tình xoá đuôi. *(Quyết định của Claude)*
  - Tên rỗng hoặc dài quá 255 ký tự thì hiện lỗi `"Tên tệp không hợp lệ."` của backend.
  - Không hiện thao tác này khi đang ở chế độ chỉ đọc (trong `[Bàn giao]` chưa xác nhận, hoặc nhân viên xem Kho chung). Backend cũng chặn theo Task khoá sửa.
- Menu nhân viên (`Sidebar.tsx`): thêm mục "Kho chung" mở màn hình Kho chung ở chế độ chỉ đọc (chỉ có xem và tải, không có nút upload/sửa/xoá).
- Chi tiết giao diện do người làm chọn, theo phong cách các màn hình hiện có.

## 9. Kiểm chứng

- **Test backend cho từng kịch bản ở 6.4:**
  - file chưa chia sẻ nằm trong `[Bàn giao]` của TP mới, giữ cấu trúc
  - file đã chia sẻ nằm trong Kho chung dưới `[Chia sẻ từ]`, giữ đúng đường dẫn thư mục cha, và không còn chia sẻ cá nhân cũ
  - nhân viên cùng phòng xem được, nhân viên phòng khác không
  - file Kho chung có sẵn không đổi
  - quota và dung lượng đã dùng của TP mới và của Kho chung đúng như ví dụ ở 6.2 (cộng dồn khi thăng chức)
  - tổng quota phòng trước và sau bằng nhau
  - công thức ở mục 2.1 đúng
- **Test `TransferOwnerAsync`** sang `User`: `UsedBytes` của người nhận được cộng đúng.
- **Test provisioning:** TP mời qua email có thư mục riêng trên nhà cung cấp lưu trữ trước khi file được di chuyển. Thư mục TP cũ bị xoá khi đã rỗng và được giữ lại khi có bước di chuyển lỗi.
- **Test xác nhận tiếp nhận:**
  - các thao tác bị chặn trước khi xác nhận
  - chỉ chủ drive xác nhận được
  - sau khi xác nhận, nội dung ra cấp gốc, trùng tên được đổi tên, `[Bàn giao]` biến mất
- **Test Phần A:** tạo nhân viên hoặc cấp quota vượt phần còn trống (đã trừ Kho chung) thì bị từ chối.
- **Test Phần D:** nhân viên xem và tải được file Kho chung phòng mình. Mọi thao tác sửa bị từ chối. Nhân viên phòng khác và Tenant Admin bị từ chối.
- **Kiểm tay đổi tên file:** đổi tên trong "Tài liệu của tôi" và trong Kho chung (TP), danh sách cập nhật tên mới. Không thấy nút đổi tên ở chế độ chỉ đọc.
- **Test Phần C:** TP mới tạo được nhân viên ở cả 3 kịch bản, và nhân viên đó thuộc đúng phòng, có thư mục dưới thư mục phòng.
- Chạy toàn bộ test backend hiện có và build frontend. Báo rõ test nào đỏ sẵn từ trước.

## 10. Để người làm quyết định

- Cách đánh dấu thư mục `[Bàn giao]` chưa xác nhận và cách chặn thao tác bên trong.
- Cách chuyển một phần quota (6.2).
- Cơ chế "giữ riêng" trong kịch bản tạm giữ (có gợi ý ở 6.4).
- Migration cần thiết.
- Chi tiết giao diện.
