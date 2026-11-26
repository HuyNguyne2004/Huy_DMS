# SPEC: Offboard Department Employee & Data Transfer (Vô hiệu hóa Nhân viên & Bàn giao Dữ liệu Phòng ban)

- **Feature Slug:** `offboard-employee`
- **Module:** `UserLifecycle`
- **Version:** `1.2.0`
- **Status:** `PENDING HUMAN REVIEW`
- **Spec Depth:** `DETAILED`
- **Methodology Profile:**
  - Depth: `DETAILED`
  - Rationale: Nghiệp vụ vô hiệu hóa tài khoản nhân viên phòng ban (`Employee`), thu hồi quyền truy cập tức thì (Zero-Day Access Revocation), bàn giao toàn bộ tài sản số (Files & Folders) về Kho chung phòng ban (`DriveKind.DepartmentShared`, `DriveOwnerId = DepartmentId`) trong Thư mục Bàn giao cô lập `[Bàn giao] {Tên nhân sự} - {yyyy-MM-dd}` dưới dạng Bản chụp Chỉ đọc (Read-Only Snapshot Policy), thu hồi 100% Quota cá nhân về Quỹ phòng ban, ngăn chặn triệt để nguy cơ tải rác làm tràn Quota phòng ban, dọn dẹp các phiên tải dở dang và đảm bảo an toàn phân vùng Multi-Tenant / Multi-Department.
  - Risk Posture: `HIGH` (Bảo mật tài khoản, quyền truy cập tài liệu mật, toàn vẹn Quota phòng ban, chống lạm dụng kho chung và chống rò rỉ dữ liệu chéo phòng ban).
  - Review Route: `Architecture & Security Review Mandatory`

---

## 1. Context & Goal

Khi một Nhân viên (`Employee`) trong phòng ban nghỉ việc hoặc chuyển công tác:
1. **Ngắt quyền truy cập tức thì (Zero-Day Access Revocation):**
   - Khóa tài khoản (`IsActive = false`), tăng phiên cấp quyền (`AuthorizationVersion`) để vô hiệu hóa ngay lập tức mọi JWT Access Token đang lưu hành (độ trễ 0 giây), thu hồi toàn bộ Refresh Tokens và hủy các mã xác nhận email chưa dùng.
   - **Người cũ mất trắng toàn bộ quyền truy cập:** Không thể đăng nhập, không thể xem hay tải file, và tuyệt đối không còn bất kỳ quyền thao tác nào trên hệ thống.
2. **Bàn giao toàn bộ tài sản số về Kho chung phòng ban (Department Shared Drive Handover):**
   - Tài liệu công việc của nhân viên là tài sản của phòng ban. Toàn bộ tài sản số (Files & Folders) của người nghỉ việc được chuyển giao quyền quản lý về **Kho chung của phòng ban (`DriveKind.DepartmentShared`, `DriveOwnerId = DepartmentId`)** thông qua `IDataHandoverEngine.TransferUserAssetsAsync`.
   - Dữ liệu bàn giao được gom gọn gàng vào Thư mục Bàn giao cô lập: `[Bàn giao] {Tên nhân sự} - {yyyy-MM-dd}` đặt tại cấp cao nhất của Kho chung phòng ban (`ParentFolderId = null`).
   - Cây thư mục con và tệp tin bên dưới được giữ nguyên cấu trúc phân cấp ban đầu, tuyệt đối không bị làm phẳng (No Tree Flattening).
3. **Chính sách Bản chụp Chỉ đọc (Read-Only Snapshot Policy) — Chống Lạm dụng Dung lượng:**
   - **Bản chất nghiệp vụ:** Thư mục Bàn giao là bản chụp lịch sử công việc (Snapshot) của người nghỉ việc tại thời điểm rời đi.
   - **Quyền hạn của Người tiếp nhận:** Người tiếp quản (Đồng nghiệp trong cùng phòng hoặc Nhân sự mới) chỉ được cấp quyền **Xem, Đọc nội dung, Tra cứu metadata và Tải về (View / Read / Download)** trên Thư mục Bàn giao.
   - **Chặn triệt để hành vi Ghi/Tải lên (Write/Upload Restrictions):** Người tiếp nhận **tuyệt đối KHÔNG ĐƯỢC tải tệp mới lên (Upload)**, không thể sửa nội dung tệp trực tiếp, không thể tạo thư mục con mới và không thể xóa tệp trong Thư mục Bàn giao. Cơ chế này loại bỏ hoàn toàn (100%) nguy cơ nhân viên lợi dụng Kho chung để đẩy file rác, phim ảnh hay dữ liệu cá nhân nặng làm tràn Quota của phòng ban.
   - **Quy trình tiếp tục phát triển công việc (Work Continuity via Copying):** Khi người tiếp quản cần tiếp tục chỉnh sửa, cập nhật báo cáo hoặc hợp đồng dang dở của người cũ, họ sử dụng thao tác **Sao chép (Copy)** tệp tin đó sang Kho cá nhân (`DriveKind.Personal`) của mình hoặc thư mục dự án riêng có thẩm quyền. Lúc này, dung lượng của tệp sao chép mới phát sinh sẽ được tính vào Quota cá nhân của chính người tiếp nhận theo đúng quy định.
