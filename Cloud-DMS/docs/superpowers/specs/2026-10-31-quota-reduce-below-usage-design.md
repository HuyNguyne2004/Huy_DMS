# Giảm quota dưới mức đã dùng, trả quota khi xoá hẳn, thông báo khoá/mở khoá, dung lượng thật của tài khoản lưu trữ

- **Ngày:** 2026-10-31
- **Phạm vi:** Backend `Cloud-DMS` và Frontend `Cloud-DMS-FE`
- **Liên quan:** `2026-10-28-multi-provider-folder-tree-design.md` (gọi tắt là **spec 10-28**), các mục 6.3, 6.4, 6.6, 6.7, 7.4, 7.5, 9. Tài liệu này sửa những chỗ code hiện tại chưa làm đúng spec 10-28, **thay đổi một quy tắc** của mục 6.4 (xem 2.4), và bổ sung phần thông báo cùng phần dung lượng thật của tài khoản lưu trữ.

Các điểm đánh dấu *(Quyết định của Claude)* là do Claude chọn trong lúc làm rõ yêu cầu. Chủ dự án chưa trực tiếp quyết các điểm đó.

## 1. Mục đích

Quản trị viên phải giảm được quota của cấp dưới **kể cả xuống dưới mức đang dùng**. Khi đó, những người bị ảnh hưởng **không upload được** cho tới khi xoá hẳn đủ file để dung lượng đã dùng xuống dưới quota mới. Họ phải **được báo** khi bị khoá và khi được mở lại, và thông báo **xem lại được** để không bỏ lỡ. Ngoài ra, con số "còn upload được" mà hệ thống hiển thị phải **đúng với thực tế**: không có chuyện màn hình báo còn chỗ mà bấm upload lại bị lỗi.

Hiện tại tính năng này không chạy được vì các lỗi sau. Tất cả đã được kiểm chứng bằng cách đọc code và chạy test ngày 2026-10-31.

1. **Không giảm được dưới mức đã dùng.** Mọi luồng giảm đều đi qua `QuotaAllocationService.ReduceAsync`. Hàm này chỉ cho bớt phần còn trống (`GrantedBytes − AllocatedToChildrenBytes − UsedBytes`). Nếu vượt quá phần đó, `QuotaAllocationPlanner.PlanReduce` ném lỗi `"Số dung lượng giảm vượt quá hạn mức hiện có."`. Hai test `QuotaAllocationServiceTests.SetTotal_BelowUsed_IsAllowed` và `SetTotal_DepartmentBelowAllocatedToUsers_IsAllowed_NoCascade` đang đỏ vì lỗi này.
2. **`Department.UsedBytes` (cũng là `StorageUsedBytes`) không bao giờ được cập nhật.**
   - `UploadQuota.ReserveAllocationAsync` / `ReleaseAllocationAsync` cập nhật `UserStorageQuota.UsedBytes`, `Department.SharedUsedBytes`, `Tenant.StorageUsedBytes`, nhưng bỏ sót con số của phòng.
   - Trong khi đó, `QuotaPlacementService.IsUploadLockedAsync` lại dựa vào con số này để quyết định khoá cấp phòng.
3. **Xoá hẳn không trả quota cho file không có `QuotaAllocationId`.**
   - `DriveTrashService.PurgeFolderAsync` / `PurgeFileAsync` chỉ gọi `IQuotaReleaseWriter.ReleaseAsync` khi `QuotaAllocationId.HasValue`.
   - Bốn đường xoá hẳn đều đi qua hai hàm này: xoá hẳn folder, xoá hẳn file trong thùng rác, dọn thùng rác (`EmptyTrashCommandHandler`), tự xoá sau 30 ngày (`TrashPurgeWorker`).
   - Đường "xoá vĩnh viễn" qua `FileMutationService` thì đúng.
   - Test `DriveTrashTests.PurgeFolder_ReleasesQuotaOnRecordedAllocations_DeletesRows` đang đỏ vì lỗi này.
4. **Upload phiên bản mới làm dung lượng đã dùng tăng dần.**
   - `MultipartUploadService` reserve toàn bộ kích thước mới lúc bắt đầu.
   - Lúc commit (khoảng dòng 437–443), nó chỉ trả phần reserve thừa. Phần của phiên bản cũ không được xử lý, và `QuotaAllocationId` không được cập nhật.
