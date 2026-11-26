# Tenant Admin: tạm quản lý phòng khuyết Trưởng phòng, báo cáo và trang chi tiết phòng ban

- **Ngày:** 2026-11-01
- **Phạm vi:** Backend `Cloud-DMS` và Frontend `Cloud-DMS-FE`
- **Liên quan:**
  - `2026-11-01-department-admin-handover-design.md` (**Spec 1**): bàn giao TP, `Department.VacantLeadUserId`, quyền đọc Kho chung của nhân viên.
  - `2026-10-30-quota-request-approver-routing-design.md` (**spec 10-30**): định nghĩa "phòng trống trưởng phòng", Tenant Admin duyệt hộ yêu cầu quota.
- **Thứ tự làm:** sau Spec 1.

Các điểm đánh dấu *(Quyết định của Claude)* là do Claude chọn trong lúc làm rõ yêu cầu. Chủ dự án chưa trực tiếp quyết các điểm đó.

## 1. Mục đích

Tenant Admin quản lý **tổ chức**, không quản lý **dữ liệu** của phòng ban. Lúc bình thường họ chỉ cần biết mỗi phòng dùng bao nhiêu, ai là trưởng phòng và phòng có những ai. Khi một phòng mất trưởng phòng, phải có người tạm điều hành để công việc không bị đứng. Người đó là Tenant Admin, và chỉ trong khoảng thời gian phòng còn khuyết.

## 2. Định nghĩa "phòng khuyết Trưởng phòng"

Dùng đúng quy tắc của spec 10-30 mục 4.2: phòng D **khuyết** khi không có user nào thoả cả ba điều kiện sau:
- `IsActive == true`;
- `DepartmentId == D`;
- vai trò cao nhất theo `QuotaAccountRoles.Resolve` là `DepartmentAdmin`.

Hệ quả:
- Từ lúc offboard TP cho tới khi TP mới **thăng chức xong** hoặc **kích hoạt tài khoản** từ lời mời, phòng là khuyết.
- Trạng thái được tính **tại thời điểm xử lý từng yêu cầu**, không lưu cờ riêng. Vì vậy khi TP mới nhận việc, Tenant Admin mất quyền tạm thời ngay ở thao tác kế tiếp, không cần đăng xuất.

Người làm tạo **một** hàm dùng chung (ví dụ `IDepartmentLeadershipService.IsVacantAsync(departmentId)`) và dùng lại ở mọi nơi bên dưới, cùng chỗ với logic tương ứng của spec 10-30 nếu đã có.

## 3. Lúc bình thường (phòng có Trưởng phòng)

### 3.1 Tenant Admin không được

- Đọc, tải, sửa, xoá, upload file ở bất kỳ drive nào (cá nhân, Kho chung). Giữ nguyên quy tắc hiện có của `DriveAccessService` và `AccessPolicyEvaluator`.
- Thấy **dung lượng của từng nhân viên** (quota, đã dùng, lịch sử cấp quota theo từng người) ở **bất kỳ** màn hình hay API nào.

Người làm rà mọi API mà Tenant Admin gọi được và trả về con số theo từng user. Tối thiểu gồm:
- `GET api/department/{id}/quota/users`;
- danh sách user cấp tenant (`TenantUsersView`, `GetUsersWithPagination` khi người gọi là TenantAdmin);
- lịch sử quota (`QuotaHistoryTable` / `GetQuotaHistory`);
- các DTO phòng ban có kèm danh sách user.

Với Tenant Admin, các API này phải bỏ trường dung lượng theo user, hoặc từ chối nếu cả API chỉ phục vụ con số đó. Con số **cấp phòng** (tổng quota, tổng đã dùng của phòng) thì vẫn trả về.

**Ngoại lệ: yêu cầu tăng quota đã leo thang** (spec 10-30). Khi phòng có TP nhưng yêu cầu của nhân viên đã leo thang lên Tenant Admin, Tenant Admin vẫn duyệt hoặc từ chối như hiện tại, nhưng **chỉ thấy số dung lượng xin thêm** (cùng người xin, lý do, thời điểm). **Không** thấy quota hiện tại, dung lượng đã dùng hay lịch sử quota của nhân viên đó. API danh sách chờ duyệt và chi tiết yêu cầu phải bỏ các trường này khi người gọi là Tenant Admin và phòng không khuyết. Phần kiểm tra "nguồn cấp còn đủ" ở cấp phòng vẫn chạy như cũ.

### 3.2 Tenant Admin được

- **Danh sách phòng ban** (`TenantDepartmentsView`, đã có):
  - mỗi phòng hiện **đã dùng / tổng quota của phòng**, có thanh phần trăm;
  - các thao tác như hiện tại: tạo phòng, cấp quota phòng, offboard TP, bổ nhiệm TP, tạo user cho phòng;
  - **tên phòng là link** sang trang chi tiết;
  - phòng khuyết có nhãn `"Khuyết Trưởng phòng"`.
- **Trang chi tiết phòng ban** (mới):
  - Tên, mã, mô tả phòng; đã dùng / tổng quota của phòng.
  - **Trưởng phòng:** họ tên, email, số điện thoại, trạng thái (đang hoạt động / chờ kích hoạt). Phòng khuyết thì hiện `"Chưa có Trưởng phòng"`.
  - **Danh sách nhân viên:** họ tên, email, số điện thoại, trạng thái. **Không** có dung lượng.

"Đã dùng" của phòng là tổng `UsedBytes` thật của cả phòng: TP + nhân viên + Kho chung. Người làm kiểm `Department.UsedBytes` có đang được cập nhật đúng không. Spec 2026-10-31 đã ghi nhận lỗi trường này không được cập nhật; nếu chưa sửa thì tính từ `QuotaAllocations`.

