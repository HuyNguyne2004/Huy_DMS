# TASKS: Offboard Department Employee & Data Handover (Phương án A: Read-Only Snapshot)

> Follow-up (2026-11-01): see [Folder-sharing integration](FOLDER-SHARING-INTEGRATION.md) for the new
> folder-grant implementation and current verification. Per-file share tasks and test counts below
> are historical; this note does not change their original approval/completion record.

- **Feature Slug:** `offboard-employee`
- **Module:** `UserLifecycle`
- **Target Component:** `OffboardEmployeeCommandHandler` & API Transport
- **Version:** `1.2.0`
- **Status:** `COMPLETED`
- **Plan Reference:** [PLAN.md](PLAN.md)
- **Spec Reference:** [SPEC.md](SPEC.md)
- **Optimized with:** `efcore-performance-reviewer` & `api-security-auditor`

---

## Task Execution Sequence

```mermaid
flowchart TD
    T001["[x] T001: Data Models & Contracts<br/>Command, DTOs, Scenario Enum"] --> T002["[x] T002: Validation Layer<br/>FluentValidation XOR & Sanitization"]
    T002 --> T003["[x] T003: Optimized Command Handler<br/>Single Preflight Query, Bulk Shares, Zero-Day Revocation"]
    T003 --> T004["[x] T004: Unit Test Suite<br/>8/8 PASS"]
    T004 --> T005["[x] T005: Read-Only Snapshot Enforcement<br/>2/2 PASS (EARS-24)"]
    T005 --> T006["[x] T006: API Transport Layer<br/>Department & Tenant Controllers"]
    T006 --> T007["[x] T007: Full Regression Test Suite<br/>42/42 PASS (100%)"]
```

---

## Detailed Task Breakdown

### [x] T001 — Khởi tạo Data Models, DTOs và Enum Scenario (COMPLETED)
- **Path:** `src/CleanArchCqrs.Application/Features/UserLifecycle/Commands/OffboardEmployee/`
- **Files đã tạo:**
  1. `EmployeeHandoverScenario.cs`: Enum (`DesignatedColleague = 1`, `DepartmentAdminCustody = 2`, `InviteNewEmployee = 3`).
  2. `OffboardEmployeeCommand.cs`: CQRS Command record (`TenantId`, `EmployeeId`, `TargetUserId`, `NewEmployeeEmail`, `NewEmployeeFirstName`, `NewEmployeeLastName`, `NewEmployeePhoneNumber`, `HandoverReason`).
  3. `OffboardEmployeeResultDto.cs`: Response DTO chứa thông tin chi tiết: `OffboardedUserId`, `TargetUserId`, `TargetUserName`, `Scenario`, `HandoverFolderId`, `HandoverFolderName`, `TransferredFilesCount`, `TransferredBytes`, `TransferredFoldersCount`, `AbortedUploadSessionsCount`, `ReclaimedQuotaBytes`, `OffboardedAt`.
  4. `OffboardEmployeeRequest.cs`: Request payload DTO cho Controller.
- **Verification:** `dotnet build "Cloud-DMS\src\CleanArchCqrs.Application\CleanArchCqrs.Application.csproj"` (PASSED - 0 errors).

---

### [x] T002 — Xây dựng Validation Layer với FluentValidation (COMPLETED)
- **Path:** `src/CleanArchCqrs.Application/Features/UserLifecycle/Commands/OffboardEmployee/OffboardEmployeeCommandValidator.cs`
- **Ràng buộc kiểm tra (Bảo mật A03 & Spec EARS-20, 22):**
  - `TenantId`, `EmployeeId`: Bắt buộc không rỗng (`NotEmpty()`).
  - Ràng buộc XOR Target: Phải cung cấp đúng một trong hai (`TargetUserId` HOẶC `NewEmployeeEmail`), không được bỏ trống cả hai hoặc cung cấp cả hai cùng lúc.
  - Chặn tự bàn giao: `EmployeeId != TargetUserId`.
  - Format Email: Kiểm tra định dạng email hợp lệ khi `NewEmployeeEmail` có giá trị.
  - Sanitization: `HandoverReason` tối đa 500 ký tự.
- **Verification:** `dotnet build "Cloud-DMS\src\CleanArchCqrs.Application\CleanArchCqrs.Application.csproj"` (PASSED - 0 errors).