5. **Có thể cấp quota nhiều hơn dung lượng thật của tài khoản lưu trữ.**
   - `ProviderCapacity.AvailableForGrant` tính `min(cap − grantedToTenants, cap − UsedCapacityBytes)`.
   - `UsedCapacityBytes` gộp chung dung lượng đã dùng **ngoài** hệ thống (ghi lúc kết nối tài khoản) với dung lượng do hệ thống upload.
   - Ví dụ: tài khoản 500GB, đã dùng ngoài 10GB. Hệ thống cho cấp tổng cộng tới 500GB cho các Tenant, trong khi chỉ còn 490GB thật.
   - Ngoài ra, dung lượng thật chỉ được đọc lúc kết nối hoặc khi SystemAdmin bấm kiểm tra/cập nhật. Phần dùng ngoài tăng sau đó thì hệ thống không biết.

## 2. Phần A: Giảm quota và khoá upload

### 2.1 Ai giảm của ai
| Người giảm | Đối tượng | Luồng hiện có |
|---|---|---|
| SystemAdmin | Tenant | `ReduceTenantStorageQuotaCommand` |
| TenantAdmin | Phòng ban | `AllocateDepartmentStorageQuotaCommand` (`SetTotalAsync`) |
| DepartmentAdmin | Nhân viên | `AllocateUserStorageQuotaCommandHandler` (`SetTotalAsync`) |
| DepartmentAdmin | Kho chung phòng | `AllocateDepartmentSharedQuotaCommand` (`SetTotalAsync`) |
| Hệ thống | Quota tạm thời hết hạn | `QuotaGrantExpiryWorker` |

Ở mọi dòng trên đều **được phép** giảm xuống dưới mức đã dùng, và xuống dưới tổng đã chia cho cấp dưới. Chỉ chặn số âm. **Tăng** vượt phần chưa chia của cấp trên vẫn bị chặn như hiện tại.

Cách làm đã quyết: sửa tại một chỗ là `ReduceAsync` / `PlanReduce`. Cho phép bớt cả phần đã dùng và phần đã chia; `GrantedBytes` của một phần được phép nhỏ hơn `UsedBytes + AllocatedToChildrenBytes`. Phần "còn trống" âm được coi là 0 khi cấp cho cấp dưới hoặc khi chọn phần lúc upload. Không phần nào xuống dưới 0. Thứ tự bớt giữ nguyên ngược FIFO (phần cấp sau cùng bị bớt trước, mục 6.3 spec 10-28).

### 2.2 Giảm không lan xuống
Giảm quota phòng **không tự cắt** phần đã cấp cho nhân viên hay Kho chung. Cấp bị giảm rơi vào trạng thái "chia vượt". Muốn thu hồi thật thì cấp trên tự giảm từng cấp dưới. Quy tắc này giữ nguyên từ mục 6.3 spec 10-28.

### 2.3 Khoá theo tổng
**Chủ quota** gồm: Tenant, Phòng ban, Nhân viên (kể cả DepartmentAdmin với Drive cá nhân), Kho chung. Chủ quota **bị khoá** khi tổng đã dùng ≥ tổng quota của nó.

Dung lượng đã dùng **tính cả file trong thùng rác**:
- **Nhân viên:** file trong Drive cá nhân.
- **Kho chung:** file trong Kho chung.
- **Phòng:** tổng của mọi nhân viên trong phòng cộng Kho chung.
- **Tenant:** tổng của mọi phòng.

*(Quyết định của Claude)* **Điều kiện upload một file** giữ như code hiện tại và mục 6.4 spec 10-28: ở **mọi cấp** trên đường từ chủ Drive lên Tenant, đã dùng + kích thước file ≤ quota (file phải vừa). Ngoài ra, chuỗi phần quota trên tài khoản được chọn phải còn đủ chỗ. "Bị khoá" (đã dùng ≥ quota) là trường hợp đặc biệt: không vừa dù chỉ 1 byte, và đây là ngưỡng dùng để gửi thông báo. Ví dụ: Tenant quota 100, đã dùng 99 → upload file 10GB bị từ chối dù chuỗi OneDrive còn 10GB; màn hình hiển thị còn upload được 1GB.

Upload bị từ chối nếu **bất kỳ cấp nào** trên đường từ chủ Drive lên Tenant đang bị khoá:
- Phòng bị khoá → Trưởng phòng, mọi nhân viên và Kho chung đều không upload được, kể cả người còn dư trong quota riêng.
- Tenant bị khoá → cả Tenant không upload được.
- Nhân viên bị khoá → chỉ người đó.

"Upload" gồm:
- upload thường;
- **bắt đầu** một phiên upload nhiều phần / resumable;
- upload **phiên bản mới** của file đã có.