4. **Phân quyền Tiếp quản Công việc mà Không Làm Xáo Trộn Kho Cá nhân:**
   - **Kịch bản 1 (Bàn giao cho Đồng nghiệp trong cùng phòng ban):** Chỉ định một nhân viên khác trong cùng phòng ban (`TargetUser.DepartmentId == Employee.DepartmentId`) tiếp quản công việc đang chạy. Người nhận **giữ nguyên vai trò `Employee` (không thăng chức)**. Đồng nghiệp này được cấp quyền Truy cập Chỉ đọc (Viewer/Read-only) trên Thư mục Bàn giao tại Kho chung phòng ban. Kho riêng cá nhân (`DriveKind.Personal`) của đồng nghiệp hoàn toàn không bị xáo trộn.
   - **Kịch bản 2 (Bàn giao cho Trưởng phòng - DepartmentAdmin Custody):** Khi chưa phân công được nhân sự cụ thể, dữ liệu được gom về Kho chung phòng ban dưới sự quản lý trực tiếp của Trưởng phòng (`DepartmentAdmin`) để lưu trữ tập trung tài liệu chuyên môn. Kho cá nhân của Trưởng phòng hoàn toàn sạch sẽ, không bị lẫn lộn dữ liệu của nhân viên cũ.
   - **Kịch bản 3 (Mời Nhân sự Mới qua Email & Kế thừa Dữ liệu - Gmail Invitation):** Nhập Email của nhân viên mới tuyển dụng từ bên ngoài (`NewEmployeeEmail`); hệ thống khởi tạo tài khoản mới với vai trò `Employee`, sinh mã kích hoạt (48 giờ) và gửi Gmail mời nhận việc, đồng thời phân công nhân sự mới quyền truy cập chỉ đọc vào Thư mục Bàn giao tại Kho chung phòng ban.
5. **Cơ chế Kế thừa & Tái bàn giao Linh hoạt Sau này (Flexible Re-handover):**
   - Vì toàn bộ tài liệu nằm an toàn, tập trung tại Thư mục Bàn giao trong Kho chung phòng ban, khi nào phòng ban tuyển dụng được nhân sự mới gia nhập sau này hoặc khi cần phân công lại dự án, Trưởng phòng (`DepartmentAdmin`) có toàn quyền tiếp tục bàn giao / phân phối / chuyển giao thư mục này cho nhân viên mới đó hoặc cho đồng nghiệp khác mà không gặp bất kỳ rào cản kỹ thuật hay xung đột phân vùng nào.
6. **Thu hồi Quota Cá nhân về Quỹ Phòng ban (Zero Quota Leakage):**
   - Vì tài sản được chuyển về Kho chung phòng ban (tính vào dung lượng chung của Phòng ban), toàn bộ hạn mức Quota cá nhân ban đầu của nhân viên nghỉ việc (`oldUserQuota.QuotaBytes`) được **thu hồi hoàn trả 100% về Quỹ chung của phòng ban (`Department.StorageQuotaBytes`)** qua `QuotaAllocationService.TransferOwnerAsync(..., sourceUserId, null, ...)`.
   - Quota cá nhân (`UserStorageQuota`) của người nhận (Đồng nghiệp hay Trưởng phòng) được giữ nguyên 100%, không bị cộng dồn hay thâm hụt dung lượng lưu trữ riêng.
7. **Dọn dẹp phiên tải dở dang (In-flight Upload Cleanup):** Tự động hủy (`Abort`) toàn bộ `FileUploadSession` đang pending của người nghỉ việc và giải phóng `QuotaReservation` tương ứng về 0 qua `IDataHandoverEngine.RevokeUserAccessAsync`.
8. **Thẩm quyền thực hiện:** Quản trị viên Tổ chức (`TenantAdmin`) lẫn Trưởng phòng ban trực tiếp (`DepartmentAdmin`).

---

## 2. Actors & Permissions Matrix

- **Actors có thẩm quyền thực hiện:**
  - `DepartmentAdmin`: Trưởng phòng trực tiếp của nhân viên nghỉ việc (`Caller.DepartmentId == Employee.DepartmentId`).
  - `TenantAdmin`: Quản trị viên Tổ chức (`Caller.TenantId == Employee.TenantId`).
- **Target User (Người tiếp nhận bàn giao / Phụ trách công việc):**
  - Đồng nghiệp trong cùng phòng ban (`Role = Employee`, có `DepartmentId == Employee.DepartmentId`).
  - Trưởng phòng (`Role = DepartmentAdmin`, thuộc cùng `DepartmentId`).
  - Nhân viên mới từ bên ngoài (`NewEmployeeEmail`), được mời qua Gmail.
- **Offboarded User (Người nghỉ việc):** Nhân viên (`Employee`) đang hoạt động (`IsActive = true`) trong phòng ban.

### Ma trận Quyền Hạn Sau Khi Hoàn tất Offboard (Chính sách Phương án A)

| Đối tượng | Đăng nhập hệ thống | Kho cá nhân của mình (`Personal Drive`) | Thư mục bàn giao `[Bàn giao]...` tại Kho chung | Hành vi Ghi / Tải lên mới vào Thư mục Bàn giao | Quyền tái bàn giao sau này |
| :--- | :---: | :---: | :---: | :---: | :---: |
| **Nhân viên CŨ (Nghỉ việc)** | ❌ **BỊ CHẶN 100%** | ❌ Bị thu hồi / Quota = 0 | ❌ **KHÔNG CÓ QUYỀN** | ❌ Bị chặn | ❌ Không |
| **Nhân viên ĐƯỢC CHỈ ĐỊNH** |  Bình thường |  Nguyên vẹn (không xáo trộn) | 👁️ **Chỉ đọc (Xem & Tải về)** | ❌ **BỊ CHẶN (403 Forbidden)**<br/>*(Phải copy sang kho cá nhân)* | ❌ Không |
| **Trưởng phòng (Lead)** |  Bình thường |  Nguyên vẹn (không bị ô nhiễm) |  **Toàn quyền Quản trị & Giám sát** |  Quản trị theo quyền Lead |  **Có (Tái bàn giao cho người khác)** |
| **Đồng nghiệp khác trong phòng** |  Bình thường |  Nguyên vẹn | 👁️ Theo phân quyền chia sẻ (nếu có) | ❌ Bị chặn | ❌ Không |

---

## 3. Functional Requirements (EARS)

