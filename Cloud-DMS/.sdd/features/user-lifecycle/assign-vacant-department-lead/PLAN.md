# PLAN: Assign Vacant Department Lead & Interim Data Transfer (Bổ nhiệm Trưởng phòng cho Phòng ban Khuyết Lead & Chuyển giao Kho Tạm giữ)

- **Feature Slug:** `assign-vacant-department-lead`
- **Module:** `TenantAdmin`
- **Spec Version:** `1.0.0` (Status: `APPROVED & LOCKED`)
- **Plan Version:** `1.2.0`
- **Status:** `APPROVED`
- **Spec Depth Baseline:** `DETAILED`
- **Methodology Profile:**
  - Depth: `DETAILED`
  - Risk Posture: `HIGH` (Bảo mật tài khoản, quyền quản trị phòng ban, toàn vẹn Quota và tài sản số tổ chức).
  - Review Route: `Architecture & Security Review Mandatory`

---

## 1. Architectural Approach

Áp dụng chuẩn mực **Clean Architecture + CQRS** qua thư viện **MediatR**, kết hợp **Entity Framework Core 8** với cơ chế giao dịch CSDL nguyên tử (**Atomic Database Transaction**), tuân thủ nguyên tắc **Phân định rõ ranh giới quyền hạn (Separation of Concerns)**:

### 1.1 Ranh giới Nghiệp vụ cốt lõi (Business Boundary)
- **Quyền hạn của TenantAdmin:** 
  - TenantAdmin **chỉ có quyền bàn giao lại nguyên trạng**: bổ nhiệm Trưởng phòng mới, chuyển giao Thư mục Bàn giao tạm giữ (`[Bàn giao] ...`) và hoàn trả đúng hạn mức Quota cũ (`VacantLeadQuotaBytes`, ví dụ đúng 50 GB).
  - TenantAdmin **tuyệt đối không được can thiệp điều chỉnh tăng/giảm hạn mức cá nhân** của Trưởng phòng mới trong thao tác này.
- **Quyền hạn của Trưởng phòng mới:**
  - Sau khi tiếp nhận nhiệm sở, việc giữ nguyên hạn mức bàn giao, tăng thêm từ quỹ phòng ban, hay san bớt cho nhân viên cấp dưới hoàn toàn thuộc **thẩm quyền độc lập của Trưởng phòng mới** thông qua chức năng Quản lý Quota của Department Admin (`AllocateUserStorageQuota`).

---

### 1.2 Phân tầng Kiến trúc (Clean Architecture Layers)

- **Domain Layer (`CleanArchCqrs.Domain`):**
  - Thực thể `Department`: 
    - Bổ sung 2 thuộc tính lưu vết vòng đời khuyết Lead:
      - `VacantLeadQuotaBytes` (kiểu `long?`, nullable): Lưu lại toàn bộ hạn mức Quota ban đầu của Trưởng phòng tiền nhiệm (ví dụ 50 GB) ngay khi người cũ bị offboard (Kịch bản 2 - TenantAdmin tạm giữ).
      - `InterimHandoverFolderId` (kiểu `Guid?`, nullable): Lưu ID của Thư mục Bàn giao (`[Bàn giao] ...`) nằm trong kho của TenantAdmin.
    - Khi bổ nhiệm Trưởng phòng mới thành công: Đặt `AdminId = newAdmin.Id`, đánh dấu `IsLeadVacant = false`, đồng thời reset `VacantLeadQuotaBytes = null` và `InterimHandoverFolderId = null`. Giữ nguyên 100% tổng hạn mức trần `StorageQuotaBytes` của phòng ban.
  - Thực thể `User`:
    - *Thăng chức Nội bộ:* Tăng `AuthorizationVersion` lên 1 đơn vị để làm mới quyền truy cập và Claims JWT tức thì (Zero-Day Role Refresh).
    - *Mời qua Email:* Khởi tạo thực thể `User` mới với `IsActive = false`, `EmailConfirmed = false`, gán `DepartmentId = department.Id`.
  - Thực thể `UserRole`: Gán vai trò `DepartmentAdmin` cho Trưởng phòng mới (nếu chưa có).
  - Thực thể `Folder` & `FileEntry`: Chuyển quyền sở hữu (`OwnerId`) của Thư mục Bàn giao (`department.InterimHandoverFolderId`) và toàn bộ các folders/files con bên trong từ `TenantAdmin.Id` sang `newAdmin.Id`. Đặt `ParentFolderId = null` (nằm ở Thư mục gốc Drive cá nhân của Trưởng phòng mới).
  - Thực thể `UserStorageQuota`:
    - *Thăng chức Nội bộ:* Tự động cộng nguyên trạng quota bàn giao: `targetUserQuota.QuotaBytes += (department.VacantLeadQuotaBytes ?? 0)`, tăng `targetUserQuota.UsedBytes += TransferredBytes`.
    - *Mời qua Email:* Tự động khởi tạo bản ghi `UserStorageQuota` với `QuotaBytes = (department.VacantLeadQuotaBytes ?? 0)` và `UsedBytes = TransferredBytes`.
    - *Kho TenantAdmin:* Giảm dung lượng đã sử dụng tương ứng: `tenantAdminQuota.UsedBytes -= TransferredBytes`. Nếu trước đó có nới hạn mức tạm thời, thu hồi phần nới về quỹ Tenant.
  - Thực thể `EmailVerificationToken`: Sinh mã kích hoạt loại `DepartmentAdminInvitation` (thời hạn 48 giờ) cho kịch bản mời Trưởng phòng mới qua Email.