Phiên đã bắt đầu (đã reserve) trước khi bị giảm thì vẫn hoàn tất (mục 9 spec 10-28).

Khi bị khoá, người dùng vẫn xem, tải xuống, đổi tên, di chuyển, xoá vào thùng rác, khôi phục và xoá hẳn bình thường.

### 2.4 Tự chuyển sang tài khoản lưu trữ khác khi một tài khoản đã hết (THAY ĐỔI mục 6.4 spec 10-28)

**Tình huống:** quota được chia theo từng tài khoản lưu trữ.
- Ví dụ phòng IT có phần trên Google và phần trên OneDrive. Anh A chỉ có phần quota trên Google, cấp từ phần Google của phòng.
- Sau một lần giảm, phần Google của phòng hết chỗ. Tổng của phòng và tổng của anh A thì vẫn còn.
- Hiện tại anh A bị từ chối với lỗi "không còn phần dung lượng nào đủ chỗ".

**Quy tắc mới**, áp dụng khi upload **file mới** (upload thường hoặc bắt đầu phiên nhiều phần). Trước khi từ chối vì không có phần nào đủ chỗ, hệ thống thử **chuyển quota** của người upload:
1. Điều kiện:
   - Chủ Drive (nhân viên hoặc Kho chung) còn đủ quota **trên tổng** cho file này.
   - Không cấp nào trên đường lên Tenant bị khoá theo 2.3.
2. Tìm một tài khoản lưu trữ khác đáp ứng đủ cả ba điều sau:
   - phần quota của cấp cha (phòng, và tiếp lên Tenant) trên tài khoản đó còn **phần chưa chia cho ai** đủ cho file;
   - tài khoản đó đang hoạt động;
   - tài khoản đó còn đủ dung lượng thật (Phần D).
   Nếu có nhiều tài khoản đạt, chọn theo thứ tự FIFO của phần cha.
3. Chuyển **đúng bằng kích thước file**:
   - bớt từ phần của chủ Drive đang không dùng được (trên tài khoản đã hết);
   - thêm vào phần của chủ Drive trên tài khoản mới (tạo mới hoặc gộp với phần đã có trên tài khoản đó).
   - Tổng quota của chủ Drive **không đổi**.
4. Upload lưu file vào tài khoản mới. Đường dẫn folder vật lý còn thiếu được tạo ngay lúc đó (mục 6.5 spec 10-28, `ExternalFolderService`).
5. Việc chuyển quota và reserve phải nằm trong **cùng một giao dịch**. Hai upload đồng thời tranh cùng một chỗ trống thì chỉ một bên thắng; bên kia báo hết dung lượng, giống quy tắc upload đồng thời hiện có.

**Không lấy** quota đã cấp cho người khác (ví dụ chị B), kể cả khi chị B chưa dùng.

*(Quyết định của Claude)* Các quy tắc bổ sung cho việc chuyển:
- **Chỉ chuyển ở cấp chủ Drive** (nhân viên hoặc Kho chung). **Không** tự chuyển phần quota của **phòng** giữa các tài khoản. Ví dụ: phòng không có phần OneDrive, dù Tenant còn chỗ trên OneDrive, thì không tự tạo phần OneDrive cho phòng. Việc chia quota của phòng theo tài khoản là quyết định của TenantAdmin. Trường hợp này tính là khoá thực tế (2.5), và Trưởng phòng được báo để xin TenantAdmin cấp thêm.
- **Tài khoản thật đã đầy** (Phần D) được coi là không dùng được, cả khi chọn phần để upload lẫn khi chọn tài khoản để chuyển. Hệ thống thử lần lượt: phần sẵn có còn chỗ cả về quota lẫn dung lượng thật, rồi đến việc chuyển. Chỉ báo "Kho lưu trữ tạm thời hết chỗ" khi mọi lựa chọn đều bị chặn **chỉ vì** dung lượng thật.
- **Chuyển ở bước bắt đầu phiên upload nhiều phần là vĩnh viễn.** Phiên hết hạn hay bị huỷ thì phần reserve được trả như hiện tại, còn quota đã chuyển vẫn nằm ở tài khoản mới. Tổng không đổi nên không cần chuyển ngược.

**Phiên bản mới của file đã có:** vẫn phải ở cùng tài khoản với file cũ (mục 7.4 điểm 6 spec 10-28), **không** tự chuyển. Nếu tài khoản đó hết chỗ thì báo lỗi hết dung lượng, kèm gợi ý "Lưu thành tệp mới". Frontend hiển thị lựa chọn này; chọn thì upload như file mới, và file mới được phép chuyển tài khoản theo quy tắc trên.