### Nhóm 1: Xác thực & Khóa quyền truy cập tức thì (Zero-Day Revocation)
- **EARS-01 (Event-driven):** `WHEN` Quản trị viên (`TenantAdmin` hoặc `DepartmentAdmin` trực tiếp) gửi yêu cầu `OffboardEmployeeCommand` hợp lệ, hệ thống `SHALL` lập tức cập nhật trạng thái của nhân viên nghỉ việc sang `IsActive = false` và tăng giá trị `AuthorizationVersion` lên 1 đơn vị.
- **EARS-02 (Ubiquitous):** Hệ thống `SHALL` từ chối ngay lập tức mọi yêu cầu API mang JWT Access Token có `auth_ver` nhỏ hơn `User.AuthorizationVersion` của tài khoản nhân viên nghỉ việc (độ trễ từ chối 0 giây).
- **EARS-03 (Event-driven):** `WHEN` tài khoản bị vô hiệu hóa, hệ thống `SHALL` thu hồi toàn bộ `RefreshToken` và hủy bỏ các `EmailVerificationToken` chưa sử dụng của tài khoản đó.
- **EARS-04 (Event-driven / Cleanup):** `WHEN` vô hiệu hóa tài khoản, hệ thống `SHALL` tự động chuyển trạng thái toàn bộ các phiên tải lên (`FileUploadSession`) đang ở trạng thái `Pending` hoặc `InProgress` của người đó sang `Failed/Aborted`, đồng thời giải phóng `QuotaReservation` tương ứng về 0 (thực thi qua `IDataHandoverEngine.RevokeUserAccessAsync`).

### Nhóm 2: Bàn giao Tệp tin & Thư mục về Kho chung Phòng ban (Data Transfer)
- **EARS-05 (Event-driven):** `WHEN` thực thi bàn giao dữ liệu, hệ thống `SHALL` tự động tạo một Thư mục Bàn giao cô lập trong Kho chung của phòng ban (`DriveKind.DepartmentShared`, `DriveOwnerId = DepartmentId`, `DepartmentId = dept.Id`, `ParentFolderId = null`) với tên định dạng `[Bàn giao] {OffboardedUser.FullName} - {yyyy-MM-dd}` dưới dạng Bản chụp Chỉ đọc (Read-only Snapshot).
- **EARS-06 (Event-driven):** `WHEN` chuyển giao dữ liệu, hệ thống `SHALL` thông qua `IDataHandoverEngine.TransferUserAssetsAsync` để cập nhật `DriveKind = DepartmentShared` và `DriveOwnerId = DepartmentId` cho toàn bộ các `Folder` và `FileEntry` thuộc sở hữu của người nghỉ việc, đồng thời chuyển các thư mục cấp cao nhất và các tệp tin rời rạc (loose files) làm con của Thư mục Bàn giao vừa tạo. Cây thư mục phân cấp bên dưới giữ nguyên cấu trúc phân cấp, tuyệt đối không bị làm phẳng.
- **EARS-07 (State-driven):** `WHILE` chuyển giao dữ liệu, hệ thống `SHALL` bảo lưu toàn bộ các liên kết chia sẻ nội bộ (`FileShare`) của các file bàn giao (outgoing shares) để các thành viên khác trong phòng ban tiếp tục truy cập làm việc bình thường.
- **EARS-08 (Event-driven):** `WHEN` hoàn tất chuyển giao, hệ thống `SHALL` thu hồi toàn bộ quyền truy cập của người nghỉ việc đối với các tệp tin được người khác chia sẻ cho họ (incoming shares).
- **EARS-09 (Optional / Re-handover Capability):** `WHERE` thư mục `[Bàn giao] {OffboardedUser.FullName} - {yyyy-MM-dd}` đã nằm trong Kho chung phòng ban, Trưởng phòng `DepartmentAdmin` `SHALL` có thẩm quyền phân công, di chuyển hoặc tái bàn giao lại thư mục này cho nhân viên mới tuyển dụng sau này hoặc cho đồng nghiệp khác trong phòng ban khi phát sinh nhu cầu tiếp quản.

### Nhóm 3: Điều phối Quota & Bảo toàn Vai trò (Quota & Role Integrity)
- **EARS-10 (Event-driven / Thu hồi Quota người cũ về Quỹ Phòng ban):** `WHEN` vô hiệu hóa nhân viên, hệ thống `SHALL` thu hồi 100% hạn mức Quota cá nhân (`oldUserQuota.QuotaBytes`) và hoàn trả về Quỹ chung của phòng ban (`Department.StorageQuotaBytes`) qua `QuotaAllocationService.TransferOwnerAsync`, đồng thời đặt `QuotaBytes = 0` và `UsedBytes = 0` cho tài khoản người cũ.
- **EARS-11 (State-driven / Bảo toàn Quota Kho cá nhân Người nhận):** `WHEN` bàn giao dữ liệu vào Kho chung phòng ban, hệ thống `SHALL` tính dung lượng tài sản chuyển giao vào Kho chung phòng ban, giữ nguyên Quota cá nhân (`UserStorageQuota`) của người tiếp nhận (đồng nghiệp hoặc Trưởng phòng), tuyệt đối không làm cộng dồn hay thâm hụt dung lượng lưu trữ riêng của họ.
- **EARS-12 (Event-driven / Kịch bản 1: Bàn giao cho Đồng nghiệp):** `WHEN` bàn giao dữ liệu cho đồng nghiệp trong cùng phòng ban (`TargetUser`), hệ thống `SHALL` giữ nguyên vai trò `Employee` của `TargetUser` (tuyệt đối không thăng chức lên `DepartmentAdmin`), và cấp quyền Chỉ đọc (`Viewer/Read-only`) trên Thư mục Bàn giao trong Kho chung phòng ban để người nhận tra cứu và sao chép phục vụ công việc.
- **EARS-13 (Optional / Kịch bản 2: Bàn giao cho Trưởng phòng Custody):** `WHERE` `TargetUser` là Trưởng phòng (`DepartmentAdmin`), hệ thống `SHALL` gom dữ liệu về Kho chung phòng ban dưới sự quản lý trực tiếp của Trưởng phòng để làm tài liệu chuyên môn chung của phòng ban khi chưa phân công được người nhận cụ thể; kho riêng của Trưởng phòng hoàn toàn sạch sẽ.
- **EARS-14 (Optional / Kịch bản 3: Mời nhân viên mới qua Email):** `WHERE` Caller cung cấp `NewEmployeeEmail`, hệ thống `SHALL` khởi tạo tài khoản `User` mới (`Email = NewEmployeeEmail`, `IsActive = false`, `EmailConfirmed = false`, vai trò `Employee`, `DepartmentId = department.Id`), cấp Quota ban đầu từ Quỹ phòng ban cho nhân sự mới theo chính sách phòng ban, tạo mã kích hoạt 48 giờ và gửi Gmail mời nhận việc kèm thông báo cấp quyền chỉ đọc trên tài liệu công việc trong Kho chung phòng ban.
- **EARS-15 (Event-driven / Audit Trail):** `WHEN` quy trình hoàn tất thành công, hệ thống `SHALL` ghi bản ghi `AuditLog` loại `OFFBOARD_EMPLOYEE` chứa chi tiết: `OffboardedUserId`, `TargetUserId`, `HandoverScenario`, số file, tổng số byte chuyển giao, và ID của Thư mục Bàn giao.