- **Liên đới với Quy trình Vô hiệu hóa cũ (`OffboardDepartmentAdminCommandHandler`):**
  - Trong Kịch bản 2 (TenantAdmin tạm giữ khi chưa có người kế nhiệm): Trước khi thực thi `oldAdmin.DepartmentId = null;`, hệ thống cập nhật đồng thời lên thực thể `department`:
    - `department.VacantLeadQuotaBytes = reclaimedQuotaBytes;` (Lưu đúng 50 GB)
    - `department.InterimHandoverFolderId = handoverFolder.Id;` (Lưu ID Thư mục Bàn giao)
  - Giải pháp này khắc phục triệt để vấn đề đứt gãy mối liên kết giữa Trưởng phòng cũ và Phòng ban, giúp phòng ban lưu giữ trọn vẹn thông tin bàn giao cho đến khi có Trưởng phòng mới.

- **Application Layer (`CleanArchCqrs.Application`):**
  - `AssignVacantDepartmentLeadCommand`: Record Command mang thông tin bàn giao: `TenantId`, `DepartmentId`, `TargetUserId`, `NewAdminEmail`, `NewAdminFirstName`, `NewAdminLastName`, `NewAdminPhoneNumber`, `HandoverFolderId` (tùy chọn, mặc định lấy theo `department.InterimHandoverFolderId`). *Lưu ý: Loại bỏ hoàn toàn trường nhập tay quota (`CustomQuotaBytes`) để bảo đảm TenantAdmin không can thiệp vào định mức riêng của Lead mới*.
  - `AssignVacantDepartmentLeadCommandValidator`: FluentValidation xác thực:
    - Bắt buộc có `TenantId` và `DepartmentId`.
    - Tính loại trừ độc quyền: Hoặc cung cấp `TargetUserId` (Thăng chức nội bộ) HOẶC cung cấp `NewAdminEmail` (Mời qua Email), không được thiếu cả hai và không được truyền cả hai cùng lúc.
    - Định dạng Email hợp lệ, độ dài họ tên tối đa.
  - `AssignVacantDepartmentLeadCommandHandler`: Điều phối toàn bộ quy trình nghiệp vụ:
    - Kiểm tra tiền điều kiện phòng ban khuyết Lead và không bị trùng lặp.
    - Tự động lấy `department.VacantLeadQuotaBytes` (50 GB) và `department.InterimHandoverFolderId` từ chính phòng ban để bàn giao lại nguyên vẹn.
    - Mở giao dịch CSDL nguyên tử (`using var transaction = await _context.BeginTransactionAsync(cancellationToken)`).
    - Cập nhật User, UserRole, Department, Folder tree, FileEntry, UserStorageQuota.
    - Ghi nhận `AuditLog`.
    - Commit Transaction.
    - Sau khi Commit thành công: Kích hoạt gửi Gmail mời kích hoạt tài khoản qua `IEmailService.SendDepartmentAdminInvitationAsync` (kịch bản Mời qua Email).
  - `AssignVacantDepartmentLeadResultDto`: DTO phản hồi kết quả chi tiết cho Client.

- **Infrastructure Layer (`CleanArchCqrs.Infrastructure`):**
  - `IApplicationDbContext`: Thực thi truy vấn, cập nhật Batch và quản lý giao dịch CSDL.
  - `IEmailService`: Gửi email mời kích hoạt tài khoản chứa token và link xác thực 48 giờ.
  - `IAuditService`: Ghi log kiểm toán cho hành động bổ nhiệm và chuyển giao dữ liệu.