### 2.5 "Khoá thực tế": quota trên giấy còn nhưng không upload được
Nếu chủ Drive **không khoá theo tổng** (2.3) nhưng **không chuyển được** theo 2.4 vì mọi chỗ trống đã cấp cho người khác, thì chủ Drive đó coi là **bị khoá thực tế**. Ngưỡng là không upload được dù chỉ 1 byte.
- Họ nhận **thông báo khoá** như người bị khoá theo tổng (Phần C).
- **DepartmentAdmin** của phòng nhận thêm một thông báo: "phòng đang chia vượt trên tài khoản lưu trữ <tên>; những người sau không upload được: …". Lý do: chỉ Trưởng phòng gỡ được, bằng cách giảm phần chưa dùng của ai đó hoặc xin thêm quota từ TenantAdmin.

Trường hợp **tài khoản lưu trữ thật đã đầy** (Phần D) **không** phải khoá thực tế. Người upload thấy lỗi "Kho lưu trữ tạm thời hết chỗ, quản trị viên đã được báo". SystemAdmin nhận thông báo (D.3). Người upload **không** nhận thông báo khoá.

### 2.6 Hiển thị dung lượng còn upload được
Mọi nơi hiển thị dung lượng còn lại cho **người dùng cuối** (Drive cá nhân, Kho chung) phải hiển thị **dung lượng thực sự còn upload được** cho một file. Con số này đã xét:
- khoá theo tổng ở mọi cấp;
- chỗ trống của chuỗi phần cha trên từng tài khoản;
- khả năng chuyển tài khoản theo 2.4.

Con số này không tính dung lượng thật của tài khoản lưu trữ (Phần D lo việc đó). Màn hình quản trị vẫn hiển thị quota và đã dùng như hiện tại.

### 2.7 Gỡ khoá
Khoá (theo tổng hoặc thực tế) tự gỡ, không có thao tác mở khoá thủ công. Các cách gỡ:
- **xoá hẳn** file/folder (bất kỳ đường nào ở mục 1 điểm 3, hoặc qua `FileMutationService`). Xoá vào thùng rác **không** giải phóng dung lượng.
- cấp trên **tăng** quota;
- với khoá thực tế: thêm một cách nữa là Trưởng phòng giảm phần chưa dùng của người khác, làm phòng có lại chỗ trống.

## 3. Phần B: Xoá hẳn trả quota đúng chỗ

- Mỗi file bị xoá hẳn phải giảm dung lượng đã dùng ở **đúng phần quota đã trừ lúc upload** (`FileEntry.QuotaAllocationId`) và mọi phần cha của nó. Đồng thời giảm **mọi con số tổng** liên quan:
  - con số của chủ Drive: `UserStorageQuota.UsedBytes` hoặc `Department.SharedUsedBytes`;
  - `Department.UsedBytes`;
  - `Tenant.StorageUsedBytes`;
  - phần "dùng bởi hệ thống" của tài khoản lưu trữ.
- `Department.UsedBytes` cũng phải **tăng khi upload**, cùng chỗ với các con số tổng khác.
- Bỏ điều kiện `QuotaAllocationId.HasValue` ở `DriveTrashService.PurgeFolderAsync` / `PurgeFileAsync`, để mọi file đều đi qua `IQuotaReleaseWriter.ReleaseAsync`. *(Quyết định của Claude)* File không có `QuotaAllocationId` đi theo đường xử lý file cũ đã có. Theo mục 7.5 spec 10-28, DB chỉ là dữ liệu test và được reset/seed lại, nên sau reset không còn file loại này. Phần xử lý này là phòng thủ, không cần backfill.
- Mỗi file chỉ được trả **một lần**. Giữ cơ chế `QuotaReleasedAt`: set **trước** `SaveChanges`, trả quota **sau**.
- **Bất biến:** lượng quota đang tính cho một file luôn bằng lượng sẽ được trả khi xoá hẳn file đó. Phải sửa luồng upload phiên bản mới (mục 1 điểm 4):
  - dùng phần quota của file cũ;
  - chỉ tính phần chênh lệch, hoặc tính theo quy tắc `RetainedStagingBytes` hiện có cho bản cũ được giữ;
  - sau khi xoá hẳn file, mọi con số quay về như trước lần upload đầu.