### Nhóm 4: Xử lý Điều kiện Ngoại lệ (Unwanted Behaviors)
- **EARS-16 (Unwanted / Cross-Tenant IDOR):** `IF` `TenantId` trong request không khớp với `TenantId` từ JWT Token của caller, hoặc nhân viên nghỉ việc không thuộc cùng `TenantId`, `THEN` hệ thống `SHALL` từ chối với lỗi `403 Forbidden` (`"Không có quyền thao tác trên tổ chức khác."`).
- **EARS-17 (Unwanted / Cross-Department Unauthorized):** `IF` Caller là `DepartmentAdmin` nhưng `EmployeeId` không thuộc phòng ban do Caller quản lý, `THEN` hệ thống `SHALL` từ chối với lỗi `403 Forbidden` (`"Trưởng phòng chỉ có quyền vô hiệu hóa nhân viên thuộc phòng ban của mình."`).
- **EARS-18 (Unwanted / Offboard Non-Employee):** `IF` người bị vô hiệu hóa có vai trò là `DepartmentAdmin` hoặc `TenantAdmin`, `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Tài khoản chỉ định không phải là Nhân viên (Employee). Vui lòng sử dụng chức năng bàn giao Trưởng phòng tương ứng."`).
- **EARS-19 (Unwanted / Target Not In Same Department):** `IF` `TargetUser` được chỉ định là `Employee` nhưng không thuộc cùng `DepartmentId` với nhân viên nghỉ việc, `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Đồng nghiệp tiếp nhận bàn giao phải thuộc cùng phòng ban với người nghỉ việc."`).
- **EARS-20 (Unwanted / Self Handover):** `IF` `EmployeeId == TargetUserId`, `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Không thể tự bàn giao dữ liệu cho chính người đang nghỉ việc."`).
- **EARS-21 (Unwanted / Target Inactive):** `IF` `TargetUser` được chỉ định không tồn tại hoặc đang bị vô hiệu hóa (`IsActive = false`), `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Người tiếp nhận bàn giao không tồn tại hoặc đang bị vô hiệu hóa."`).
- **EARS-22 (Unwanted / Dual Or Missing Target):** `IF` request không cung cấp `TargetUserId` lẫn `NewEmployeeEmail`, hoặc cung cấp đồng thời cả hai, `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Vui lòng chọn duy nhất một hình thức: Chỉ định người tiếp nhận có sẵn hoặc Mời nhân viên mới qua Email."`).
- **EARS-23 (Unwanted / New Employee Email Conflict):** `IF` `NewEmployeeEmail` đã tồn tại trong hệ thống và đang hoạt động (`IsActive = true`), `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Email '{NewEmployeeEmail}' đã tồn tại trong hệ thống. Vui lòng chọn người dùng có sẵn hoặc sử dụng email khác."`).
- **EARS-24 (Unwanted / Write Attempt in Read-Only Handover Folder):** `IF` Người tiếp nhận hoặc bất kỳ nhân sự nào không phải cấp quản lý (`DepartmentAdmin`/`TenantAdmin`) gửi yêu cầu tải tệp tin lên (`UploadFileCommand`), tạo thư mục con mới, chỉnh sửa hoặc xóa tệp tin bên trong Thư mục Bàn giao `[Bàn giao]...`, `THEN` hệ thống `SHALL` từ chối với mã lỗi `403 Forbidden` (`"Thư mục bàn giao là bản chụp chỉ đọc (Read-only Snapshot). Vui lòng sao chép tệp tin sang kho của bạn để tiếp tục chỉnh sửa."`).

---

## 4. Non-Functional Requirements (NFR)

- **NFR-SEC-01 (Zero-Day Revocation):** Độ trễ từ chối JWT Access Token cũ phải bằng 0 giây (Middleware xác thực kiểm tra tức thì `claim.auth_ver == user.AuthorizationVersion`).
- **NFR-DATA-01 (Zero Quota Leakage):** Bảo đảm toàn vẹn dung lượng lưu trữ: `Tổng Quota Phòng ban = Tổng Đã Dùng + Tổng Khả Dụng`; sai số bằng đúng 0 byte.
- **NFR-PERF-01 (Thời gian phản hồi):** Quá trình khóa tài khoản và bàn giao đồng bộ cho tập dữ liệu thông thường (<= 500 files) phải hoàn tất trong vòng <= 2000ms.
- **NFR-TX-01 (Tính nguyên tử Atomic):** Thao tác khóa tài khoản, thu hồi token, dọn sessions, tạo thư mục bàn giao trong Kho chung phòng ban, đổi `DriveKind/DriveOwnerId` của Files/Folders và hoàn trả Quota phải được đóng gói trong một Database Transaction duy nhất (`IsolationLevel.ReadCommitted`). Nếu bất kỳ bước nào thất bại, toàn bộ giao dịch phải được rollback 100%. Gửi Gmail được thực hiện sau khi commit transaction thành công.