- **Interface Layer (`CleanArchCqrs.API` & `Cloud-DMS-FE`):**
  - Backend API: `POST /api/tenant/{tenantId}/departments/{departmentId}/assign-lead` trong `DepartmentAdminsController.cs`, bảo vệ bằng Policy `user.manage` hoặc `department.manage`.
  - Frontend UI: 
    - Hiển thị thông tin khuyết Lead trên thẻ phòng ban (`TenantDepartmentsView.tsx`), kèm nút bấm "Bổ nhiệm Lead".
    - Modal `AssignVacantDepartmentLeadModal.tsx` hiển thị thông tin bàn giao dạng chỉ đọc:
      - Huy hiệu thông tin: "Hạn mức bàn giao kế thừa: 50 GB" (Read-only, không cho sửa).
      - Huy hiệu thông tin: "Thư mục bàn giao: [Bàn giao] Lead Cũ - yyyy-MM-dd" (Read-only).
      - TenantAdmin chỉ cần chọn 1 trong 2 hình thức: Thăng chức nhân viên nội bộ HOẶC Mời qua Email.

---

## 2. REQ-to-Component Mapping

| Mã Requirement | Component | Layer | File Path | Trách nhiệm chi tiết |
| :--- | :--- | :--- | :--- | :--- |
| **EARS-01, EARS-02** | `AssignVacantDepartmentLeadCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/AssignVacantDepartmentLead/AssignVacantDepartmentLeadCommandHandler.cs` | Xác thực `DepartmentId` thuộc `TenantId`, kiểm tra trạng thái khuyết Lead (`AdminId == null` hoặc `!Admin.IsActive`), từ chối HTTP 400 nếu phòng ban đã có Trưởng phòng đang hoạt động. |
| **EARS-03a** | `AssignVacantDepartmentLeadCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/AssignVacantDepartmentLead/AssignVacantDepartmentLeadCommandHandler.cs` | Thăng chức Nhân viên Nội bộ: Gỡ bỏ toàn bộ vai trò cũ (`Employee`) khỏi `UserRoles` của `TargetUser`, gán vai trò `DepartmentAdmin`, tăng `AuthorizationVersion` lên 1 (Zero-Day Role Refresh - NFR-SEC-01), gán `department.AdminId = TargetUser.Id`, đặt `department.IsLeadVacant = false`. |
| **EARS-03b** | `AssignVacantDepartmentLeadCommandHandler`, `IEmailService` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/AssignVacantDepartmentLead/AssignVacantDepartmentLeadCommandHandler.cs` | Mời qua Email: Tạo tài khoản User mới (`IsActive = false`, role `DepartmentAdmin`), sinh `EmailVerificationToken` 48h, gán `AdminId`, đặt `IsLeadVacant = false`, gửi Gmail mời kích hoạt sau commit. |
| **EARS-04** | `AssignVacantDepartmentLeadCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/AssignVacantDepartmentLead/AssignVacantDepartmentLeadCommandHandler.cs` | Chuyển giao Kho Tạm giữ: Cập nhật `OwnerId` của Thư mục Bàn giao (`department.InterimHandoverFolderId` hoặc `request.HandoverFolderId`) và toàn bộ Folder/FileEntry con sang Trưởng phòng mới. Gắn `ParentFolderId = null`. |
| **EARS-05** | `AssignVacantDepartmentLeadCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/AssignVacantDepartmentLead/AssignVacantDepartmentLeadCommandHandler.cs` | Kế thừa Quota Thăng chức Nội bộ: Tự động cộng nguyên trạng `targetQuota.QuotaBytes += (department.VacantLeadQuotaBytes ?? 0)`, `targetQuota.UsedBytes += TransferredBytes`. Giữ nguyên tổng hạn mức trần `department.StorageQuotaBytes`. |
| **EARS-06** | `AssignVacantDepartmentLeadCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/AssignVacantDepartmentLead/AssignVacantDepartmentLeadCommandHandler.cs` | Kế thừa Quota Mời ngoài: Tự động khởi tạo `UserStorageQuota` mới với `QuotaBytes = (department.VacantLeadQuotaBytes ?? 0)`, `UsedBytes = TransferredBytes`. Giữ nguyên trần `department.StorageQuotaBytes`. |
| **EARS-07** | `AssignVacantDepartmentLeadCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/AssignVacantDepartmentLead/AssignVacantDepartmentLeadCommandHandler.cs` | Hoàn trả Quota TenantAdmin: Giảm `tenantAdminQuota.UsedBytes -= TransferredBytes`. Nếu trước đó có nới quota tạm thời thì thu hồi phần nới về quỹ Tenant. |
| **EARS-08** | `AssignVacantDepartmentLeadCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/AssignVacantDepartmentLead/AssignVacantDepartmentLeadCommandHandler.cs` | Bổ nhiệm Không kèm Kho Bàn giao: Bổ nhiệm Trưởng phòng mới mà không can thiệp quota cá nhân; Trưởng phòng mới tự quyết định phân bổ hạn mức cho mình từ quỹ phòng ban sau khi nhận nhiệm sở. |
| **EARS-09** | `AssignVacantDepartmentLeadCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/AssignVacantDepartmentLead/AssignVacantDepartmentLeadCommandHandler.cs` | Chống IDOR: Xác thực `TenantId` trong route/command khớp với JWT Claims và các đối tượng thao tác đều thuộc cùng tổ chức (HTTP 403). |
| **EARS-10** | `AssignVacantDepartmentLeadCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/AssignVacantDepartmentLead/AssignVacantDepartmentLeadCommandHandler.cs` | Bắt lỗi Phòng ban không tồn tại hoặc `IsActive = false` (HTTP 400). |
| **EARS-11** | `AssignVacantDepartmentLeadCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/AssignVacantDepartmentLead/AssignVacantDepartmentLeadCommandHandler.cs` | Bắt lỗi Nhân viên nội bộ không tồn tại, bị khóa (`IsActive = false`), hoặc không thuộc cùng `DepartmentId` (HTTP 400). |
| **EARS-12** | `AssignVacantDepartmentLeadCommandValidator` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/AssignVacantDepartmentLead/AssignVacantDepartmentLeadCommandValidator.cs` | Bắt lỗi xung đột hình thức: Thiếu cả `TargetUserId` lẫn `NewAdminEmail`, hoặc cung cấp cả hai cùng lúc (HTTP 400). |
| **EARS-13** | `AssignVacantDepartmentLeadCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/AssignVacantDepartmentLead/AssignVacantDepartmentLeadCommandHandler.cs` | Bắt lỗi trùng lặp Email: `NewAdminEmail` đã tồn tại trong hệ thống và đang hoạt động (HTTP 400). |
| **EARS-14** | `AssignVacantDepartmentLeadCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/AssignVacantDepartmentLead/AssignVacantDepartmentLeadCommandHandler.cs` | Bắt lỗi Thư mục bàn giao không hợp lệ hoặc không thuộc quyền sở hữu của TenantAdmin (HTTP 400). |
| **EARS-15** | `AssignVacantDepartmentLeadCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/AssignVacantDepartmentLead/AssignVacantDepartmentLeadCommandHandler.cs` | Bắt lỗi Trần phòng ban bị thiếu hụt (nếu trước đó TenantAdmin đã hạ trần phòng ban xuống thấp hơn dung lượng cần bàn giao) (HTTP 400). |