- **Sửa dữ liệu một lần:** tính lại `Department.UsedBytes` = tổng `UsedBytes` các `QuotaAllocation` của phòng. *(Quyết định của Claude)* **Nguồn đúng là bảng phân bổ.** Các con số tổng khác nếu lệch cũng tính lại từ bảng phân bổ. Việc tính lại không gửi thông báo.

## 4. Phần C: Thông báo khoá / mở khoá và xem lại thông báo

### 4.1 Khi nào gửi
*(Quyết định của Claude cho phần chi tiết)*
- **Thông báo khoá:** gửi khi một lần **giảm quota** (gồm cả quota tạm thời hết hạn) **để lại** một chủ quota ở trạng thái khoá theo tổng (2.3) hoặc khoá thực tế (2.5), **và** chủ quota đó chưa có lần khoá nào đang mở đã được thông báo. Sau đó ghi nhận "đang khoá, đã thông báo".
  - Bao gồm cả chủ quota **vốn đã đầy** do tự upload rồi bị giảm thêm. Quota vừa bị cắt nên họ cần biết.
- **Thông báo mở khoá:** gửi khi một chủ quota đang ở trạng thái "đang khoá, đã thông báo" trở lại upload được. Sau đó xoá ghi nhận.
- Mỗi lần khoá có đúng **một** thông báo khoá và **một** thông báo mở khoá. Giảm thêm khi đang khoá thì không gửi lại. Không gửi "mở khoá" nếu chưa gửi "khoá".
- *(Quyết định của Claude)* **Khoá thực tế (2.5)** còn có thể bắt đầu do thao tác khác ngoài việc giảm. Vì vậy phải kiểm tra lại trạng thái khoá thực tế của **mọi chủ Drive trong phòng** sau mỗi sự kiện làm thay đổi chỗ trống chưa chia của phòng:
  - giảm (mọi cấp phía trên phòng, hoặc chính phòng);
  - cấp hoặc tăng quota cho bất kỳ ai trong phòng;
  - quota tạm thời hết hạn;
  - một lần chuyển tài khoản (2.4).
  
  Ai chuyển sang khoá thực tế thì nhận thông báo khoá. Ai hết khoá thì nhận thông báo mở khoá. Upload thường không tiêu vào chỗ chưa chia của phòng (chỉ tiêu phần đã cấp của chính chủ Drive), nên không cần kiểm tra lại sau mỗi upload.
- *(Quyết định của Claude)* **Bàn giao khi nghỉ việc** (`OffboardEmployeeCommandHandler`, `OffboardDepartmentAdminCommandHandler`) chuyển cả file lẫn quota của người nghỉ sang Kho chung (`TransferOwnerAsync`). Luồng này giữ nguyên. Tuy nhiên, nếu người nghỉ đang dùng vượt quota (đã bị giảm trước đó), Kho chung có thể rơi vào trạng thái khoá. Vì vậy sau bàn giao cũng phải kiểm tra trạng thái khoá của Kho chung và gửi thông báo khoá cho DepartmentAdmin nếu có.
- Bị giảm nhưng vẫn upload được thì không gửi gì.
- Tự upload tới đầy (không phải do giảm) thì không gửi.

### 4.2 Ai nhận
| Chủ quota bị khoá | Người nhận |
|---|---|
| Tenant | Mọi người dùng **đang hoạt động** trong Tenant: TenantAdmin, các DepartmentAdmin, nhân viên |
| Phòng ban | Mọi người dùng đang hoạt động trong phòng: DepartmentAdmin và nhân viên |
| Kho chung | DepartmentAdmin của phòng |
| Nhân viên / DepartmentAdmin (Drive cá nhân) | Chính người đó |
| Khoá thực tế (2.5) | Chính chủ Drive đó. DepartmentAdmin của phòng nhận thêm thông báo "chia vượt" |

- *(Quyết định của Claude)* Người nhận là mọi người thuộc phạm vi, **không loại trừ** người vừa thực hiện việc giảm. Ví dụ DepartmentAdmin giảm Kho chung hoặc quota cá nhân của chính mình vẫn nhận, để có bản ghi xem lại.
- Thông báo mở khoá gửi cho người dùng đang hoạt động thuộc phạm vi tại thời điểm mở khoá.

### 4.3 Nội dung (tiếng Việt)
- **Khoá:**
  - cấp bị giảm: cá nhân / Kho chung / phòng `<tên>` / tổ chức `<tên>`;
  - quota mới và dung lượng đang dùng;
  - dung lượng cần **xoá hẳn** để upload lại (= đã dùng − quota + 1 byte, hiển thị làm tròn lên theo đơn vị dễ đọc);
  - lưu ý: file trong thùng rác vẫn bị tính, phải dọn thùng rác.
