# Định tuyến người duyệt yêu cầu tăng quota theo cơ cấu tổ chức — Thiết kế

| Mục | Nội dung |
|---|---|
| Ngày | 30/10/2026 |
| Trạng thái | Chờ duyệt |
| Liên quan | `sdd/plan/plan_tang_quota_tasks.md` (BR-05, BR-08, E-03, Q-8, T-13, T-18, T-19, T-29, T-30), `docs/superpowers/specs/2026-10-28-multi-provider-folder-tree-design.md` (bắt buộc tuân theo, xem mục 4.7), `docs/superpowers/plans/2026-10-28-multi-provider-folder-tree-frontend.md` |
| Phạm vi | Backend `Cloud-DMS` là chính; FE `Cloud-DMS-FE` chỉ chỉnh nhỏ |

## 1. Vấn đề và lý do

Ngày 25/10/2026: Tenant admin gửi yêu cầu tăng quota thì System admin thấy và duyệt được. Nhưng yêu cầu do User gửi và yêu cầu do Department admin gửi đều **không hiện ra** ở phía người phải duyệt.

**Nguyên nhân gốc:** người duyệt đang được chọn là **người đã tạo tài khoản** của người yêu cầu (`User.CreatedByUserId`), và được lưu cố định vào `QuotaRequest.ApproverId` lúc tạo request:

- `CreateQuotaRequestCommandHandler.cs:88`: `approverId = requester.CreatedByUserId`.
- `GetPendingQuotaRequestsForApproverQueryHandler.cs:51`: danh sách chờ duyệt chỉ lọc `ApproverId == người đang đăng nhập`.
- `DecideQuotaRequestCommandHandler.cs:145` và `RejectQuotaRequestCommandHandler.cs:61`: chỉ đúng `ApproverId` mới được duyệt hoặc từ chối.
- `QuotaRequestEscalationWorker.cs:159`: khi leo thang cũng lấy `CreatedByUserId` của người duyệt cũ.

Người tạo tài khoản không nhất thiết là người quản lý trực tiếp. Nhân viên có thể do Tenant admin hoặc System admin tạo (`CreateEmployeeCommandHandler` cho phép cả ba vai trò). Khi phòng ban đổi trưởng phòng (offboard, gán lead mới), nhân viên cũ vẫn trỏ về người tạo cũ. Tenant admin chạy đúng chỉ vì tình cờ luôn do System admin tạo.

Lỗi thứ hai cùng gốc: điều kiện "còn đủ quota để duyệt" đang tính theo **vai trò của người duyệt** (`ApproverRemainingQuotaCalculator`), trong khi dung lượng thực tế lại được cắt từ **quota của cấp cha theo cơ cấu** (`QuotaAllocationService.GrantSubAsync` → `ResolveParentAsync`). Hai cách tính này sẽ lệch nhau ngay khi người duyệt không phải là cấp cha trực tiếp, tức trường hợp phòng ban trống trưởng phòng hoặc yêu cầu đã leo thang.

## 2. Mục tiêu

1. Người duyệt được xác định **theo cơ cấu tổ chức tại thời điểm xem hoặc duyệt**, không theo người tạo tài khoản:
   - User (Employee) xin → Department admin **hiện tại** của phòng ban chứa User đó.
   - Department admin xin → Tenant admin của tổ chức đó.
   - Tenant admin xin → System admin.
2. Khi đổi trưởng phòng, quyền duyệt chuyển ngay sang trưởng phòng mới, kể cả với các yêu cầu đã gửi trước đó.
3. Khi phòng ban trống trưởng phòng, yêu cầu của nhân viên phòng đó do cấp cao hơn (Tenant admin) duyệt.
4. Khi yêu cầu chờ quá M ngày (`QuotaRequestConstants.EscalationDays`), yêu cầu được đẩy lên cấp trên. Cấp trên **xem và duyệt được**, cấp dưới vẫn xem và duyệt được.
5. Trước khi duyệt, hệ thống kiểm tra phần quota còn lại của **nguồn cấp** (xem mục 4). Nếu không đủ, người duyệt phải tự xin thêm từ cấp trên. Các yêu cầu đang "lạc" hiện có trong DB sẽ tự hiện ra đúng chỗ mà không cần sửa dữ liệu.