---

## 5. Data Model & Error Contract

### Handover Scenario Enum
```csharp
namespace CleanArchCqrs.Application.Features.UserLifecycle.Commands.OffboardEmployee;

public enum EmployeeHandoverScenario
{
    DesignatedColleague = 1,     // Bàn giao cho đồng nghiệp trong cùng phòng ban (Read-only access)
    DepartmentAdminCustody = 2,  // Bàn giao cho Trưởng phòng gom về kho chung chuyên môn
    InviteNewEmployee = 3        // Mời nhân sự mới qua Gmail và cấp quyền tiếp nhận (Read-only access)
}
```

### Command (Application Layer)
```csharp
namespace CleanArchCqrs.Application.Features.UserLifecycle.Commands.OffboardEmployee;

public record OffboardEmployeeCommand(
    Guid TenantId,
    Guid EmployeeId,
    Guid? TargetUserId = null,
    string? NewEmployeeEmail = null,
    string? NewEmployeeFirstName = null,
    string? NewEmployeeLastName = null,
    string? NewEmployeePhoneNumber = null,
    string? HandoverReason = null
) : IRequest<Result<OffboardEmployeeResultDto>>;
```

### Request Payload (API Layer)
```csharp
public record OffboardEmployeeRequest(
    Guid EmployeeId,
    Guid? TargetUserId = null,
    string? NewEmployeeEmail = null,
    string? NewEmployeeFirstName = null,
    string? NewEmployeeLastName = null,
    string? NewEmployeePhoneNumber = null,
    string? HandoverReason = null
);
```

### Response DTO
```csharp
public record OffboardEmployeeResultDto(
    Guid OffboardedUserId,
    Guid TargetUserId,
    string TargetUserName,
    EmployeeHandoverScenario Scenario,
    Guid HandoverFolderId,
    string HandoverFolderName,
    int TransferredFilesCount,
    long TransferredBytes,
    int TransferredFoldersCount,
    int AbortedUploadSessionsCount,
    long ReclaimedQuotaBytes,
    DateTime OffboardedAt
);
```

### HTTP Endpoints & Authorization
- **URL 1 (Dành cho TenantAdmin):** `POST /api/tenant/{tenantId}/employees/offboard`
  - Policy: `tenant.admin` hoặc `user.manage`
- **URL 2 (Dành cho DepartmentAdmin):** `POST /api/department/employees/offboard`
  - Policy: `department.manage` hoặc `department.admin`
- **Status Codes:**
  - `200 OK`: Vô hiệu hóa và bàn giao thành công vào Kho chung phòng ban (Chế độ Chỉ đọc).
  - `400 Bad Request`: Vi phạm ràng buộc dữ liệu hoặc logic nghiệp vụ (sai phòng ban, tự bàn giao, email trùng...).
  - `401 Unauthorized`: Chưa đăng nhập hoặc token không hợp lệ.
  - `403 Forbidden`: IDOR / Truy cập trái phép tổ chức/phòng ban khác / Cố tình ghi vào Thư mục Bàn giao Chỉ đọc.
  - `500 Internal Server Error`: Lỗi hạ tầng hoặc giao dịch CSDL thất bại.

---

## 6. Acceptance Criteria (BDD Gherkin Scenarios)

### Kịch bản 1: Bàn giao dữ liệu nhân viên nghỉ việc cho đồng nghiệp trong cùng phòng ban (Read-Only)
```gherkin
Scenario: DepartmentAdmin bàn giao dữ liệu nhân viên nghỉ việc cho đồng nghiệp trong cùng phòng ban
  Given Trưởng phòng "lead_it@acme.com" quản lý phòng "Kỹ Thuật"
  And Nhân viên "dev_a@acme.com" thuộc phòng "Kỹ Thuật" xin nghỉ việc (có 10 files, dung lượng 2GB, Quota 10GB)
  And Đồng nghiệp "dev_b@acme.com" đang hoạt động trong phòng "Kỹ Thuật" (Quota cá nhân 10GB, đã dùng 3GB)
  When "lead_it@acme.com" gửi yêu cầu Offboard cho "dev_a@acme.com" với TargetUser là "dev_b@acme.com"
  Then tài khoản "dev_a@acme.com" bị vô hiệu hóa (IsActive = false)
  And AuthorizationVersion của "dev_a@acme.com" tăng lên 1 đơn vị
  And toàn bộ RefreshToken của "dev_a@acme.com" bị thu hồi
  And hệ thống tạo thư mục "[Bàn giao] Dev A - {Hôm nay}" trong Kho chung của phòng "Kỹ Thuật" (DriveKind = DepartmentShared)
  And toàn bộ 10 files và các thư mục của "dev_a@acme.com" được chuyển quyền quản lý sang Kho chung phòng ban
  And vai trò của "dev_b@acme.com" VẪN GIỮ NGUYÊN là "Employee" (tuyệt đối không thăng chức lên DepartmentAdmin)
  And "dev_b@acme.com" được cấp quyền Chỉ đọc (Viewer/Read-only) trên thư mục bàn giao này
  And Quota cá nhân của "dev_b@acme.com" KHÔNG BỊ XÁO TRỘN (vẫn giữ nguyên 10GB Quota và 3GB UsedBytes)
  And 10GB Quota ban đầu của "dev_a@acme.com" được thu hồi hoàn trả 100% về Quỹ phòng ban "Kỹ Thuật"
  And tổng hạn mức Quota của phòng "Kỹ Thuật" được bảo toàn 100% (Zero Quota Leakage)
  And ghi nhận AuditLog cho sự kiện "OFFBOARD_EMPLOYEE" với Scenario là "DesignatedColleague"
  And trả về mã HTTP 200 OK
```