---

## 3. Data Flow

```text
TenantAdmin (Client Frontend / API Caller)
  │
  ▼ [POST /api/tenant/{tenantId}/departments/{departmentId}/assign-lead]
DepartmentAdminsController
  │
  ▼ MediatR.Send(AssignVacantDepartmentLeadCommand)
Pipeline Behaviors ──► ValidationBehavior (AssignVacantDepartmentLeadCommandValidator)
  │                      ├── Check NotEmpty: TenantId, DepartmentId
  │                      ├── Check Exclusive: (TargetUserId != null) XOR (!string.IsNullOrWhiteSpace(NewAdminEmail))
  │                      └── Check Email Format (khi NewAdminEmail != null)
  ▼
AssignVacantDepartmentLeadCommandHandler
  │
  ├─► [1. Tiền điều kiện & Xác thực Bảo mật (EARS-01, 02, 09, 10)]:
  │     ├── Xác thực TenantId của caller khớp TenantId của phòng ban (Anti-IDOR)
  │     ├── Truy vấn Department: kiểm tra IsActive == true
  │     ├── Kiểm tra trạng thái khuyết Lead: Nếu department.AdminId != null và Admin.IsActive == true -> Báo lỗi 400 (EARS-02)
  │     └── Đọc department.VacantLeadQuotaBytes (ví dụ 50 GB) và department.InterimHandoverFolderId từ thực thể Department
  │
  ├─► [2. Mở Database Transaction (NFR-TX-01)]:
  │     └── using var transaction = await _context.BeginTransactionAsync(cancellationToken);
  │
  ├─► [3. Xử lý Nhân sự Kế nhiệm (EARS-03a, 03b, 11, 12, 13)]:
  │     ├── [Nhánh A - Thăng chức Nội bộ]:
  │     │     ├── Load TargetUser: kiểm tra IsActive == true, DepartmentId == department.Id (EARS-11)
  │     │     ├── Gỡ bỏ toàn bộ vai trò cũ (ví dụ Employee) khỏi TargetUser.UserRoles và _context.UserRoles
  │     │     ├── Gán duy nhất vai trò "DepartmentAdmin"
  │     │     ├── TargetUser.AuthorizationVersion++ (Zero-Day Role Refresh - NFR-SEC-01)
  │     │     └── newAdmin = TargetUser
  │     └── [Nhánh B - Mời qua Email]:
  │           ├── Kiểm tra NewAdminEmail: chưa tồn tại tài khoản active trong hệ thống (EARS-13)
  │           ├── Khởi tạo User mới: Email = NewAdminEmail, IsActive = false, DepartmentId = department.Id
  │           ├── Gán role "DepartmentAdmin"
  │           ├── Sinh EmailVerificationToken loại DepartmentAdminInvitation (thời hạn 48 giờ)
  │           └── newAdmin = newUser
  │
  ├─► [4. Chuyển giao Kho Tạm giữ Nguyên trạng (EARS-04, 14)]:
  │     ├── Xác định HandoverFolderId: ưu tiên request.HandoverFolderId ?? department.InterimHandoverFolderId
  │     ├── Nếu có Thư mục Bàn giao:
  │     │     ├── Load HandoverFolder: kiểm tra OwnerId == TenantAdmin.Id (EARS-14)
  │     │     ├── Lấy toàn bộ Folders con và FileEntries con thuộc cây thư mục này
  │     │     ├── Cập nhật OwnerId = newAdmin.Id cho tất cả Folders & FileEntries
  │     │     ├── Đặt HandoverFolder.ParentFolderId = null (đưa về Thư mục gốc Drive của newAdmin)
  │     │     └── Tính toán tổng dung lượng transferredBytes và số lượng file
  │
  ├─► [5. Bàn giao Quota Nguyên trạng (EARS-05, 06, 07, 08, 15)]:
  │     ├── Lấy inheritedQuotaBytes = department.VacantLeadQuotaBytes ?? 0 (Bàn giao đúng con số đã lưu giữ)
  │     ├── Kiểm tra trần phòng ban: đảm bảo department.StorageQuotaBytes >= Sum(UserQuotas) + inheritedQuotaBytes (EARS-15)
  │     ├── [Trường hợp Thăng chức Nội bộ]:
  │     │     ├── targetQuota.QuotaBytes += inheritedQuotaBytes (EARS-05)
  │     │     └── targetQuota.UsedBytes += transferredBytes
  │     ├── [Trường hợp Mời qua Email]:
  │     │     └── Tạo mới UserStorageQuota cho newAdmin: QuotaBytes = inheritedQuotaBytes, UsedBytes = transferredBytes (EARS-06)
  │     ├── [Giữ nguyên trần phòng ban]: department.StorageQuotaBytes không đổi
  │     └── [Hoàn trả Quota TenantAdmin]: tenantAdminQuota.UsedBytes -= transferredBytes (EARS-07)
  │
  ├─► [6. Cập nhật Phòng ban & Ghi Log Kiểm toán]:
  │     ├── department.AdminId = newAdmin.Id
  │     ├── department.IsLeadVacant = false
  │     ├── department.VacantLeadQuotaBytes = null (Reset trạng thái khuyết)
  │     ├── department.InterimHandoverFolderId = null (Reset trạng thái khuyết)
  │     ├── Ghi AuditLog (Event: AssignVacantDepartmentLead, Actor: TenantAdmin, Target: newAdmin.Id)
  │     └── await _context.SaveChangesAsync(cancellationToken);
  │
  ├─► [7. Commit Transaction & Gửi Thông báo Ngoại vi]:
  │     ├── await transaction.CommitAsync(cancellationToken);
  │     └── [Nếu Nhánh B - Mời qua Email]:
  │           └── Gửi Gmail mời kích hoạt qua IEmailService.SendDepartmentAdminInvitationAsync (ngoài Transaction)
  │
  ▼
Result<AssignVacantDepartmentLeadResultDto>.Success (HTTP 200 OK)
```