## 3. Ngoài phạm vi / không làm

- **Không** tự động gửi yêu cầu lên cấp trên khi thiếu quota. Việc xin thêm do người duyệt bấm tay.
- **Không** tự động từ chối yêu cầu của cấp dưới khi người duyệt thiếu quota. Yêu cầu vẫn ở trạng thái chờ duyệt.
- **Không** đổi thuật toán phân bổ đa tài khoản lưu trữ (FIFO, `QuotaAllocationPlanner`), luồng hết hạn quota tạm thời, hay quota của Kho chung phòng.
- **Không** thay đổi cách cấp quota ban đầu khi tạo tài khoản.
- Không có trường hợp nào được phép gây ra: một người không thuộc chuỗi quản lý lại thấy hoặc duyệt được yêu cầu của người khác (lộ dữ liệu giữa phòng ban hoặc giữa tổ chức). Đây là tiêu chí thất bại kể cả khi các luồng khác chạy đúng.

## 4. Quy tắc nghiệp vụ

### 4.1 Nguồn cấp quota (không đổi so với code hiện tại, chỉ ghi rõ)

| Người yêu cầu | Quota được tăng | Nguồn cấp (bị trừ phần còn lại) |
|---|---|---|
| Employee thuộc phòng D | `UserStorageQuota` của User | Quota phòng ban D (`OwnerKind.Department`) |
| Department admin của phòng D | Quota phòng ban D (`Department.QuotaBytes`) | Quota tổ chức T (`OwnerKind.Tenant`) |
| Tenant admin của tổ chức T | Quota tổ chức T | Dung lượng còn trống của tài khoản lưu trữ (provider) do System admin chọn |

**Nguồn cấp gắn với người yêu cầu, không gắn với người duyệt.** Dù ai bấm duyệt (trưởng phòng, Tenant admin khi phòng trống, hay cấp trên khi đã leo thang), dung lượng cho nhân viên luôn cắt từ quota phòng ban của nhân viên đó.

### 4.2 Ai được xem và duyệt một yêu cầu đang chờ

Gọi R là người yêu cầu. Tập "người duyệt hợp lệ" của một request được tính tại thời điểm truy vấn:

| R là | Cấp duyệt chính | Thêm cấp trên khi… |
|---|---|---|
| Employee phòng D, tổ chức T | Mọi Department admin **đang hoạt động** có `DepartmentId = D` | D không có Department admin nào đang hoạt động, **hoặc** request đã leo thang → mọi Tenant admin đang hoạt động của T |
| Department admin phòng D, tổ chức T | Mọi Tenant admin đang hoạt động của T | T không có Tenant admin nào đang hoạt động, **hoặc** request đã leo thang → System admin |
| Tenant admin tổ chức T | System admin | (không có cấp trên hơn) |

- "Đang hoạt động" = `IsActive == true` và có role tương ứng, xác định bằng `QuotaAccountRoles.Resolve` (role cao nhất). Hệ quả, giữ đúng như vậy:
  - Một người vừa là Tenant admin vừa là Department admin không được tính là trưởng phòng D.
  - Trưởng phòng mới được tạo qua offboard hoặc gán lead (`IsActive = false` cho đến khi kích hoạt tài khoản) chưa được tính. Trong lúc chờ kích hoạt, phòng coi như trống trưởng phòng và Tenant admin duyệt hộ.
  - Điều kiện lọc SQL phải dùng cùng quy tắc này.
- Người yêu cầu chưa gắn phòng ban (`DepartmentId == null`, tài khoản self-setup), với các request cũ còn chờ: Tenant admin của tổ chức thấy và xử lý (thường là từ chối). Request mới loại này bị chặn ngay lúc tạo (mục 6, bước 2).
- Một người yêu cầu không bao giờ là người duyệt của chính mình. Ví dụ, nếu một Tenant admin cũng mang role Department admin thì không được tự duyệt yêu cầu của mình.
- Khi phòng ban có trưởng phòng mới, Tenant admin **không còn** thấy các yêu cầu chưa leo thang của phòng đó (theo quy tắc trên, tự động).
- Nhiều người cùng hợp lệ (ví dụ nhiều Tenant admin): tất cả đều thấy và đều duyệt được. Ai thao tác trước thì người đó xử lý. Cơ chế optimistic concurrency hiện có (`RowVersion`) đảm bảo chỉ một thao tác thành công.