### Kịch bản 2: Người tiếp nhận cố tình tải tệp mới vào Thư mục Bàn giao bị từ chối 403 Forbidden
```gherkin
Scenario: Đồng nghiệp tiếp nhận cố tình tải thêm file mới trực tiếp vào Thư mục Bàn giao
  Given Thư mục "[Bàn giao] Dev A - 2026-10-30" tại Kho chung phòng ban đang ở chế độ Chỉ đọc (Read-only)
  And Đồng nghiệp "dev_b@acme.com" có quyền truy cập chỉ đọc vào thư mục này
  When "dev_b@acme.com" gửi yêu cầu UploadFileCommand tải tệp "phim_4k.mkv" vào Thư mục Bàn giao này
  Then hệ thống từ chối yêu cầu với mã HTTP 403 Forbidden
  And thông báo lỗi: "Thư mục bàn giao là bản chụp chỉ đọc (Read-only Snapshot). Vui lòng sao chép tệp tin sang kho của bạn để tiếp tục chỉnh sửa."
  And dung lượng Quota của phòng ban không bị thay đổi
```

### Kịch bản 3: Người tiếp nhận sao chép tệp từ Thư mục Bàn giao sang Kho cá nhân để tiếp tục công việc
```gherkin
Scenario: Đồng nghiệp tiếp nhận sao chép tệp báo cáo từ Thư mục Bàn giao sang Kho cá nhân để cập nhật
  Given Thư mục "[Bàn giao] Dev A - 2026-10-30" chứa tệp "BaoCaoTienDo.docx" (dung lượng 5MB)
  And Đồng nghiệp "dev_b@acme.com" có Quota cá nhân 10GB, đã dùng 3GB
  When "dev_b@acme.com" thực hiện sao chép (Copy) tệp "BaoCaoTienDo.docx" sang Kho cá nhân của mình
  Then hệ thống tạo bản sao tệp mới trong Kho cá nhân của "dev_b@acme.com"
  And tệp gốc trong Thư mục Bàn giao vẫn giữ nguyên nguyên trạng
  And dung lượng Quota cá nhân của "dev_b@acme.com" được tính thêm 5MB (UsedBytes = 3GB + 5MB)
  And "dev_b@acme.com" có toàn quyền chỉnh sửa và cập nhật trên bản sao này
```

### Kịch bản 4: Bàn giao trực tiếp cho Trưởng phòng gom về kho chuyên môn của phòng ban (Custody)
```gherkin
Scenario: TenantAdmin hoặc DepartmentAdmin chỉ định bàn giao dữ liệu nhân viên cho Trưởng phòng (Custody)
  Given Nhân viên "tester@acme.com" thuộc phòng "QA" nghỉ việc (Quota 15GB, đã dùng 10GB)
  And Trưởng phòng "lead_qa@acme.com" quản lý phòng "QA" (Quota cá nhân 20GB, đã dùng 15GB)
  When gửi yêu cầu Offboard cho "tester@acme.com" với TargetUser là "lead_qa@acme.com"
  Then tài khoản "tester@acme.com" bị vô hiệu hóa và ngắt quyền tức thì (Zero-Day Revocation)
  And toàn bộ files và folders được chuyển vào thư mục "[Bàn giao] Tester - {Hôm nay}" trong Kho chung của phòng "QA" (DriveKind = DepartmentShared)
  And Trưởng phòng "lead_qa@acme.com" trực tiếp quản lý và giám sát thư mục này tại Kho chung
  And Kho riêng và Quota cá nhân của Trưởng phòng hoàn toàn sạch sẽ, không bị lẫn lộn dữ liệu người cũ (giữ nguyên 20GB Quota và 15GB UsedBytes)
  And 15GB Quota của "tester@acme.com" được thu hồi hoàn trả 100% về Quỹ phòng ban "QA"
  And tổng dung lượng Quota toàn phòng ban được bảo toàn 100% (Zero Quota Leakage)
  And trả về mã HTTP 200 OK
```

### Kịch bản 5: Mời nhân sự mới qua Gmail và bàn giao tài liệu kế thừa
```gherkin
Scenario: Offboard nhân viên và mời nhân sự mới qua Gmail để kế thừa công việc
  Given Nhân viên "dev_old@acme.com" thuộc phòng "Kỹ Thuật" nghỉ việc (Quota 10GB, đã dùng 4GB)
  When gửi yêu cầu Offboard cho "dev_old@acme.com" kèm NewEmployeeEmail = "dev_new@acme.com"
  Then tài khoản "dev_old@acme.com" bị vô hiệu hóa ngay lập tức
  And hệ thống khởi tạo tài khoản mới cho "dev_new@acme.com" với vai trò Employee (IsActive = false)
  And tạo thư mục "[Bàn giao] Dev Old - {Hôm nay}" trong Kho chung phòng ban "Kỹ Thuật" chứa toàn bộ files của "dev_old@acme.com" dưới dạng Chỉ đọc
  And sinh mã kích hoạt thời hạn 48 giờ và gửi Gmail mời nhận việc cho "dev_new@acme.com"
  And trả về mã HTTP 200 OK
```

### Kịch bản 6: Tái bàn giao tài liệu từ Kho chung cho nhân viên mới tuyển dụng sau này
```gherkin
Scenario: Trưởng phòng tái bàn giao thư mục tài liệu từ Kho chung cho nhân viên mới tuyển dụng sau này
  Given Thư mục "[Bàn giao] Dev Old - 2026-10-30" đang nằm trong Kho chung phòng ban "Kỹ Thuật"
  And Nhân viên mới "fresher@acme.com" vừa hoàn tất thử việc và gia nhập phòng "Kỹ Thuật"
  When Trưởng phòng "lead_it@acme.com" thực hiện phân công / bàn giao thư mục này cho "fresher@acme.com"
  Then quyền truy cập chỉ đọc vào thư mục được phân phối cho "fresher@acme.com"
  And cấu trúc thư mục không bị gián đoạn hay xáo trộn kho riêng của các nhân sự khác
```