- **Giảm về 0** *(Quyết định của Claude)*: "quota của <cấp> đã bị thu hồi toàn bộ, liên hệ <người quản lý cấp trên> để được cấp lại". Không ghi "cần xoá X". Mở khoá khi được cấp lại và đã dùng < quota.
- **Khoá thực tế:** "quota của bạn còn nhưng phòng hiện không còn chỗ trống trên các tài khoản lưu trữ; Trưởng phòng đã được báo".
- **Quota tạm thời hết hạn** *(Quyết định của Claude)*: `QuotaGrantExpiryWorker` đã gửi thông báo hết hạn. Nếu việc hết hạn còn gây khoá, **gộp thành một thông báo** cho người nhận đó.
- **Mở khoá:** cấp nào đã có thể upload lại.

### 4.4 Kênh
Lưu trong ứng dụng (bảng `Notifications` hiện có, `Channel = InApp`) **và** gửi email, theo mẫu `QuotaNotificationService`. Lỗi gửi email chỉ ghi log, không làm hỏng thao tác giảm quota, xoá hẳn hay upload.

### 4.5 Xem lại thông báo
- **Hiện trạng:**
  - Backend có bảng `Notifications` nhưng **chưa có API** để người dùng đọc.
  - Frontend `NotificationDrawer` (`Cloud-DMS-FE/src/layouts/NotificationDrawer.tsx`) đang hiển thị **3 thông báo mẫu viết cứng**.
  - Số trên chuông là `notificationCount` giả trong `TenantContext`.
- **API mới**, chỉ thao tác trên thông báo của chính người gọi:
  - danh sách, mới nhất trước, có phân trang;
  - số chưa đọc;
  - đánh dấu một thông báo đã đọc;
  - đánh dấu tất cả đã đọc.
  
  Danh sách gồm mọi thông báo của người đó, kể cả thông báo xin quota đang được ghi sẵn.
- **Frontend:**
  - ngăn kéo hiển thị dữ liệu thật, phân biệt đã đọc/chưa đọc;
  - chuông hiển thị số chưa đọc thật;
  - nút "xoá hết" đổi thành "đánh dấu tất cả đã đọc". Thông báo **không bị xoá**;
  - bấm vào thông báo thì đánh dấu đã đọc;
  - dữ liệu còn nguyên sau khi tải lại trang.

## 5. Phần D: Dung lượng thật của tài khoản lưu trữ

### D.1 Tách hai con số
Với mỗi tài khoản lưu trữ (`StorageProvider`), lưu riêng:
- **Dùng bởi hệ thống:** tổng dung lượng file do hệ thống lưu trên tài khoản. Tăng khi upload, giảm khi xoá hẳn (Phần B).
- **Dùng ngoài hệ thống:** = dung lượng đã dùng thật do Google/OneDrive báo − dùng bởi hệ thống, không âm. Lấy lúc kết nối và mỗi lần đọc lại.

**Còn cấp được cho Tenant** = tổng dung lượng thật − dùng ngoài hệ thống − tổng đã cấp cho các Tenant, không âm. Công thức này thay cho `ProviderCapacity.AvailableForGrant`. Cấp quota Tenant vượt con số này bị chặn.

Kiểm tra dung lượng tài khoản lúc reserve upload phải dùng: dùng bởi hệ thống + dùng ngoài hệ thống + kích thước file ≤ tổng dung lượng thật.

### D.2 Đọc lại định kỳ
Một tác vụ nền định kỳ đọc lại dung lượng thật của mọi tài khoản đang hoạt động, qua `GetProviderQuotaAsync` đã có (Google `about.get storageQuota`, OneDrive `drive.quota`), rồi cập nhật tổng dung lượng và phần dùng ngoài. Các nút kiểm tra/cập nhật tài khoản hiện có cũng cập nhật theo cách này.

### D.3 Cảnh báo SystemAdmin
Gửi thông báo (in-app + email) cho mọi SystemAdmin khi một tài khoản rơi vào một trong hai tình trạng:
- **sắp thiếu:** dung lượng thật còn trống < tổng quota đã cấp cho Tenant mà chưa dùng. Nghĩa là đã hứa nhiều hơn thực có;
- **đầy:** lúc chọn phần hoặc chọn tài khoản để chuyển khi upload (2.4), hệ thống phát hiện tài khoản thật không đủ chỗ cho file. Áp dụng cả khi upload cuối cùng vẫn thành công nhờ dùng tài khoản khác.