Cùng một quy tắc này áp dụng cho: danh sách chờ duyệt, duyệt đủ hoặc một phần, từ chối, thông báo khi có request mới, nhắc nhở, và leo thang.

### 4.3 Kiểm tra đủ quota khi duyệt

- Phần còn lại dùng để kiểm tra = phần còn lại **của nguồn cấp ở mục 4.1** (Σ `GrantedBytes − AllocatedToChildrenBytes` của owner nguồn). Không tính theo vai trò của người duyệt.
- Với Tenant admin là người yêu cầu: giữ nguyên cách hiện tại (System admin chọn provider, kiểm tra dung lượng còn trống của provider trong `GrantTenantAsync`).
- **System admin không bị giới hạn bởi quota của tổ chức**, vì hệ thống có nhiều tài khoản lưu trữ (Google Drive 1, 2, 3…, OneDrive 1, 2…) để cấp. Khi System admin duyệt hộ yêu cầu của một Department admin (tổ chức không có Tenant admin hoặc request đã leo thang) mà tổ chức không đủ:
  - Modal duyệt hiện bộ chọn tài khoản lưu trữ (cùng kiểu với khi duyệt Tenant admin).
  - Khi duyệt, trong **cùng một transaction**: cấp phần thiếu (= mức duyệt − phần còn lại của tổ chức) cho tổ chức từ tài khoản đã chọn (`GrantAsync(Tenant, …, storageProviderId)`), rồi cắt cho phòng ban như bình thường (`GrantAsync(Department, …)`).
  - Giới hạn duy nhất là dung lượng trống của tài khoản lưu trữ đã chọn. Lịch sử ghi cả hai bước: tổ chức được cấp thêm, phòng ban được cấp.
  - Nếu tổ chức vẫn đủ thì không cần chọn tài khoản, duyệt như bình thường.
  - Ngoại lệ "System admin luôn đủ" (`long.MaxValue` trong `ApproverRemainingQuotaCalculator`) được thay bằng quy tắc này.
- Người duyệt khác (Department admin, Tenant admin) không đủ → không cho duyệt vượt. Người duyệt vẫn có thể duyệt một phần trong mức còn lại, hoặc từ chối (kèm lý do), hoặc để chờ và đi xin thêm.

### 4.4 Khi người duyệt thiếu quota

Màn hình duyệt hiển thị: "Phòng ban còn X, yêu cầu Y, thiếu Y − X" (hoặc "Tổ chức còn…" tương ứng), kèm nút **"Xin thêm từ cấp trên"**.

- Bấm nút → mở form xin quota sẵn có (`RequestQuotaModal`) cho **chính người duyệt**, với số lượng điền sẵn bằng phần thiếu. Người duyệt có thể sửa số trước khi gửi.
- Nếu người duyệt đã có một yêu cầu đang chờ (BR-01: mỗi người chỉ một request chờ cho mỗi loại quota) → nút hiển thị trạng thái "Đã gửi yêu cầu, đang chờ duyệt" thay vì mở form.
- Khi người đang duyệt không phải trưởng phòng (ví dụ Tenant admin duyệt hộ khi phòng trống) mà phòng ban thiếu quota: Tenant admin dùng chức năng chia quota cho phòng ban sẵn có để cấp thêm cho phòng, rồi duyệt. Màn hình chỉ cần báo thiếu và không hiện nút "Xin thêm từ cấp trên" trong trường hợp này.

### 4.5 Leo thang khi chờ quá M ngày

