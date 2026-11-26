# Chia sẻ file cá nhân vào Kho chung

- **Ngày:** 2026-11-01
- **Phạm vi:** Backend `Cloud-DMS` và Frontend `Cloud-DMS-FE`
- **Liên quan:**
  - `2026-11-01-department-admin-handover-design.md` (**Spec 1**): quyền đọc Kho chung của nhân viên, khoá sửa `[Bàn giao]`, phân loại "đã chia sẻ" khi bàn giao TP.
  - `2026-11-01-tenant-admin-interim-and-department-report-design.md` (**Spec 2**): Tenant Admin tạm quản lý phòng khuyết.
- **Thứ tự làm:** sau Spec 1. Có thể làm song song với Spec 2.

Các điểm đánh dấu *(Quyết định của Claude)* là do Claude chọn trong lúc làm rõ yêu cầu. Chủ dự án chưa trực tiếp quyết các điểm đó.

## 1. Mục đích

File cá nhân của nhân viên chỉ người đó xem được. Khi muốn cả phòng dùng một file, nhân viên **chia sẻ file vào Kho chung** mà không phải tạo bản sao.

- File vẫn nằm vật lý trong thư mục cá nhân trên Google Drive/OneDrive và vẫn tính vào quota cá nhân.
- Trên hệ thống, file hiện ở **cả hai nơi**: "Tài liệu của tôi" của nhân viên, và Kho chung của phòng (kèm tên tác giả).

## 2. Hành vi

### 2.1 Chia sẻ vào Kho chung

- Trong "Tài liệu của tôi", chủ file chọn một **file** → `"Chia sẻ vào Kho chung"` → chọn thư mục đích trong Kho chung của phòng mình (cấp gốc hoặc một thư mục bất kỳ).
- Chỉ chia sẻ được **từng file**, không chia sẻ cả thư mục. *(Quyết định của Claude)*
- Một file chỉ hiện ở **một chỗ** trong Kho chung. File đã chia sẻ thì nút đổi thành `"Gỡ khỏi Kho chung"`. Muốn đổi chỗ thì gỡ ra rồi chia sẻ lại. *(Quyết định của Claude)*
- Người dùng được: nhân viên và Trưởng phòng, với file trong drive cá nhân **của chính mình**. *(Quyết định của Claude: TP cũng dùng được.)*
- Không chia sẻ được:
  - file đã vào thùng rác;
  - file nằm trong thư mục `[Bàn giao]` chưa xác nhận (Spec 1);
  - file của drive khác.

### 2.2 Hiển thị trong Kho chung

- File hiện tại thư mục đã chọn, cùng với file thật của Kho chung, kèm **tên tác giả** (họ tên chủ file) và một dấu nhỏ cho biết đây là file được chia sẻ từ kho cá nhân.
- **Ai xem được:** mọi người trong phòng (TP và nhân viên), cùng Tenant Admin khi đang tạm quản lý phòng khuyết (Spec 2). Tất cả chỉ được **xem và tải**.
- Nhân viên phòng khác, và Tenant Admin lúc bình thường, không thấy file này.
- Trong "Tài liệu của tôi" của chủ file, file vẫn ở chỗ cũ, kèm dấu "Đã chia sẻ vào Kho chung".

### 2.3 Sau khi chia sẻ

| Ai làm gì | Kết quả |
|---|---|
| Chủ file bấm **Gỡ khỏi Kho chung** | File biến mất khỏi Kho chung, vẫn còn trong "Tài liệu của tôi" |
| TP (hoặc Tenant Admin đang tạm quản lý) bấm **Gỡ khỏi Kho chung** | Như trên. **Không** xoá được file của chủ |
| Chủ file **xoá** file (vào thùng rác) | File biến mất khỏi Kho chung. Liên kết bị xoá hẳn: khôi phục từ thùng rác thì file **không** tự quay lại Kho chung *(Quyết định của Claude)* |
| Chủ file **đổi tên** file | Tên ở Kho chung đổi theo, vì là cùng một file |
| TP xoá thư mục Kho chung đang chứa file được chia sẻ | Chỉ gỡ liên kết, file của chủ không bị ảnh hưởng *(Quyết định của Claude)* |
| Chủ file chuyển sang phòng khác | File được chuyển thật vào đúng chỗ đang hiện ở Kho chung phòng cũ, giống khi nghỉ việc (xem 2.5) |

Muốn thay nội dung file thì: xoá file cũ → upload file mới vào "Tài liệu của tôi" → chia sẻ lại. Hệ thống chưa hỗ trợ sửa nội dung file.

### 2.4 Khi chủ file nghỉ việc