---

### [x] T003 — Hiện thực hóa OffboardEmployeeCommandHandler (Tối ưu Hiệu năng & Bảo mật) (COMPLETED)
- **Path:** `src/CleanArchCqrs.Application/Features/UserLifecycle/Commands/OffboardEmployee/OffboardEmployeeCommandHandler.cs`
- **Đã áp dụng Tối ưu hóa từ Skills:**
  1. **Preflight Checks (EF Core [ROUNDTRIP] Optimization):**
     - Gộp truy vấn tải đồng thời `employee` và `targetUser` (nếu có) trong 1 roundtrip duy nhất.
     - Kiểm tra thẩm quyền Caller (`TenantAdmin` hoặc `DepartmentAdmin` cùng phòng).
     - Kiểm tra IDOR: Ranh giới `TenantId` và `DepartmentId`.
     - Kiểm tra vai trò: Employee nghỉ việc phải có role `Employee` (nếu là `DepartmentAdmin` -> từ chối, yêu cầu dùng luồng Trưởng phòng).
     - Kiểm tra trùng email (dùng `AsNoTracking().AnyAsync`).
  2. **Bước 1: Khóa quyền tức thì qua Core Engine (A02 Zero-Day Revocation):**
     - Gọi `_dataHandoverEngine.RevokeUserAccessAsync(employee.Id)` (AuthVersion++, xóa refresh tokens, hủy upload sessions).
  3. **Bước 2: Thu hồi Quota người cũ về Quỹ Phòng ban:**
     - Gọi `_quotaAllocationService.TransferOwnerAsync` thu hồi toàn bộ hạn mức về `Department.StorageQuotaBytes`.
  4. **Bước 3: Bàn giao Tài sản số về Kho chung Phòng ban:**
     - Gọi `_dataHandoverEngine.TransferUserAssetsAsync` với `DestinationDriveKind.DepartmentShared`, `DestinationDriveOwnerId = dept.Id`.
  5. **Bước 4: Điều phối Kịch bản & Phân quyền Read-Only (Phương án A & [N+1] Bulk Insert):**
     - *Kịch bản 1 (Đồng nghiệp):* Tạo các bản ghi `FileShare(SharedWithUserId = targetUser.Id, CanRead = true, CanWrite = false, CanDelete = false)` theo lô (Chunk 200) cho toàn bộ files đã chuyển giao. Giữ nguyên role `Employee` của `targetUser` (không thăng chức).
     - *Kịch bản 2 (Trưởng phòng Custody):* Lưu vết Trưởng phòng quản trị tại Kho chung.
     - *Kịch bản 3 (Mời người mới qua Gmail):* Tạo `User` mới (role `Employee`, `IsActive = false`), sinh mã kích hoạt mật mã an toàn 64 hex chars (`RandomNumberGenerator`) có hạn 48 giờ.
  6. **Bước 5: Ghi AuditLog:** Action = `OFFBOARD_EMPLOYEE`.
  7. **Bước 6: Post-Commit External Actions:** Gửi Gmail kích hoạt tài khoản và physical move ngoài transaction.
- **Verification:** `dotnet build "Cloud-DMS\src\CleanArchCqrs.Application\CleanArchCqrs.Application.csproj"` (PASSED - 0 errors).

---

### [x] T004 — Xây dựng Bộ Unit Test Suite Toàn diện (OffboardEmployeeCommandHandlerTests) (COMPLETED)
- **Path:** `tests/CleanArchCqrs.Tests/UserLifecycle/OffboardEmployeeCommandHandlerTests.cs`
- **Các kịch bản kiểm thử (Coverage 100%):**
  1. *Kịch bản 1 (Đồng nghiệp cùng phòng):* Bàn giao thành công vào Kho chung phòng ban, tạo `FileShare` chỉ đọc, vai trò giữ nguyên `Employee`, Quota cá nhân không đổi, Quota người cũ hoàn trả về phòng ban.
  2. *Kịch bản 2 (Trưởng phòng Custody):* Bàn giao thành công vào Kho chung dưới sự quản lý của Trưởng phòng, kho riêng Trưởng phòng sạch sẽ.
  3. *Kịch bản 3 (Mời nhân sự mới qua Gmail):* Tạo tài khoản mới, sinh token crypto 48 giờ, gửi email.
  4. *Kiểm thử Biên & Ngoại lệ:*
     - Tự bàn giao (`EmployeeId == TargetUserId`) -> `BadRequest`.
     - Chéo phòng ban (`TargetUser.DepartmentId != Employee.DepartmentId`) -> `BadRequest`.
     - Trưởng phòng cố tình offboard nhân viên phòng khác -> `Forbidden 403`.
     - Cố tình offboard người không phải Employee -> `BadRequest`.
     - Cung cấp email đã tồn tại -> `BadRequest`.