- Job leo thang chỉ còn một nhiệm vụ: request `Pending`, chưa leo thang, và `CreatedAt <= now − M ngày` → đặt `EscalatedForOverdue = true`, ghi `QuotaHistory` (Escalated), gửi thông báo cho cấp trên theo mục 4.2.
- Bỏ điều kiện B cũ ("người duyệt mất hiệu lực thì chuyển ApproverId"). Quy tắc tính động ở mục 4.2 đã tự xử lý trường hợp trưởng phòng nghỉ hoặc đổi vai trò.
- Leo thang chỉ một bậc. Yêu cầu của Tenant admin không leo thang được nữa, job bỏ qua.
- Yêu cầu của nhân viên ở phòng đang trống trưởng phòng vẫn được đặt cờ leo thang khi quá hạn, và Tenant admin được thông báo lại. Không nhảy lên System admin.
- Sau khi leo thang, nhắc nhở gửi cho cả cấp dưới lẫn cấp trên.

### 4.7 Bám theo thiết kế multi-provider folder tree

Mọi thay đổi quota trong luồng duyệt phải đi đúng mô hình ở `docs/superpowers/specs/2026-10-28-multi-provider-folder-tree-design.md` (gọi tắt là MPFT). Không được tự cộng tay vào các số tổng.

- **Chỉ đi qua `IQuotaAllocationService`.** Cấp cho tổ chức dùng `GrantAsync(Tenant, tenantId, bytes, storageProviderId)`. Cấp cho phòng ban hoặc User dùng `GrantAsync(Department|User, …)`, hàm này tự chia nhỏ theo thứ tự "cấp trước dùng trước" (MPFT 6.2). Các số tổng `Tenant.StorageQuotaBytes`, `Department.QuotaBytes`, `UserStorageQuota.QuotaBytes` được service đồng bộ, không ghi trực tiếp.
- **Kiểm tra dung lượng của tài khoản lưu trữ** dùng đúng công thức MPFT 7.4 (`ProviderCapacity.AvailableForGrant`). Công thức này đã có trong `GrantTenantAsync`.
- **Folder vật lý:**
  - Khi tổ chức nhận phần quota đầu tiên trên một tài khoản lưu trữ mới, hệ thống tạo ngay folder tổ chức `{Tenant.Code}` trên tài khoản đó (MPFT 6.1). Cách làm giống hệt `GrantTenantStorageQuotaCommandHandler`: gọi `IExternalFolderService.EnsureFolderAsync(provider, storage, StorageNode(Tenant, tenantId))` **sau khi commit**, theo kiểu best-effort (lỗi chỉ ghi log, không rollback quota).
  - Áp dụng cho cả hai luồng:
    - System admin duyệt yêu cầu của Tenant admin. Luồng này hiện **chưa** gọi bước tạo folder, đây là lỗ hổng cần vá.
    - System admin duyệt hộ Department admin mà phải bù quota cho tổ chức (mục 4.3).
  - Cấp quota cho phòng ban hoặc User **không** tạo folder vật lý. Folder `{T}-{D}`, `{T}-{D}-{UserId}`… chỉ được tạo khi cần lúc upload (MPFT 6.5).
- **Ý nghĩa yêu cầu của Department admin:** xin thêm quota cho **phòng ban** (`OwnerKind.Department`), lấy từ quota tổ chức. Sau khi được cấp, Department admin tự chia tiếp cho nhân viên, cho chính mình (Drive cá nhân) hoặc cho Kho chung phòng bằng các chức năng sẵn có (MPFT 6.2). Yêu cầu của Department admin **không** cộng thẳng vào Drive cá nhân của họ.
- **Quota tạm thời:** `QuotaGrant` vẫn lưu đúng target như hiện tại. Khi System admin bù quota cho tổ chức trong lúc duyệt hộ, phần bù cho tổ chức là **vĩnh viễn**. Chỉ phần cấp cho phòng ban mới theo `IsTemporary` của yêu cầu. Khi hết hạn, quota được trả về tổ chức, tổ chức vẫn giữ phần đã bù.

### 4.8 Thay người quản lý không làm đổi cây folder