- **Nhân viên nghỉ việc** (`OffboardEmployeeCommandHandler`): file vẫn vào Kho chung như hiện tại. Riêng file đang chia sẻ vào Kho chung thì được chuyển **thật** vào đúng thư mục Kho chung nơi nó đang hiện, rồi xoá liên kết. Quota của file đó đi theo file sang Kho chung (dùng hàm chuyển quota theo file của Spec 1). *(Quyết định của Claude)*
- **TP nghỉ việc** (Spec 1): file TP cũ đã chia sẻ vào Kho chung bằng chức năng này cũng tính là **"đã chia sẻ"**. Khi bàn giao, file được chuyển thật vào đúng thư mục Kho chung nơi nó đang hiện (không vào `[Chia sẻ từ]`), rồi xoá liên kết. Quota đi theo file sang Kho chung. Spec 1 mục 6.1 đã được cập nhật theo điều này.

### 2.5 Đổi phòng cho nhân viên (luồng mới)

Hiện hệ thống chưa có chức năng đổi phòng riêng. Chỉ System Admin đổi được `DepartmentId` qua `AssignUserRolesCommandHandler`, và luồng đó không xử lý file hay quota. Spec này thêm luồng **đổi phòng** cho **Tenant Admin**.

Ví dụ nhân viên B chuyển từ phòng Kế toán sang phòng Kỹ thuật:

- **File của B ở phòng cũ được bàn giao như khi B nghỉ việc** (dùng lại logic của `OffboardEmployeeCommandHandler`):
  - file cá nhân vào Kho chung phòng **cũ**;
  - file B đã chia sẻ vào Kho chung được chuyển thật vào đúng chỗ đang hiện (2.4);
  - quota của B đi theo file về Kho chung phòng cũ;
  - tổng quota của phòng cũ không đổi.
- **Thư mục cá nhân của B trên Google Drive/OneDrive** (lúc này đã rỗng) được chuyển từ cây thư mục phòng cũ sang cây phòng mới, đổi tên theo quy tắc đặt tên của phòng mới:
  `TENANT-KETOAN/TENANT-KETOAN-<id B>` → `TENANT-KYTHUAT/TENANT-KYTHUAT-<id B>`.
  Nếu không chuyển được thì tạo thư mục mới ở phòng mới (provisioning), giữ thư mục cũ và ghi log. *(Quyết định của Claude)*
- **Sau khi chuyển:**
  - B thuộc phòng mới với "Tài liệu của tôi" trống và quota bằng 0. TP phòng mới (hoặc Tenant Admin nếu phòng mới đang khuyết) cấp quota cho B;
  - các yêu cầu quota đang chờ của B bị huỷ, dùng `IPendingQuotaRequestCanceller` với lý do `DepartmentChanged` như đang có;
  - các chia sẻ cá nhân tới và từ B được xử lý như khi nghỉ việc *(Quyết định của Claude)*.
- **Ai được đổi:** Tenant Admin, cho nhân viên thuộc tenant của mình, sang một phòng khác đang hoạt động trong cùng tenant.
- **Chỉ đổi phòng cho nhân viên (`Employee`).** Trưởng phòng muốn chuyển phòng thì phải offboard hoặc bổ nhiệm người khác trước. *(Quyết định của Claude)*
- Ghi `AuditLog` gồm phòng cũ, phòng mới, số file và byte đã bàn giao.
- Luồng đổi `DepartmentId` qua `AssignUserRolesCommandHandler` của System Admin: chuyển sang gọi cùng luồng này, để không còn đường đổi phòng nào bỏ qua bước bàn giao. *(Quyết định của Claude)*

## 3. Dữ liệu và phân quyền

- Thêm bảng liên kết (ví dụ `DepartmentSharedLinks`):
  - các cột: `Id`, `TenantId`, `DepartmentId`, `FileEntryId` (**duy nhất**), `TargetFolderId` (null = gốc Kho chung), `SharedByUserId`, `CreatedAt`;
  - file **không** đổi `DriveKind`, `DriveOwnerId`, `FolderId`, `QuotaAllocationId`.
- **Danh sách Kho chung** (`GetDriveChildren` với Kho chung, và `GetDepartmentFiles`): trả thêm các file có liên kết tới thư mục đang xem, với cờ `IsSharedLink = true` và `AuthorName`. Mọi file trong danh sách có thêm `AuthorName` *(Quyết định của Claude)*.
- **Đọc file** (`AccessPolicyEvaluator`, quyền `FileRead`, dùng cho tải, xem trước và đọc văn bản): thêm quan hệ "file có liên kết tới Kho chung của phòng D". Người được đọc là người thuộc phòng D (theo Spec 1), hoặc Tenant Admin cùng tenant khi D khuyết (theo Spec 2). Chỉ áp cho `FileRead`.
- **Các lệnh sửa** (đổi tên, di chuyển, xoá, chia sẻ cá nhân) vẫn chỉ cho chủ file theo quy tắc drive cá nhân hiện có. Thao tác trên Kho chung (đổi tên, di chuyển thư mục...) không tác động tới file liên kết, ngoài việc gỡ liên kết như bảng 2.3.
- Lệnh mới:
  - `ShareToDepartmentShared(fileId, targetFolderId?)`: kiểm chủ file, file chưa xoá, không nằm trong `[Bàn giao]` chưa xác nhận, thư mục đích thuộc Kho chung của phòng chủ file, file chưa có liên kết;
  - `UnshareFromDepartmentShared(fileId)`: kiểm chủ file, TP của phòng, hoặc Tenant Admin đang tạm quản lý.

  Ghi `AuditLog` cho cả hai lệnh.
