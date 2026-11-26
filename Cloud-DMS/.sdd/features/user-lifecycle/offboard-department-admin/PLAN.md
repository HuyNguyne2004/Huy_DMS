# PLAN: Offboard Department Admin & Data Transfer (Vô hiệu hóa Trưởng phòng & Bàn giao Kho chung)

- **Feature Slug:** `offboard-department-admin`
- **Module:** `UserLifecycle`
- **Spec Version:** `1.3.0` (Status: `APPROVED`)
- **Status:** `APPROVED`
- **Spec Depth Baseline:** `DETAILED`
- **Methodology Profile:**
  - Depth: `DETAILED`
  - Risk Posture: `HIGH` (Bảo mật tài khoản, quyền truy cập tài liệu mật, toàn vẹn Quota và dữ liệu số của tổ chức).
  - Review Route: `Architecture & Security Review Mandatory`

---

## 1. Architectural Approach

Áp dụng mô hình **Clean Architecture + CQRS** qua **MediatR** và **Entity Framework Core 8**, tích hợp với **Core Handover Engine** (`IDataHandoverEngine`), **Quota Allocation Engine** (`IQuotaAllocationService`), và **Storage Adapter Engine** (`IPhysicalMoveService`, `IStorageServiceFactory`):

### 1.1 Phân tầng Kiến trúc (Layered Architecture)
- **Domain Layer (`CleanArchCqrs.Domain`):**
  - Thực thể `User`: Tận dụng phương thức `Inactive()` và tăng `AuthorizationVersion` để phục vụ cơ chế Zero-Day Token Revocation. Đồng thời khởi tạo tài khoản mới ở trạng thái chờ kích hoạt (`IsActive = false`) cho Trưởng phòng mới bên ngoài.
  - Thực thể `Folder`: Khởi tạo Thư mục Bàn giao cô lập trong Kho dùng chung (`DriveKind.DepartmentShared`, `DriveOwnerId = deptId`), giữ nguyên `OwnerId = oldAdmin.Id` để bảo toàn lịch sử và liên kết cây thư mục cha-con (`ParentFolderId`).
  - Thực thể `FileEntry`: Chuyển không gian lưu trữ sang `DriveKind.DepartmentShared`, `DriveOwnerId = deptId`, `OwningDepartmentId = deptId`, giữ nguyên `OwnerId` gốc và bảo lưu các liên kết `FileShare`.
  - Thực thể `Department`: Quản lý kho dùng chung phòng ban (`SharedQuotaBytes`, `SharedUsedBytes`) và lưu vết `InterimHandoverFolderId` khi phòng ban tạm thời khuyết Trưởng phòng.
  - Thực thể `QuotaAllocation`: Chuyển quyền sở hữu hạn mức từ `QuotaOwnerKind.User` sang `QuotaOwnerKind.DepartmentShared`.
- **Application Layer (`CleanArchCqrs.Application`):**
  - `IDataHandoverEngine`: Thực thi dọn dẹp phiên, token, và thu hồi quyền hạn tức thì (`RevokeUserAccessAsync`).
  - `OffboardDepartmentAdminCommand`: Immutable record nhận `DepartmentAdminId`, và một trong hai hình thức: `TargetUserId` (Kịch bản 2 & 3) hoặc `NewAdminEmail` + họ tên (Kịch bản 1).
  - `OffboardDepartmentAdminCommandValidator`: FluentValidation kiểm tra độc quyền (chỉ chọn 1 trong 2 hình thức), định dạng Email, độ dài chuỗi và chống tự bàn giao.
  - `OffboardDepartmentAdminCommandHandler`: Điều phối toàn bộ quy trình nghiệp vụ trong một Database Transaction duy nhất (`Atomic Transaction`), tái sử dụng `IDataHandoverEngine.RevokeUserAccessAsync`, sau đó kích hoạt di chuyển vật lý và gửi Gmail.
- **Infrastructure Layer (`CleanArchCqrs.Infrastructure`):**
  - `DataHandoverEngine`: Triển khai phương thức revoke và dọn dẹp phiên an toàn.
  - `QuotaAllocationService`: Chuyển quyền sở hữu quota giữa các OwnerKind.
  - `PhysicalMoveService` & `StorageServiceFactory`: Di chuyển vật lý các node file/folder trên Storage Provider (Google Drive, S3, Local Disk) theo cơ chế best-effort ngoài transaction CSDL.
  - `EmailService`: Gửi Gmail mời kích hoạt tài khoản (`SendDepartmentAdminInvitationAsync`).
- **Interface Layer (`CleanArchCqrs.API`):**
  - `DepartmentAdminsController`: Endpoint `POST /api/tenant/{tenantId}/offboard-department-admin` (Policy: `user.manage` hoặc `department.manage`).

---

## 2. REQ-to-Component Mapping