### Kịch bản 7: Từ chối khi Trưởng phòng cố tình offboard nhân viên phòng ban khác
```gherkin
Scenario: Trưởng phòng IT cố tình gửi yêu cầu offboard nhân viên phòng Kế Toán
  Given Trưởng phòng "lead_it@acme.com" thuộc phòng "IT"
  And Nhân viên "accountant@acme.com" thuộc phòng "Kế Toán"
  When "lead_it@acme.com" gửi yêu cầu offboard cho "accountant@acme.com"
  Then hệ thống từ chối yêu cầu với mã HTTP 403 Forbidden
  And thông báo lỗi: "Trưởng phòng chỉ có quyền vô hiệu hóa nhân viên thuộc phòng ban của mình."
  And không có dữ liệu nào bị thay đổi
```

### Kịch bản 8: Từ chối khi chỉ định đồng nghiệp nhận bàn giao thuộc phòng ban khác
```gherkin
Scenario: Chỉ định người tiếp nhận không thuộc cùng phòng ban với nhân viên nghỉ việc
  Given Nhân viên "dev@acme.com" thuộc phòng "IT" nghỉ việc
  And Nhân viên "sales@acme.com" thuộc phòng "Kinh Doanh"
  When gửi yêu cầu offboard cho "dev@acme.com" với TargetUser là "sales@acme.com"
  Then hệ thống từ chối với mã HTTP 400 BadRequest
  And thông báo lỗi: "Đồng nghiệp tiếp nhận bàn giao phải thuộc cùng phòng ban với người nghỉ việc."
```

---

## 7. Out of Scope

- Xóa tệp tin vật lý trên Storage Provider (S3/GDrive/Local) — áp dụng di chuyển vật lý ngoài giao dịch.
- Tự động xóa vĩnh viễn tài khoản khỏi CSDL (Database Hard-Delete) — áp dụng Soft-Delete (`IsActive = false`).
- Bàn giao dữ liệu xuyên phòng ban hoặc xuyên tổ chức (`Department/Tenant Isolation`).
- Tự động thăng chức nhân viên lên Trưởng phòng khi nhận bàn giao (đây là điểm khác biệt cốt lõi với use case `offboard-department-admin`).
- Nhân viên tự ý chuyển giao dữ liệu cho nhau mà không có sự phê duyệt của Trưởng phòng hoặc TenantAdmin.

---

## 8. Adversarial Quality Pass (Phân tích Rủi ro & Tấn công)

### 1. Pre-mortem (Giả định Thất bại & Biện pháp Phòng ngừa)
- **Rủi ro 1: Rò rỉ dữ liệu chéo phòng ban (Cross-Department Data Leak):**
  - *Kịch bản:* Người thao tác cố tình chọn `TargetUserId` là nhân viên của phòng ban khác để chuyển tài liệu dự án mật sang phòng khác.
  - *Biện pháp:* Ràng buộc kiểm tra nghiêm ngặt `targetUser.DepartmentId == employee.DepartmentId` tại cả tầng Validator và Command Handler; từ chối ngay lập tức nếu không trùng khớp.
- **Rủi ro 2: Lầm tưởng thăng chức (Unintended Role Escalation):**
  - *Kịch bản:* Developer tái sử dụng logic bàn giao Trưởng phòng khiến nhân viên nhận bàn giao vô tình được gán vai trò `DepartmentAdmin`.
  - *Biện pháp:* Độc lập hóa hoàn toàn logic vai trò trong feature này: giữ nguyên `UserRoles` của người nhận, tuyệt đối không chỉnh sửa Role của `TargetUser`.
- **Rủi ro 3: Xáo trộn kho riêng và cạn kiệt Quota cá nhân người nhận:**
  - *Kịch bản:* Dữ liệu người cũ bị ném lẫn vào thư mục gốc của đồng nghiệp, đồng thời tính dung lượng vào Quota cá nhân của họ làm tràn đĩa.
  - *Biện pháp:* Dữ liệu được gom về **Kho chung của phòng ban (`DriveKind.DepartmentShared`, `DriveOwnerId = DepartmentId`)** trong thư mục cô lập `[Bàn giao] {Tên nhân sự} - {yyyy-MM-dd}`. Quota cá nhân người nghỉ việc được thu hồi hoàn trả 100% về Quỹ phòng ban. Kho riêng cá nhân của người nhận hoàn toàn sạch sẽ và không bị thâm hụt dung lượng.
- **Rủi ro 4: Bế tắc khi chưa tuyển được nhân sự thay thế ngay lập tức:**
  - *Kịch bản:* Nhân viên nghỉ việc đột ngột, phòng ban chưa có người thay thế cụ thể.
  - *Biện pháp:* Hỗ trợ Kịch bản 2 (Bàn giao Trưởng phòng Custody) gom về Kho chung phòng ban. Sau này khi tuyển được nhân sự mới, Trưởng phòng dễ dàng tái bàn giao lại thư mục tài liệu này từ Kho chung cho nhân sự mới đó.
- **Rủi ro 5: Lạm dụng Kho chung phòng ban để tải rác hoặc tệp cá nhân nặng (Abuse of Shared Drive Quota):**
  - *Kịch bản:* Nhân viên tiếp nhận biết rằng tải vào Thư mục Bàn giao ở Kho chung không bị trừ Quota cá nhân, nên cố tình tải video, file cài đặt nặng hoặc dữ liệu riêng vào thư mục này làm cạn kiệt dung lượng Quỹ phòng ban.
  - *Biện pháp:* Áp dụng **Chính sách Bản chụp Chỉ đọc (Read-Only Snapshot Policy - Phương án A)**: Thư mục Bàn giao bị đóng băng ghi đối với nhân viên thường (chặn `Upload`, `CreateFolder`, `Edit`, `Delete`). Người tiếp quản chỉ được phép đọc và tải về; nếu muốn chỉnh sửa phát triển tiếp thì bắt buộc phải Sao chép (Copy) sang Kho cá nhân của mình, lúc đó Quota cá nhân của họ sẽ bị trừ theo đúng dung lượng phát sinh.

---

## 9. Feature Lock