Quota và folder vật lý gắn với **đơn vị**, không gắn với người quản lý:
- Phần quota: `OwnerKind.Tenant` + `TenantId`, `OwnerKind.Department` + `DepartmentId`.
- Folder: `ExternalFolder` theo `NodeKind.Tenant/Department` + Id đơn vị, tên `{Tenant.Code}` / `{T}-{D}`.

Vì vậy:
- **Tenant admin mới tiếp nhận tổ chức** (System admin tạo Tenant admin mới cho một tổ chức đã có, qua `CreateUserCommandHandler` với `TenantId`, và/hoặc khoá Tenant admin cũ): không tạo tổ chức mới, không tạo hay đổi `QuotaAllocation`, không tạo hay đổi folder vật lý. Tenant admin mới thấy ngay các yêu cầu đang chờ của Department admin trong tổ chức (mục 4.2). Luồng tạo Tenant admin cho tổ chức có sẵn hiện đã đúng như vậy. Builder thêm test để giữ nguyên hành vi này.
- **Department admin mới tiếp nhận phòng ban:** giữ nguyên luồng offboard và gán trưởng phòng hiện có (quota cá nhân của người cũ chuyển vào Kho chung, MPFT 7.5). Phần quota và folder của phòng ban không đổi. Trưởng phòng mới thấy ngay các yêu cầu đang chờ của nhân viên.
- Không thay đổi nào trong thiết kế này được đổi tên, di chuyển hay tạo lại folder vật lý của tổ chức hoặc phòng ban.

### 4.6 Người yêu cầu thay đổi khi request đang chờ → tự huỷ

Vì người duyệt và nguồn cấp đều tính động theo người yêu cầu, request đang chờ sẽ bị hiểu sai nếu người yêu cầu thay đổi. Ví dụ: nhân viên được bổ nhiệm làm trưởng phòng, request "tăng quota cá nhân" sẽ biến thành "tăng quota phòng ban, trừ từ quota tổ chức".

Quy tắc (do bạn chốt): khi người yêu cầu **đổi vai trò, chuyển phòng ban, hoặc bị khoá tài khoản** (`IsActive = false`), mọi request `Pending` của người đó được **tự động huỷ** (`Cancelled`, giải phóng `PendingUniquenessKey`). Hệ thống ghi `QuotaHistory` với ghi chú lý do huỷ và thông báo cho người yêu cầu. Người đó gửi lại nếu vẫn cần.

- Builder rà mọi handler làm thay đổi role, `DepartmentId` hoặc `IsActive` của User (tối thiểu: `AssignVacantDepartmentLead`, `OffboardDepartmentAdmin`, chuyển phòng ban, khoá/vô hiệu hoá tài khoản, đổi role) và gọi một hàm dùng chung để huỷ trong cùng transaction.
- Phòng hờ: danh sách chờ duyệt và thao tác duyệt bỏ qua (không hiển thị, không cho duyệt) request của người yêu cầu đang bị khoá.

## 5. Dữ liệu

- `QuotaRequest.ApproverId` **không còn dùng để phân quyền**. *Quyết định của mình:* giữ cột này để không phải migration phá vỡ. Ý nghĩa mới: người duyệt chính dự kiến lúc tạo request (Department admin hiện tại, hoặc Tenant admin nếu phòng trống, …), dùng cho lịch sử và hiển thị. Không còn gán theo `CreatedByUserId`. Nếu lúc tạo không tìm được người duyệt nào (ví dụ cả phòng ban lẫn tổ chức đều trống admin) → vẫn tạo request, `ApproverId` trỏ về một System admin bất kỳ đang hoạt động. Nếu không có System admin nào thì trả lỗi.
- Không thêm cột mới. `EscalatedForOverdue` đã có sẵn.
- Không cần migration dữ liệu: các request đang "lạc" sẽ hiện đúng chỗ nhờ quy tắc tính động.

## 6. Các điểm cần sửa (định hướng cho builder)