| Requirement | Component | Layer | File Path | Trách nhiệm |
| :--- | :--- | :--- | :--- | :--- |
| **EARS-01, 02, 03, 04** | `DataHandoverEngine`, `OffboardDepartmentAdminCommandHandler` | Application / Infra | `src/CleanArchCqrs.Infrastructure/Services/DataHandoverEngine.cs` | Thu hồi quyền hạn tức thì, tăng version, xóa refresh tokens, hủy upload sessions và giải phóng quota reservations. |
| **EARS-05, 06** | `OffboardDepartmentAdminCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/OffboardDepartmentAdmin/OffboardDepartmentAdminCommandHandler.cs` | Tạo thư mục `[Bàn giao] {FullName} - {Date}` trong Kho chung (`DepartmentShared`), đổi `DriveKind` sang `DepartmentShared`, giữ nguyên `OwnerId`, gắn root folders/files vào thư mục bàn giao. |
| **EARS-07, 08** | `OffboardDepartmentAdminCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/OffboardDepartmentAdmin/OffboardDepartmentAdminCommandHandler.cs` | Bảo lưu các bản ghi `FileShare` nội bộ phòng ban; thu hồi quyền truy cập đối với các file người khác chia sẻ cho người nghỉ việc. |
| **EARS-09** | `QuotaAllocationService` | Application | `src/CleanArchCqrs.Application/Features/Quota/Allocation/QuotaAllocationService.cs` | Chuyển đổi toàn bộ hạn mức từ `User` sang `DepartmentShared` (`TransferOwnerAsync`), bảo toàn Zero Quota Leakage. |
| **EARS-10a** | `OffboardDepartmentAdminCommandHandler`, `IEmailService` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/OffboardDepartmentAdmin/OffboardDepartmentAdminCommandHandler.cs` | Khởi tạo tài khoản mới cho `NewAdminEmail` (role `DepartmentAdmin`, `IsActive = false`), gửi Gmail mời kích hoạt (Kịch bản 1). |
| **EARS-10b, 11** | `OffboardDepartmentAdminCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/OffboardDepartmentAdmin/OffboardDepartmentAdminCommandHandler.cs` | Thăng chức `DepartmentAdmin` cho nhân viên cùng phòng (Kịch bản 3); hoặc bảo lưu trọn vẹn 10GB định mức (`VacantLeadQuotaBytes`) khi tạm khuyết Lead (Kịch bản 2) để tự động chuyển sang cho Lead mới khi bổ nhiệm. |
| **EARS-12** | `OffboardDepartmentAdminCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/OffboardDepartmentAdmin/OffboardDepartmentAdminCommandHandler.cs` | Ghi bản ghi `AuditLog` chi tiết cho hành vi offboard và bàn giao dữ liệu. |
| **EARS-20** | `PhysicalMoveService`, `IStorageServiceFactory` | Infra / App | `src/CleanArchCqrs.Infrastructure/Services/PhysicalMoveService.cs` | Di chuyển vật lý các thư mục và file gốc trên Storage Provider ngoài transaction DB theo cơ chế best-effort. |
| **EARS-21** | `OffboardDepartmentAdminCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/OffboardDepartmentAdmin/OffboardDepartmentAdminCommandHandler.cs` | Ghi bản ghi `DocumentOutboxMessage` (`DocumentPermissionsChanged`) cho từng tệp tin được chuyển drive. |
| **EARS-22** | `OffboardDepartmentAdminCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/OffboardDepartmentAdmin/OffboardDepartmentAdminCommandHandler.cs` | Quét `.IgnoreQueryFilters()` để chuyển `DriveKind` cho cả các mục bị xóa mềm (`IsDeleted == true`), nhưng không re-parent. |
| **EARS-13..19** | `OffboardDepartmentAdminCommandValidator`, `OffboardDepartmentAdminCommandHandler` | Application | `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/OffboardDepartmentAdmin/OffboardDepartmentAdminCommandValidator.cs` | Bắt lỗi IDOR, tự bàn giao cho mình, tài khoản inactive, chỉ định nhân viên khác phòng, trùng email hoặc thiếu tham số. |

---

## 3. Consistency & Verification Summary

| Test Suite | File Path | Verification Command | Kết quả |
| :--- | :--- | :--- | :--- |
| **Suite 1** | `tests/CleanArchCqrs.Tests/TenantAdmin/OffboardDepartmentAdminCommandHandlerTests.cs` | `dotnet test --filter FullyQualifiedName~OffboardDepartmentAdminCommandHandlerTests` | **8/8 PASSED** |
| **Suite 2** | `tests/CleanArchCqrs.Tests/TenantAdmin/OffboardHandoverToSharedDriveTests.cs` | `dotnet test --filter FullyQualifiedName~OffboardHandoverToSharedDriveTests` | **6/6 PASSED** |
| **Suite 3** | `tests/CleanArchCqrs.Tests/UserLifecycle/DataHandoverEngineRevokeTests.cs` | `dotnet test --filter FullyQualifiedName~DataHandoverEngineRevokeTests` | **5/5 PASSED** |

---

## 4. AI Recommendation và Human Final Review

### AI Recommendation
- **Status:** `APPROVED`
- **Đề xuất:** Cập nhật PLAN.md lên Version 1.3.0, tích hợp Core Handover Engine (`IDataHandoverEngine`), Quota Allocation Engine (`IQuotaAllocationService`), và Storage Adapter Engine. Toàn bộ 19/19 unit tests đã được xác minh thành công.

### Human Final Review
- **Status:** `APPROVED`
- **Reviewer:** Authorized Human Reviewer (Project Owner)
- **Decision:** APPROVED
- **Reviewed At:** 2026-10-29T21:44:00+07:00
- **Notes / Adjustments:** Phê duyệt toàn diện SPEC và PLAN v1.3.0 cùng mã nguồn refactor hoàn tất.