---

## 4. State-Change Classification

- **Persistence Mutation (Đóng gói trong 1 Database Transaction duy nhất):**
  - Thực thể `Departments`: 
    - Cập nhật `AdminId = newAdmin.Id`, `IsLeadVacant = false`, `UpdatedAt = UtcNow`.
    - Reset `VacantLeadQuotaBytes = null` và `InterimHandoverFolderId = null`.
  - Thực thể `Users`:
    - Nếu thăng chức nội bộ: Cập nhật `AuthorizationVersion = AuthorizationVersion + 1`, `UpdatedAt = UtcNow`.
    - Nếu mời qua email: Thêm mới 1 bản ghi `User` (`IsActive = false, EmailConfirmed = false`).
  - Thực thể `UserRoles`: Thêm mới bản ghi gán vai trò `DepartmentAdmin` cho Trưởng phòng mới.
  - Thực thể `Folders`: Cập nhật `OwnerId = newAdmin.Id` cho Thư mục Bàn giao và tất cả các thư mục con; gán `ParentFolderId = null` cho Thư mục Bàn giao.
  - Thực thể `FileEntries`: Cập nhật `OwnerId = newAdmin.Id` cho toàn bộ các files nằm trong Thư mục Bàn giao và các thư mục con.
  - Thực thể `UserStorageQuotas`:
    - Cập nhật / Thêm mới `UserStorageQuota` của Trưởng phòng mới (`QuotaBytes`, `UsedBytes`).
    - Cập nhật `UserStorageQuota` của TenantAdmin (`tenantAdminQuota.UsedBytes -= TransferredBytes`).
  - Thực thể `EmailVerificationTokens`: Thêm mới bản ghi token kích hoạt 48 giờ (nếu mời qua Email).
  - Thực thể `AuditLogs`: Thêm mới 1 bản ghi log kiểm toán.