Backend:
1. **Dịch vụ dùng chung xác định người duyệt** (Application/Features/Quota/Services): một chỗ duy nhất cài đặt mục 4.2. Cung cấp được: (a) điều kiện lọc cho query danh sách chờ duyệt của người đang đăng nhập (dịch được sang SQL, không load toàn bộ request lên bộ nhớ), (b) kiểm tra "người X có được duyệt request R không", (c) danh sách người cần nhận thông báo cho R (cấp chính, hoặc cấp trên khi leo thang hoặc khi phòng trống).
2. `CreateQuotaRequestCommandHandler`: bỏ `CreatedByUserId`. Gán `ApproverId` theo mục 5. Thông báo tới mọi người duyệt hợp lệ. Chặn sớm với thông báo rõ ràng nếu Department admin hoặc Employee chưa gắn phòng ban (hiện `GrantSubAsync` sẽ ném lỗi muộn lúc duyệt).
3. `GetPendingQuotaRequestsForApproverQueryHandler`: lọc theo dịch vụ ở bước 1.
4. `DecideQuotaRequestCommandHandler` và `RejectQuotaRequestCommandHandler`: kiểm quyền theo dịch vụ ở bước 1. Kiểm "đủ quota" theo nguồn cấp ở mục 4.3 thay cho `ApproverRemainingQuotaCalculator` theo vai trò người duyệt. Builder có thể sửa calculator nhận requester/nguồn cấp, hoặc thay bằng hàm mới. `DecidedByUserId` vẫn ghi người thực sự bấm.
4b. Luồng System admin duyệt hộ Department admin khi tổ chức thiếu (mục 4.3): cho phép `StorageProviderId` trong lệnh duyệt khi người duyệt là System admin và người yêu cầu là Department admin. Bắt buộc có `StorageProviderId` khi phần còn lại của tổ chức không đủ. Trong cùng transaction, gọi `GrantAsync(Tenant, phần thiếu, provider)` rồi `GrantAsync(Department, mức duyệt)`. Ghi hai dòng `QuotaHistory`.
4c. Sau khi commit thành công, khi có cấp quota cho tổ chức trên một tài khoản lưu trữ (duyệt Tenant admin, hoặc bù ở bước 4b), gọi `EnsureFolderAsync` cho node Tenant theo kiểu best-effort, giống `GrantTenantStorageQuotaCommandHandler` (mục 4.7). Lời gọi này đặt **ngoài** lambda của execution strategy, cùng chỗ với notification.
5. `QuotaRequestEscalationWorker`: rút gọn theo mục 4.5.
5b. Hàm dùng chung tự huỷ request đang chờ (mục 4.6), gọi từ các handler thay đổi người dùng.
6. `QuotaRequestReminderWorker`: nhắc tới người duyệt hợp lệ hiện tại thay vì `ApproverId`.
7. Query/DTO cho màn hình duyệt cần thêm thông tin để FE hiển thị mục 4.4: phần còn lại của nguồn cấp, người yêu cầu thuộc phòng ban nào, request đã leo thang chưa, và người đang xem có phải trưởng phòng của nguồn cấp hay không (để quyết định hiện nút "Xin thêm từ cấp trên").

Frontend (`Cloud-DMS-FE`):
8. `PendingQuotaTable` / `DecideQuotaModal`: hiện bộ chọn tài khoản lưu trữ khi System admin duyệt yêu cầu của Department admin mà tổ chức thiếu (mục 4.3), ngoài trường hợp duyệt Tenant admin như hiện có. Hiển thị dòng "còn X, thiếu Y". Thêm nút "Xin thêm từ cấp trên" mở `RequestQuotaModal` với số điền sẵn, theo quy tắc mục 4.4. Gắn nhãn "Đã leo thang" cho request đã leo thang. Không hiển thị tên provider cho Department admin.
9. Tenant admin cần thấy được yêu cầu của **nhân viên** (khi phòng trống hoặc đã leo thang) trong `TenantQuotaView`, không chỉ yêu cầu của Department admin. Cột "Phòng ban" giúp phân biệt.

## 7. Kiểm thử bắt buộc