- **Locked scope:** Nghiệp vụ vô hiệu hóa tài khoản Nhân viên (`Employee`), thu hồi token tức thì qua `AuthorizationVersion`, dọn dẹp in-flight uploads qua `IDataHandoverEngine.RevokeUserAccessAsync`, bàn giao Files & Folders về Kho chung phòng ban (`DriveKind.DepartmentShared`, `DriveOwnerId = DepartmentId`) trong Thư mục Bàn giao cô lập `[Bàn giao] {Tên nhân sự} - {yyyy-MM-dd}` qua `IDataHandoverEngine.TransferUserAssetsAsync` dưới dạng **Bản chụp Chỉ đọc (Read-Only Snapshot)**, hỗ trợ 3 kịch bản quản lý (Đồng nghiệp cùng phòng, Trưởng phòng Custody, Mời nhân sự mới qua Gmail) và khả năng tái bàn giao sau này; thu hồi 100% Quota cá nhân về Quỹ phòng ban bảo toàn tổng hạn mức.
- **Deferred work:** Tự động nén toàn bộ tài liệu của nhân viên nghỉ việc thành tệp `.zip` gửi về email cá nhân; khôi phục tự động khi nhân viên tái tuyển dụng (Re-hiring).
- **Change path:** `/sdd-update --feature=offboard-employee --artifact=spec --bump=minor --reason="Áp dụng Phương án A: Thư mục Bàn giao ở chế độ Chỉ đọc (Read-Only Snapshot), chặn tải rác vào Kho chung phòng ban, quy định cơ chế Sao chép (Copy) sang kho cá nhân khi tiếp tục phát triển công việc"`
- **Lock boundary:** Phân hệ `UserLifecycle` / Usecase `offboard-employee`.

---

## Change Impact Record
- **Changed intent, requirement, architecture, or task assumption:** Áp dụng **Phương án A (Read-Only Snapshot Policy)** cho Thư mục Bàn giao trong Kho chung phòng ban: Người tiếp nhận chỉ có quyền Xem & Tải về (Viewer/Read-only); Chặn triệt để (403 Forbidden) hành vi tải tệp mới lên, tạo folder hoặc sửa xóa trực tiếp trong Thư mục Bàn giao để chống nguy cơ lạm dụng dung lượng Quỹ phòng ban; Quy định rõ cơ chế sao chép (Copy) sang kho cá nhân của người tiếp nhận khi cần làm tiếp (tính Quota cá nhân người tiếp nhận); Trưởng phòng và TenantAdmin giữ quyền quản trị cao nhất; Bổ sung EARS-24 và các BDD Scenarios tương ứng.
- **Feature Lock boundary affected:** Cập nhật Locked Scope với chính sách Read-Only Snapshot và cơ chế Copy sang kho cá nhân.
- **Material state-change classification:** `minor` (Thêm chính sách quyền Read-only và bổ sung rule EARS-24, hoàn toàn tương thích với kiến trúc và entities hiện hữu).
- **Downstream artifacts invalidated:** `PLAN.md` và `TASKS.md` của `offboard-employee` cần cập nhật đồng bộ trước khi thực thi mã nguồn.
- **Required trace, test, and sync actions:** Cần cập nhật `PLAN.md` và `TASKS.md`, bổ sung unit test kiểm chứng quyền Read-Only và rule chặn ghi trên Thư mục Bàn giao.
- **Review follow-up:** Yêu cầu Human Reviewer phê duyệt bản đặc tả SPEC.md v1.2.0 trước khi lập Plan và phân rã Tasks.

---

## 10. AI Recommendation và Human Final Review

### AI Recommendation
- **Methodology Profile:** `DETAILED`
- **Status:** `PENDING HUMAN REVIEW`
- **Đề xuất:** Phê duyệt bản đặc tả `SPEC.md` cho tính năng `offboard-employee` (Version 1.2.0). Toàn bộ các yêu cầu của PO/Lead đã được tích hợp chặt chẽ:
  1. Dữ liệu bàn giao chuyển về **Kho chung của phòng ban (`DriveKind.DepartmentShared`, `DriveOwnerId = DepartmentId`)**.
  2. Gom vào Thư mục Bàn giao cô lập: `[Bàn giao] {Tên nhân sự} - {yyyy-MM-dd}` dưới dạng **Bản chụp Chỉ đọc (Read-Only Snapshot Policy - Phương án A)**.
  3. Người tiếp nhận chỉ có quyền **Xem & Tải về (View / Download)**. Chặn 100% hành vi tải file mới lên Thư mục Bàn giao (ngăn chặn triệt để hành vi tải rác/file cá nhân nặng vào Kho chung phòng ban).
  4. Khi muốn tiếp tục chỉnh sửa, người tiếp nhận **sao chép (Copy)** file sang kho cá nhân của mình, và dung lượng sẽ được tính vào Quota cá nhân của họ theo đúng nguyên tắc.
  5. Người cũ bị tước 100% quyền truy cập, ngắt token tức thì (`AuthorizationVersion++`).
  6. Trưởng phòng (`DepartmentAdmin Custody`) quản lý gom về kho chuyên môn khi chưa có người nhận cụ thể; kho cá nhân Trưởng phòng không bị ô nhiễm dung lượng.
  7. Mời nhân sự mới qua Gmail (48h) và kế thừa tài liệu chỉ đọc.
  8. Cơ chế linh hoạt: Thư mục bàn giao trong kho chung có thể **tái bàn giao cho nhân sự mới tuyển dụng sau này hoặc cho đồng nghiệp khác**.
  9. Loại bỏ hoàn toàn logic cộng Quota cá nhân cho Trưởng phòng/đồng nghiệp; 100% Quota cá nhân người cũ được thu hồi về Quỹ phòng ban (`Department.StorageQuotaBytes`), đảm bảo Zero Quota Leakage.

### Human Final Review
- **Status:** `PENDING`
- **Reviewer:** Authorized Human Reviewer (Project Owner)
- **Decision:** PENDING HUMAN REVIEW
- **Reviewed At:** 
- **Notes / Adjustments:** 