- **External Side Effect (Thực thi sau khi Transaction đã Commit thành công):**
  - Gửi Gmail lời mời kích hoạt tài khoản kèm đường link xác thực 48 giờ qua `IEmailService.SendDepartmentAdminInvitationAsync`. Nếu gửi email thất bại, hệ thống ghi log cảnh báo và không rollback transaction cơ sở dữ liệu (TenantAdmin có thể dùng chức năng gửi lại lời mời).

---

## 5. Consistency Map

| Requirement | Plan Component | Expected Task | Exact Verification Command | Post-Code Review Trigger |
| :--- | :--- | :--- | :--- | :--- |
| **Domain Lifecycle** | `Department.cs` & EF Core Mapping | Task 1: Thêm `VacantLeadQuotaBytes` và `InterimHandoverFolderId` trên `Department` | `dotnet build src/CleanArchCqrs.Domain/CleanArchCqrs.Domain.csproj` | Kiểm tra migration và default null |
| **Offboard Sync** | `OffboardDepartmentAdminCommandHandler.cs` | Task 2: Ghi nhận `VacantLeadQuotaBytes` và `InterimHandoverFolderId` khi offboard Kịch bản 2 | `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~OffboardDepartmentAdmin"` | Kiểm tra lưu đúng 50 GB và FolderId khi `DepartmentId = null` |
| **EARS-01, 02, 09, 10** | `AssignVacantDepartmentLeadCommandHandler` | Task 3: Tiền điều kiện phòng ban, Anti-IDOR, đọc context khuyết | `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~AssignVacantDepartmentLead_DepartmentValidation"` | Kiểm tra đọc `VacantLeadQuotaBytes` và từ chối khi phòng đã có Lead |
| **EARS-03a, 11** | `AssignVacantDepartmentLeadCommandHandler` | Task 4: Thăng chức nhân viên nội bộ & Zero-Day Role Refresh | `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~AssignVacantDepartmentLead_InternalPromotion"` | Kiểm tra `AuthorizationVersion` tăng và role `DepartmentAdmin` |
| **EARS-03b, 13** | `AssignVacantDepartmentLeadCommandHandler`, `IEmailService` | Task 5: Khởi tạo User mới, sinh token 48h và gửi Gmail | `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~AssignVacantDepartmentLead_ExternalInvitation"` | Kiểm tra tạo user inactive và gọi mock `IEmailService` |
| **EARS-04, 14** | `AssignVacantDepartmentLeadCommandHandler` | Task 6: Chuyển giao toàn bộ cây Folders và FileEntries từ kho tạm | `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~AssignVacantDepartmentLead_DataTransfer"` | Kiểm tra `OwnerId` của mọi file/folder con được chuyển sang Admin mới |
| **EARS-05, 06, 07, 15** | `AssignVacantDepartmentLeadCommandHandler` | Task 7: Kế thừa nguyên trạng Quota, hoàn trả kho tạm, bảo toàn trần phòng ban | `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~AssignVacantDepartmentLead_QuotaInheritance"` | Kiểm tra tự động cộng dồn đúng `VacantLeadQuotaBytes` và trừ `tenantAdminQuota.UsedBytes` |
| **EARS-12** | `AssignVacantDepartmentLeadCommandValidator` | Task 8: FluentValidation kiểm tra độc quyền tham số | `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~AssignVacantDepartmentLeadCommandValidator"` | Kiểm tra validate các trường hợp thiếu hoặc thừa tham số |
| **UI Integration** | `AssignVacantDepartmentLeadModal.tsx`, `TenantDepartmentsView.tsx` | Task 9: Giao diện Modal hiển thị thông tin bàn giao cố định (Read-only) và form bổ nhiệm | `cd Cloud-DMS-FE; npm run lint` | Typecheck TypeScript `tsc --noEmit` đạt 0 lỗi |