- Employee do Tenant admin (hoặc System admin) tạo, gửi yêu cầu → Department admin của phòng thấy và duyệt được. Đây chính là lỗi đang gặp.
- Department admin gửi yêu cầu → Tenant admin của tổ chức thấy và duyệt được.
- Đổi trưởng phòng khi đang có yêu cầu chờ → trưởng phòng mới thấy và duyệt được, trưởng phòng cũ (đã offboard) không còn thấy.
- Phòng trống trưởng phòng → Tenant admin thấy và duyệt được. Dung lượng bị trừ từ quota phòng ban, không phải từ quota tổ chức.
- Leo thang sau M ngày → cả cấp dưới và cấp trên đều duyệt được. Hai người duyệt đồng thời thì chỉ một thành công.
- Phân quyền: Department admin phòng khác, hoặc Tenant admin tổ chức khác, **không** thấy và không duyệt được (test bắt buộc).
- Thiếu quota → không duyệt vượt được. Duyệt một phần trong mức còn lại thì được.
- System admin duyệt hộ Department admin khi tổ chức thiếu: tổ chức được cấp phần thiếu từ tài khoản đã chọn và phòng ban được cấp đủ, trong cùng một transaction. Nếu tài khoản lưu trữ không đủ chỗ trống thì rollback toàn bộ.
- Bổ nhiệm nhân viên có request đang chờ làm trưởng phòng / chuyển phòng / khoá tài khoản → request bị huỷ, có lịch sử và thông báo.
- Duyệt Tenant admin trên một tài khoản lưu trữ mà tổ chức chưa có phần quota nào → có dòng `ExternalFolder` (NodeKind Tenant) cho tài khoản đó (mock `IStorageService` ghi lại lời gọi). Tạo folder lỗi thì quota vẫn được cấp.
- Bù quota khi duyệt hộ → phần quota mới của phòng ban có `ParentAllocationId` trỏ đúng phần của tổ chức trên tài khoản đã chọn (theo thứ tự "cấp trước dùng trước", phần cũ còn dư được dùng trước).
- Tạo Tenant admin mới cho tổ chức đã có → số dòng `QuotaAllocation` và `ExternalFolder` của tổ chức không đổi. Tenant admin mới thấy các yêu cầu đang chờ của Department admin.
- Các test cũ dựa trên `CreatedByUserId` (`QuotaApprovalTestSeed`, test leo thang, test reminder) được cập nhật theo quy tắc mới.

## 8. Quyết định của Claude (bạn kiểm tra khi đọc)

- Tính người duyệt động thay vì cập nhật `ApproverId` mỗi khi đổi trưởng phòng.
- Giữ cột `ApproverId` với ý nghĩa mới (người duyệt chính dự kiến), không xoá cột.
- Bỏ điều kiện leo thang B (người duyệt mất hiệu lực), vì quy tắc động đã bao phủ.
- Tenant admin trống thì yêu cầu của Department admin lên System admin (suy ra từ quy tắc "người cao hơn duyệt").
- Tenant admin duyệt hộ phòng trống mà phòng thiếu quota → dùng chức năng chia quota cho phòng ban sẵn có, không hiện nút xin thêm.
- System admin chọn tài khoản lưu trữ ngay lúc duyệt, hệ thống tự bù phần thiếu cho tổ chức rồi cấp cho phòng ban, trong một thao tác (mục 4.3). Bạn đã xác nhận.
- Phần bù cho tổ chức là vĩnh viễn, kể cả khi yêu cầu của Department admin là tạm thời (mục 4.7).
- Tạo folder tổ chức trên tài khoản mới theo kiểu best-effort sau commit, giống luồng cấp thêm sẵn có. Lỗi tạo folder không chặn việc cấp quota.
- Yêu cầu đang chờ của chính Tenant admin hoặc Department admin cũ vẫn bị tự huỷ khi họ bị khoá hoặc thay thế (mục 4.6). Người mới gửi lại nếu cần.
- Leo thang yêu cầu của phòng đang trống trưởng phòng: chỉ đặt cờ và thông báo lại Tenant admin, không nhảy lên System admin.
- Sau khi leo thang, nhắc nhở gửi cho cả hai cấp.
- Tài khoản chưa gắn phòng ban: request cũ do Tenant admin xử lý, request mới bị chặn.