- Xoá liên kết khi: file vào thùng rác hoặc bị xoá hẳn; thư mục đích (hoặc tổ tiên) trong Kho chung bị xoá; chủ file đổi phòng hoặc bị offboard (sau khi đã chuyển thật như 2.4 và 2.5).
- **Quota:** không đổi khi chia sẻ hoặc gỡ.

## 4. Ngoài phạm vi

- Chia sẻ cả thư mục vào Kho chung.
- Sửa nội dung file, hoặc upload phiên bản mới.
- Chia sẻ sang Kho chung của phòng khác.
- Thông báo cho người trong phòng khi có file mới được chia sẻ.

## 5. Không được xảy ra

- Nhân viên phòng khác hoặc Tenant Admin (lúc bình thường) xem hoặc tải được file liên kết.
- Người khác trong phòng sửa, đổi tên hay xoá được file của chủ qua Kho chung.
- TP gỡ liên kết mà làm mất file của chủ.
- File đã xoá mà vẫn còn hiện ở Kho chung.
- Quota Kho chung thay đổi khi chia sẻ hoặc gỡ.
- File liên kết bị bỏ sót khi chủ file nghỉ việc (nhân viên hoặc TP): file biến mất khỏi Kho chung hoặc mất quota.

## 6. Frontend

- Tenant Admin: trong danh sách nhân viên ở trang chi tiết phòng (Spec 2) có thao tác `"Đổi phòng"`. Hộp thoại chọn phòng đích, có cảnh báo `"Toàn bộ tệp của nhân viên sẽ được bàn giao vào Kho chung phòng hiện tại. Nhân viên sang phòng mới với kho trống và hạn mức 0."`, sau đó hiện kết quả (số tệp và dung lượng đã bàn giao).

- "Tài liệu của tôi":
  - menu của file thêm `"Chia sẻ vào Kho chung"` (mở hộp chọn thư mục Kho chung, dùng lại `MoveFolderModal` hoặc cây thư mục tương tự) và `"Gỡ khỏi Kho chung"`;
  - file đã chia sẻ có dấu `"Đã chia sẻ vào Kho chung"`.
- Kho chung (TP, nhân viên, Tenant Admin tạm quản lý):
  - file liên kết hiện tên tác giả và dấu chia sẻ;
  - TP và Tenant Admin tạm quản lý có nút `"Gỡ khỏi Kho chung"`;
  - nhân viên chỉ có xem trước và tải.

## 7. Kiểm chứng

- Chia sẻ thành công:
  - file hiện ở thư mục đã chọn trong Kho chung, có tên tác giả;
  - người cùng phòng tải được, phòng khác bị từ chối;
  - quota cá nhân và quota Kho chung không đổi.
- Các trường hợp bị từ chối: chia sẻ file đã có liên kết, file trong `[Bàn giao]` chưa xác nhận, file của người khác, thư mục đích của phòng khác.
- Gỡ bởi chủ file và bởi TP: file còn ở drive cá nhân. Nhân viên khác thì không gỡ được.
- Xoá file, xoá thư mục Kho chung, chủ file đổi phòng: liên kết biến mất. Khôi phục file từ thùng rác thì không tự chia sẻ lại.
- Nhân viên nghỉ việc và TP nghỉ việc: file liên kết được chuyển thật vào đúng thư mục Kho chung, quota đi theo file, tổng quota phòng không đổi.
- **Đổi phòng:**
  - file của nhân viên vào Kho chung phòng cũ như khi nghỉ việc;
  - thư mục cá nhân trên nhà cung cấp lưu trữ nằm dưới cây phòng mới, đúng tên mới;
  - nhân viên có drive trống và quota 0 ở phòng mới;
  - yêu cầu quota đang chờ bị huỷ;
  - Tenant Admin tenant khác bị từ chối;
  - đổi phòng cho TP bị từ chối;
  - System Admin đổi phòng qua gán vai trò cũng chạy đúng luồng này.

## 8. Để người làm quyết định

- Tên bảng, tên lệnh, route API.
- Cách gộp file liên kết vào truy vấn danh sách Kho chung.
- Chi tiết giao diện.