---

## 6. Dependencies & Execution Order

1. **Bước 1 (Domain & Entity Enhancement):**
   - Thêm thuộc tính `VacantLeadQuotaBytes` và `InterimHandoverFolderId` vào thực thể `Department.cs`.
   - Cập nhật DTO `DepartmentDto.cs` để trả về 2 trường này cho Frontend.
2. **Bước 2 (Đồng bộ hàm Offboard cũ):**
   - Cập nhật `OffboardDepartmentAdminCommandHandler.cs` (Kịch bản 2): Gán `department.VacantLeadQuotaBytes = reclaimedQuotaBytes;` và `department.InterimHandoverFolderId = handoverFolder.Id;` trước khi commit.
3. **Bước 3 (Backend Core Contracts):**
   - Tạo `AssignVacantDepartmentLeadCommand.cs`, `AssignVacantDepartmentLeadResultDto.cs` và `AssignVacantDepartmentLeadCommandValidator.cs` (không có trường `CustomQuotaBytes`).
4. **Bước 4 (Backend Handler Implementation):**
   - Xây dựng `AssignVacantDepartmentLeadCommandHandler.cs` thực thi bàn giao nguyên trạng trong giao dịch CSDL nguyên tử.
5. **Bước 5 (Backend API Controller):**
   - Khai báo endpoint `POST /api/tenant/{tenantId}/departments/{departmentId}/assign-lead` trong `DepartmentAdminsController.cs`.
6. **Bước 6 (Backend Unit Tests):**
   - Xây dựng bộ test toàn diện trong `AssignVacantDepartmentLeadCommandHandlerTests.cs` bao phủ tất cả các kịch bản BDD và mã lỗi EARS-01 đến EARS-15.
7. **Bước 7 (Frontend Integration):**
   - Bổ sung hàm API trong `tenantApi.ts` / `tenantQueries.ts`.
   - Tạo component Modal `AssignVacantDepartmentLeadModal.tsx` hiển thị thông tin bàn giao chỉ đọc (không có ô nhập quota).
   - Tích hợp nút bấm "Bổ nhiệm Lead" trên thẻ phòng ban khuyết trong `TenantDepartmentsView.tsx`.
8. **Bước 8 (End-to-End Verification):**
   - Chạy `dotnet test` cho backend và `npm run lint` cho frontend.

---

## 7. Technical Risks & Mitigations

| STT | Rủi ro Kỹ thuật | Mức độ | Hậu quả tiềm tàng | Giải pháp phòng ngừa & Kiểm soát |
| :--- | :--- | :--- | :--- | :--- |
| **1** | **Race Condition khi bổ nhiệm đồng thời** | Cao | Hai TenantAdmin hoặc hai tabs cùng bổ nhiệm Trưởng phòng cho một phòng ban khuyết dẫn đến tạo 2 Admin hoặc xung đột dữ liệu. | Đặt điều kiện kiểm tra nguyên tử trong transaction: truy vấn lại `Department` với khóa hoặc kiểm tra `AdminId == null || !Admin.IsActive`. Nếu đã có admin khác vừa được gán, rollback ngay và trả lỗi HTTP 400. |
| **2** | **Trần phòng ban bị thiếu hụt do TenantAdmin hạ trần trước đó** | Trung bình | Trong lúc phòng khuyết Lead, TenantAdmin đã chủ động hạ trần phòng ban (`StorageQuotaBytes`) xuống thấp hơn dung lượng cần bàn giao lại. | Trong thời gian khuyết Lead, quota nhân viên bị đóng băng (không ai chia thêm). Trước khi bàn giao, hệ thống chỉ cần kiểm tra: `department.StorageQuotaBytes` có đủ để hấp thụ `VacantLeadQuotaBytes` hay không. Nếu TenantAdmin lỡ hạ trần quá thấp, hệ thống báo lỗi yêu cầu nâng trần phòng ban trước (EARS-15). |
| **3** | **Sự cố gửi Email kích hoạt ngoài Transaction** | Trung bình | Transaction đã commit, tài khoản đã tạo nhưng gửi Gmail thất bại (lỗi mạng, rate limit). | Tách việc gửi email ra sau `transaction.CommitAsync()`. Nếu gửi mail thất bại, ghi log Warning chi tiết, không làm rollback dữ liệu; cung cấp cơ chế để TenantAdmin có thể bấm "Gửi lại email kích hoạt" (Resend Invitation). |
| **4** | **Cây thư mục bàn giao quá lớn gây Timeout** | Trung bình | Thư mục bàn giao chứa hàng nghìn file/subfolder gây chậm hoặc timeout transaction. | Sử dụng câu truy vấn phẳng (Flat Update) theo ID danh sách thay vì đệ quy từng node; thiết lập timeout hợp lý cho transaction (ví dụ: 60s). |