## 4. Khi phòng khuyết Trưởng phòng: tạm quản lý

Tenant Admin của **cùng tenant** có quyền như Trưởng phòng **với riêng phòng khuyết đó**:

| Việc | Quyền khi tạm quản lý |
|---|---|
| Kho chung của phòng | Đầy đủ như TP: xem, tải, upload, tạo thư mục, đổi tên, di chuyển, xoá, khôi phục, thùng rác |
| File cá nhân đang giữ lại của TP cũ (`Department.VacantLeadUserId`, Spec 1) | **Chỉ xem và tải**, không sửa, xoá, di chuyển hay chia sẻ |
| Nhân viên của phòng | Như TP: tạo nhân viên, xem danh sách, cho nghỉ việc, khoá/mở |
| Quota | **Thấy dung lượng từng nhân viên của riêng phòng đó**; cấp quota nhân viên và Kho chung |
| Yêu cầu tăng quota của nhân viên | Duyệt và từ chối (đã có theo spec 10-30) |
| Drive cá nhân của nhân viên | **Không** |

Yêu cầu kỹ thuật:
- Quyền tạm thời phải kiểm ở **backend**, không chỉ ẩn nút ở frontend:
  - `DriveAccessService` (`ResolveAsync`, `EnsureCanManageAsync`, và hàm đọc của Spec 1);
  - `AccessPolicyEvaluator`;
  - các handler quản lý nhân viên và cấp quota đang kiểm `role == "DepartmentAdmin"` và `DepartmentId`.

  Người làm chọn cách gộp (ví dụ một hàm "người gọi có quyền TP với phòng D không" trả `true` cho TP của D, hoặc cho Tenant Admin cùng tenant khi D khuyết). Tránh rải điều kiện ở từng handler.
- Tenant Admin không có `DepartmentId`. Mọi API dùng trong lúc tạm quản lý phải nhận `departmentId` tường minh, rồi kiểm phòng đó thuộc tenant của người gọi và đang khuyết.
- Xem file đang giữ lại của TP cũ: đọc drive cá nhân của `VacantLeadUserId`, chỉ cho phép khi phòng khuyết và người gọi là Tenant Admin cùng tenant. Mọi lệnh sửa trên drive đó bị từ chối.
- **Ghi `AuditLog`** cho mọi thao tác sửa trong lúc tạm quản lý. `Details` bắt đầu bằng `"[Tạm quản lý] "`. *(Quyết định của Claude)*
- Khi phòng hết khuyết, Tenant Admin mất ngay mọi quyền trên, kể cả xem dung lượng từng nhân viên.

## 5. Ngoài phạm vi

- Không đổi quy tắc định tuyến duyệt quota của spec 10-30.
- Không cho Tenant Admin xem drive cá nhân của nhân viên trong bất kỳ trường hợp nào.
- Không thêm báo cáo theo thời gian (biểu đồ dung lượng theo ngày, tháng).

## 6. Không được xảy ra

- Lúc bình thường, Tenant Admin thấy được file, hoặc dung lượng từng nhân viên, qua bất kỳ API nào (kể cả gọi thẳng API, bỏ qua frontend).
- Tenant Admin tạm quản lý phòng của **tenant khác**, hoặc phòng không khuyết.
- Sau khi TP mới nhận việc, Tenant Admin vẫn còn thao tác được với Kho chung hoặc nhân viên của phòng đó.
- Tenant Admin sửa hoặc xoá được file đang giữ lại của TP cũ.

## 7. Frontend

- `TenantDepartmentsView.tsx`: thanh đã dùng / tổng cho từng phòng, tên phòng là link, nhãn "Khuyết Trưởng phòng".
- Trang mới **Chi tiết phòng ban**: các mục ở 3.2.
- Khi phòng khuyết, trang chi tiết có thêm khu **"Đang tạm quản lý"** gồm các tab: Kho chung, Nhân viên & Quota, File của Trưởng phòng cũ (chỉ đọc), Yêu cầu quota. Người làm dùng lại `DriveView`, `StaffManagementView`, `DepartmentQuotaView` và các màn hình duyệt yêu cầu hiện có, truyền `departmentId` tường minh. *(Quyết định của Claude: đặt trong trang chi tiết, không tách khu riêng)*
- Màn hình người dùng và lịch sử quota của Tenant Admin: bỏ mọi cột dung lượng theo từng người.

## 8. Kiểm chứng

- **Phòng có TP:** Tenant Admin gọi các API ở 3.1 thì không nhận được dung lượng từng người, và bị từ chối khi đọc file.
- **Yêu cầu leo thang:** Tenant Admin duyệt được yêu cầu của nhân viên đã leo thang. Response chỉ có số dung lượng xin thêm, không có quota hay dung lượng đã dùng của nhân viên.
- **Phòng khuyết:**
  - Tenant Admin làm được từng việc ở bảng mục 4;
  - sửa file đang giữ lại của TP cũ thì bị từ chối;
  - Tenant Admin của tenant khác bị từ chối.
- **Hết khuyết:**
  - thăng chức xong (hoặc người được mời kích hoạt xong), Tenant Admin bị từ chối ngay ở các việc trên;
  - trong lúc người được mời **chưa** kích hoạt, Tenant Admin vẫn có quyền.
- `AuditLog` có tiền tố `[Tạm quản lý]`.
- Trang chi tiết hiện đúng thông tin TP và nhân viên, không có cột dung lượng.

## 9. Để người làm quyết định

- Cách gộp kiểm tra "quyền TP với phòng D".
- Tên route và DTO của trang chi tiết.
- Cách trình bày giao diện.