Mỗi tình trạng chỉ báo **một lần** cho tới khi hết, theo cùng cơ chế "một lần khoá / một lần mở" ở 4.1. Khi tình trạng hết thì gửi một thông báo "đã ổn". *(Quyết định của Claude)* Điều kiện hết:
- **sắp thiếu:** hết khi điều kiện "sắp thiếu" không còn đúng ở lần đọc lại hoặc lần cấp/giảm tiếp theo;
- **đầy:** hết khi dung lượng thật còn trống (tổng − dùng ngoài − dùng bởi hệ thống) ≥ 1 GiB. Kiểm tra ở lần đọc lại định kỳ hoặc sau khi xoá hẳn file trên tài khoản đó. Ngưỡng 1 GiB là hằng số cấu hình, để tránh báo đi báo lại liên tục.

### D.4 Hiển thị cho SystemAdmin
Màn hình tài khoản lưu trữ hiển thị:
- tổng dung lượng thật;
- dùng ngoài hệ thống;
- dùng bởi hệ thống;
- đã cấp cho Tenant;
- còn cấp được;
- thời điểm đọc lại gần nhất.

## 6. Không làm
- Dòng cảnh báo cố định trên màn hình khi bị khoá.
- Thay đổi luồng xin thêm quota (QuotaRequest) và luồng duyệt.
- TenantAdmin / SystemAdmin có Drive hoặc upload.
- Thông báo real-time (WebSocket/SignalR).
- Tự cắt quota cấp dưới khi giảm cấp trên.
- Lấy quota đã cấp cho người khác để nhường cho người đang bị khoá.
- Tự chép file cũ sang tài khoản lưu trữ khác.
- Xoá thông báo.
- Cảnh báo trước khi giảm ("giảm như vậy sẽ làm X người không upload được"). Có thể làm sau.

## 7. Điều không được xảy ra
- Giảm quota bị từ chối chỉ vì dưới mức đã dùng hoặc dưới tổng đã chia.
- Xoá hẳn đủ file mà vẫn bị khoá, hoặc chưa đủ mà đã upload được.
- Một file xoá hẳn làm quota bị trả hai lần, hoặc không được trả.
- Màn hình người dùng báo còn upload được X, nhưng upload một file nhỏ hơn X bị từ chối vì quota. Lỗi do tài khoản thật đầy (Phần D) là ngoại lệ duy nhất.
- Chuyển tài khoản (2.4) làm thay đổi tổng quota của ai, hoặc lấy quota của người khác.
- Tổng quota cấp cho Tenant trên một tài khoản vượt dung lượng thật trừ phần dùng ngoài, tính tại thời điểm cấp.
- Người dùng bị khoá mà không nhận được thông báo, hoặc nhận thông báo trùng cho cùng một lần khoá.
- Người dùng thấy thông báo của người khác.
- Lỗi email làm hỏng thao tác chính.

## 8. Ràng buộc
- Clean Architecture + CQRS (MediatR) như phần còn lại của `Cloud-DMS`. MySQL, EF Core.
- Test đơn vị dùng EF InMemory (`TestDbContextFactory`), nên mọi nhánh `IsRelational()` / `ExecuteUpdate` phải có nhánh InMemory tương đương như code hiện có.
- Kiểm tra quota lúc upload vẫn dùng conditional update để đúng khi có upload đồng thời.
- Frontend: React + TypeScript, gọi API qua `src/api/axiosClient.ts` và `endpoints.ts`.
- Mọi chuỗi hiển thị cho người dùng bằng tiếng Việt.
- DB là dữ liệu test, được reset/seed lại (mục 7.5 spec 10-28). Migration chỉ đổi schema. `DbInitializer` phải seed dữ liệu khớp mô hình mới.