---

## 8. Clarifications & Architecture Decisions

### Q1: Phân định ranh giới Quota giữa TenantAdmin và DepartmentAdmin
- **Quyết định kiến trúc [ĐÃ THỐNG NHẤT 100%]**:
  1. **TenantAdmin chỉ bàn giao nguyên trạng:** Bổ nhiệm Trưởng phòng mới, chuyển giao Thư mục Bàn giao tạm giữ (`InterimHandoverFolderId`) và hoàn trả đúng hạn mức Quota cũ (`VacantLeadQuotaBytes`, ví dụ 50 GB).
  2. **Loại bỏ hoàn toàn ô nhập quota tay (`CustomQuotaBytes`):** TenantAdmin không có quyền can thiệp hay tự ý chỉnh sửa hạn mức cá nhân của Trưởng phòng mới.
  3. **Thẩm quyền của Trưởng phòng mới:** Sau khi nhận chức, việc Trưởng phòng mới muốn giữ nguyên 50 GB, hay tăng thêm từ quỹ phòng ban, hay chia bớt cho nhân viên hoàn toàn do Trưởng phòng mới chủ động thực hiện qua tính năng Quản lý Hạn mức phòng ban (`AllocateUserStorageQuota`).

### Q2: Vị trí đặt Thư mục Bàn giao sau khi Trưởng phòng mới tiếp quản
- **Quyết định kiến trúc [ĐÃ THỐNG NHẤT 100%]**:
  - Hệ thống chuyển `HandoverFolder.ParentFolderId = null` và gán `OwnerId = newAdmin.Id`.
  - Thư mục `[Bàn giao] ...` sẽ nằm ngay tại Thư mục gốc (Root) trong Drive cá nhân của Trưởng phòng mới để họ nhìn thấy ngay lập tức khi đăng nhập.

---

## 9. AI Recommendation và Human Final Review

### AI Recommendation
- **Methodology Profile:** `DETAILED`
- **Status:** `PENDING HUMAN REVIEW`
- **Đề xuất:** Kế hoạch kiến trúc `PLAN.md` (Version 1.2.0) đã hoàn thiện và chuẩn hóa 100% theo đúng ranh giới nghiệp vụ mà Human Reviewer yêu cầu:
  - Loại bỏ hoàn toàn sự can thiệp của TenantAdmin vào định mức Quota cá nhân (bỏ `CustomQuotaBytes`).
  - TenantAdmin chỉ thực hiện bàn giao nguyên trạng files, folders và đúng 50 GB hạn mức cũ được lưu vết trên `Department.VacantLeadQuotaBytes`.
  - Trưởng phòng mới toàn quyền quản trị và phân bổ lại Quota nội bộ sau khi tiếp quản vị trí.
- Kính trình Human Reviewer xem xét và phê duyệt `PLAN.md` (v1.2.0) để tiến hành lập `TASKS.md` (Pha 3).

### Human Final Review
- **Status:** `APPROVED`
- **Reviewer:** Authorized Human Reviewer (Project Owner)
- **Decision:** APPROVED
- **Reviewed At:** 2026-10-24
- **Notes / Adjustments:** Phê duyệt Kế hoạch Kiến trúc Version 1.2.0 của PLAN.md. Đồng ý ranh giới nghiệp vụ: TenantAdmin chỉ bàn giao nguyên trạng files/folders và Quota cũ từ VacantLeadQuotaBytes; Trưởng phòng mới tự quyết định hạn mức cá nhân sau khi nhận chức. Cho phép lập danh sách TASKS.md. 