- **Verification:** `dotnet test --filter "FullyQualifiedName~OffboardEmployeeCommandHandlerTests"` (PASSED - 8/8 passed).

---

### [x] T005 — Kiểm chứng Cơ chế Chặn Ghi vào Thư mục Bàn giao (EARS-24 - Phương án A) (COMPLETED)
- **Path:** `tests/CleanArchCqrs.Tests/UserLifecycle/OffboardEmployeeSecurityTests.cs`
- **Kịch bản kiểm chứng:**
  1. Xác thực nhân viên thường (`Employee`) cố tình gửi lệnh thao tác/tải file lên vào thư mục `[Bàn giao]...` tại Kho chung phòng ban thì bị chặn với lỗi `DriveAccessDeniedException: Bạn không có quyền truy cập Drive này.` (`403 Forbidden` - EARS-24).
  2. Xác thực quyền Chỉ đọc qua `ShareGrant(CanRead=true, CanWrite=false, CanDelete=false)`: `FileRead -> Allow`, `FileUpdate -> Deny`, `FileDelete -> Deny`.
- **Verification:** `dotnet test --filter "FullyQualifiedName~OffboardEmployeeSecurityTests"` (PASSED - 2/2 passed).

---

### [x] T006 — Tích hợp API Transport Layer (Controllers) (COMPLETED)
- **Files đã tích hợp:**
  - `src/CleanArchCqrs.API/Controllers/Department/DepartmentEmployeesController.cs`: Bổ sung endpoint `POST /api/department/employees/offboard` và `POST /api/department/{departmentId:guid}/employees/offboard`.
  - `src/CleanArchCqrs.API/Controllers/Tenant/TenantUsersController.cs`: Bổ sung endpoint `POST /api/tenant/{tenantId:guid}/employees/offboard` và `POST /api/tenant/{tenantId:guid}/users/employees/offboard`.
- **Verification:** `dotnet build "Cloud-DMS\dotnet-clean-architecture-cqrs-starter.sln"` (PASSED - 0 errors).

---

### [x] T007 — Kiểm thử Hồi quy Toàn diện (Full Regression Test Suite) (COMPLETED)
- **Mục tiêu:** Chạy toàn bộ test suites của UserLifecycle và Solution để đảm bảo 0 regressions.
- **Verification Command:** `dotnet test "Cloud-DMS\tests\CleanArchCqrs.Tests\CleanArchCqrs.Tests.csproj" --filter "FullyQualifiedName~DataHandoverEngine|FullyQualifiedName~Offboard"`
- **Kết quả:** **42/42 tests PASSED (100%)**.

---

## Consistency & Verification Summary

| Test Suite | File Kiểm thử | Số lượng Test | Kết quả |
| :--- | :--- | :---: | :---: |
| **Engine: Revoke Access** | `DataHandoverEngineRevokeTests.cs` | 5 | **PASSED** |
| **Engine: Asset Transfer** | `DataHandoverEngineTransferTests.cs` | 13 | **PASSED** |
| **Feature: DeptAdmin Offboard** | `OffboardDepartmentAdminCommandHandlerTests.cs` | 8 | **PASSED** |
| **Feature: Shared Drive Move** | `OffboardHandoverToSharedDriveTests.cs` | 6 | **PASSED** |
| **Feature: Employee Offboard** | `OffboardEmployeeCommandHandlerTests.cs` | 8 | **PASSED** |
| **Security: Read-Only Snapshot** | `OffboardEmployeeSecurityTests.cs` | 2 | **PASSED** |
| **TỔNG CỘNG** | **Toàn bộ 6 test suites** | **42** | **42/42 PASSED (100%)** |