## 9. Để người xây dựng quyết định
- Cách lưu trạng thái "đang khoá, đã thông báo" cho mỗi chủ quota và mỗi tài khoản lưu trữ: bảng riêng hoặc cột. Phải đúng khi có nhiều thao tác đồng thời.
- Chỗ phát hiện chuyển trạng thái khoá/mở khoá: đồng bộ ngay sau thao tác, hoặc worker định kỳ, miễn người dùng nhận thông báo trong vài phút.
- Cách tính "khoá thực tế" và "dung lượng còn upload được" (2.5, 2.6) sao cho đủ nhanh.
- Duy trì `Department.UsedBytes` bằng cập nhật cùng lúc khi reserve/release, hay suy ra từ bảng phân bổ.
- Tách "dùng bởi hệ thống" / "dùng ngoài hệ thống": thêm cột mới, hay đổi nghĩa `UsedCapacityBytes`.
- Chu kỳ đọc lại dung lượng thật.
- Cột phân loại cho `Notification` (ví dụ `Type`) và chỉ mục cho truy vấn "chưa đọc của tôi".
- Đường dẫn API, kích thước trang, cách frontend làm mới số chưa đọc.
- Mẫu email.

## 10. Kiểm thử bắt buộc
- **Ba test đang đỏ** phải xanh mà không sửa nội dung kiểm tra:
  - `SetTotal_BelowUsed_IsAllowed`;
  - `SetTotal_DepartmentBelowAllocatedToUsers_IsAllowed_NoCascade`;
  - `PurgeFolder_ReleasesQuotaOnRecordedAllocations_DeletesRows`.
- **Giảm ở từng cấp** trong bảng 2.1 xuống dưới mức đã dùng: thành công, và upload bị từ chối đúng phạm vi:
  - Tenant → mọi người;
  - phòng → mọi người trong phòng và Kho chung, phòng khác không bị;
  - nhân viên → chỉ người đó.
- **Xoá hẳn và khoá:**
  - xoá vào thùng rác không gỡ khoá;
  - xoá hẳn đến khi đã dùng < quota thì gỡ khoá, với từng đường trong 4 đường xoá hẳn;
  - file không có `QuotaAllocationId` cũng được trả quota.
- **Con số tổng:**
  - upload rồi xoá hẳn: `Department.UsedBytes` tăng rồi giảm đúng;
  - upload phiên bản mới rồi xoá hẳn: mọi con số quay về như trước lần upload đầu.
- **Chuyển tài khoản (2.4):**
  - phần Google của phòng hết, phần OneDrive của phòng còn chỗ chưa chia → file mới của anh A lưu sang OneDrive, tổng quota của anh A không đổi;
  - phần OneDrive đã cấp hết cho chị B → anh A bị từ chối, quota của chị B không đổi, anh A và Trưởng phòng nhận thông báo đúng 2.5;
  - phiên bản mới của file trên Google khi Google hết chỗ → lỗi hết dung lượng, không chuyển;
  - hai upload đồng thời tranh chỗ trống cuối → đúng một bên thành công;
  - phòng không có phần trên tài khoản còn chỗ → không tự tạo phần cho phòng, anh A khoá thực tế;
  - Trưởng phòng cấp hết chỗ OneDrive còn lại cho chị B → anh A (đang không còn chỗ trên Google) nhận thông báo khoá thực tế;
  - phần hiện tại của anh A còn quota nhưng tài khoản thật đã đầy, tài khoản khác còn chỗ → upload thành công sang tài khoản kia, SystemAdmin nhận thông báo "đầy".
- **Mức cấp trên:** Tenant quota 100, đã dùng 99 → file 10GB bị từ chối, màn hình báo còn 1GB.
- **Dung lượng còn upload được (2.6)** khớp với kết quả upload thật trong các tình huống trên.
- **Thông báo:**
  - đúng người nhận theo 4.2;
  - không gửi khi giảm mà vẫn upload được;
  - không trùng khi giảm hai lần;
  - mở khoá đúng một lần;
  - giảm về 0 dùng nội dung "thu hồi toàn bộ";
  - lỗi email không làm hỏng thao tác.
- **API thông báo:** chỉ trả thông báo của người gọi; đánh dấu đã đọc / tất cả; số chưa đọc đúng.
- **Phần D:**
  - tài khoản 500GB dùng ngoài 10GB → cấp tối đa 490GB cho các Tenant cộng lại;
  - dùng ngoài tăng sau khi đọc lại → con số "còn cấp được" giảm theo, và SystemAdmin nhận cảnh báo "sắp thiếu" một lần;
  - upload bị từ chối vì tài khoản thật đầy → lỗi "kho lưu trữ tạm thời hết chỗ", SystemAdmin nhận thông báo, người upload không nhận thông báo khoá.
- **Frontend:** ngăn kéo hiển thị dữ liệu thật, số chưa đọc đúng, còn sau khi tải lại trang. Gợi ý "Lưu thành tệp mới" hoạt động. Màn hình tài khoản lưu trữ hiển thị đủ các con số ở D.4.
