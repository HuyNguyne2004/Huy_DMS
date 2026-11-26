# TASKS: Offboard Department Admin & Data Transfer (Vô hiệu hóa Trưởng phòng & Chuyển giao Dữ liệu vào Kho Chung)

- **Feature Slug:** `offboard-department-admin`
- **Module:** `TenantAdmin`
- **Spec Version:** `1.4.0` (Status: `APPROVED`)
- **Plan Reference:** `PLAN.md` (v1.3.0 — Status: `APPROVED`)
- **Status:** `APPROVED`

---

## 1. Task List & Breakdown

### T001 — Khởi tạo Data Contracts (Command, Request Payload & Response Result DTO)
- **Intent reference:** Intent Packet & `SPEC.md` Section 5 (Data Model & Error Contract)
- **Input and expected outcome:**
  - *Input:* Hỗ trợ thuộc tính mời qua Email, thăng chức nội bộ và Tạm khuyết Lead tường minh qua `DepartmentAdminOffboardScenario`.
  - *Outcome:*
    1. Cập nhật `OffboardDepartmentAdminCommand`:
       ```csharp
       public enum DepartmentAdminOffboardScenario
       {
           InviteNewLead = 1,
           DesignatedEmployee = 2,
           InterimHold = 3
       }

       public record OffboardDepartmentAdminCommand(
           Guid TenantId,
           Guid DepartmentAdminId,
           Guid? TargetUserId = null,
           string? NewAdminEmail = null,
           string? NewAdminFirstName = null,
           string? NewAdminLastName = null,
           string? NewAdminPhoneNumber = null,
           string? HandoverReason = null,
           DepartmentAdminOffboardScenario? Scenario = null
       ) : IRequest<Result<OffboardDepartmentAdminResultDto>>;
       ```
    2. Cập nhật `OffboardDepartmentAdminRequest` trong tầng API tương ứng.
    3. `OffboardDepartmentAdminResultDto`: Hỗ trợ `Guid? TargetUserId` cho kịch bản InterimHold không chỉ định đích danh.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/OffboardDepartmentAdmin/OffboardDepartmentAdminCommand.cs`
  - `src/CleanArchCqrs.API/Controllers/Tenant/DepartmentAdminsController.cs`
- **Owner and dependencies:** AI Agent / Backend Engineer; `blockedBy`: none
- **Estimated effort:** 15 phút
- **Sizing signal:** `within-guideline`
- **Execution Status:** `COMPLETED`
- **Verification Evidence:** `dotnet build src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj` -> Build succeeded, 0 Error(s).

---

### T002 — Triển khai Command Validator (FluentValidation)
- **Intent reference:** `SPEC.md` EARS-13..19 & Section 5
- **Input and expected outcome:**
  - *Outcome:*
    Cập nhật `OffboardDepartmentAdminCommandValidator` kiểm tra:
    1. `TenantId`, `DepartmentAdminId` không được rỗng.
    2. Khi truyền `Scenario`: Validate đúng theo nhánh scenario (InviteNewLead, DesignatedEmployee, InterimHold). Nhánh InterimHold không bắt buộc `TargetUserId`.
    3. Khi không truyền `Scenario` (legacy fallback): Phải cung cấp đúng một trong hai: hoặc `TargetUserId` hoặc `NewAdminEmail`.
    4. Khi truyền `NewAdminEmail`: Bắt buộc đúng định dạng email, họ tên không được để trống.
    5. Khi truyền `TargetUserId`: Bắt buộc `TargetUserId != DepartmentAdminId`.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/OffboardDepartmentAdmin/OffboardDepartmentAdminCommandValidator.cs`
- **Owner and dependencies:** AI Agent / Backend Engineer; `blockedBy`: `T001`
- **Estimated effort:** 15 phút
- **Sizing signal:** `within-guideline`
- **Execution Status:** `COMPLETED`
- **Verification Evidence:** Build succeeded với 0 Error(s).

---

### T003 — Triển khai Command Handler chính (Hỗ trợ 3 Kịch bản Bàn giao & Gửi Gmail Lời mời)
- **Intent reference:** `SPEC.md` EARS-01..12, EARS-10a, EARS-10b & `PLAN.md` Section 3
- **Input and expected outcome:**
  - *Outcome:*
    Cập nhật `OffboardDepartmentAdminCommandHandler` thực hiện:
    1. Xác thực `OldAdmin`: Thuộc `TenantId`, đang hoạt động (`IsActive = true`), có vai trò `DepartmentAdmin`; từ chối nếu không tồn tại hoặc đã bị khóa trước đó theo EARS-14.
    2. Xác định kịch bản:
       - **Kịch bản 1 (Mời qua Email - InviteNewLead):** Khởi tạo entity `User` mới (`IsActive = false, EmailConfirmed = false`, role `DepartmentAdmin`, `DepartmentId = oldAdmin.DepartmentId`). Sinh `EmailVerificationToken` (thời hạn 48 giờ). Toàn bộ dữ liệu chuyển vào Kho chung phòng ban (`DriveKind.DepartmentShared`).
       - **Kịch bản 2 (Tạm khuyết Trưởng phòng - InterimHold):** Dữ liệu chuyển vào Kho chung phòng ban (`DriveKind.DepartmentShared`), lưu vết `InterimHandoverFolderId` trỏ tới thư mục bàn giao (`IsNewDepartmentLeadAssigned = false`). Không yêu cầu TenantAdmin phải gán cá nhân tiếp nhận.
       - **Kịch bản 3 (Chỉ định nhân viên cùng phòng - DesignatedEmployee):** Ràng buộc cùng phòng ban, thu hồi vai trò `Employee` cũ khỏi `UserRoles`, lập tức thăng chức lên duy nhất vai trò `DepartmentAdmin`, tăng `AuthorizationVersion`, dữ liệu chuyển vào Kho chung phòng ban (`IsNewDepartmentLeadAssigned = true`).
    3. Khóa và ngắt quyền tức thì `OldAdmin` (Zero-Day Revocation, abort uploads/reservations, gán `oldAdmin.DepartmentId = null`, và thu hồi role `DepartmentAdmin`).
    4. Chuyển giao Quota cá nhân sang Quota Kho chung phòng ban (`QuotaOwnerKind.DepartmentShared`) qua `IQuotaAllocationService.TransferOwnerAsync`.
    5. Commit Transaction CSDL nguyên tử.
    6. Sau khi commit thành công, với Kịch bản 1: Gửi Gmail mời kích hoạt qua `_emailService.SendDepartmentAdminInvitationAsync`.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/OffboardDepartmentAdmin/OffboardDepartmentAdminCommandHandler.cs`
- **Owner and dependencies:** AI Agent / Backend Engineer; `blockedBy`: `T001`, `T002`
- **Estimated effort:** 60 phút
- **Sizing signal:** `within-guideline`
- **Execution Status:** `COMPLETED`
- **Verification Evidence:** `dotnet build src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj` -> Build succeeded với 0 Error(s).

---

### T004 — Tích hợp API Endpoint trên Controller (DepartmentAdminsController)
- **Intent reference:** `SPEC.md` Section 5 & `PLAN.md` Section 1
- **Input and expected outcome:**
  - *Outcome:* Cập nhật action `OffboardDepartmentAdmin` tiếp nhận `Scenario` từ `OffboardDepartmentAdminRequest`, ánh xạ sang `DepartmentAdminOffboardScenario` enum và gửi xuống MediatR.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.API/Controllers/Tenant/DepartmentAdminsController.cs`
- **Execution Status:** `COMPLETED`
- **Verification Evidence:** Build succeeded với 0 Error(s).

---

### T005 — Đồng bộ Giao diện Modal Frontend (OffboardDepartmentAdminModal.tsx)
- **Intent reference:** `SPEC.md` v1.4.0 & Giao diện người dùng
- **Input and expected outcome:**
  - *Outcome:*
    1. Cập nhật thẻ Kịch bản 3 thành **"Tạm khuyết Trưởng phòng"** (Lưu trữ dữ liệu vào Kho chung phòng ban khi chưa có Lead mới).
    2. Thay thế dropdown chọn TenantAdmin bằng khối thông báo rõ ràng về việc tài sản số và Quota được chuyển an toàn vào **Kho dùng chung của Phòng ban (`DepartmentShared`)**.
    3. Gửi trường `scenario` (`'INVITE_EMAIL' | 'DESIGNATED_EMPLOYEE' | 'INTERIM_HOLD'`) trong payload API.
- **Layer and file boundary:**
  - `Cloud-DMS-FE/src/features/tenants/components/OffboardDepartmentAdminModal.tsx`
  - `Cloud-DMS-FE/src/features/tenants/api/tenantCommands.ts`
- **Execution Status:** `COMPLETED`
- **Verification Evidence:** `npm run build` -> Vite production build succeeded, 0 error(s).

---

### T006 — Đồng bộ Logic Kế nhiệm trong AssignVacantDepartmentLead
- **Intent reference:** `SPEC.md` v1.4.0 & Tính năng bổ nhiệm Lead khuyết
- **Input and expected outcome:**
  - *Outcome:* Trong `AssignVacantDepartmentLeadCommandHandler`, kiểm tra nếu `handoverFolder.DriveKind == DriveKind.DepartmentShared`, giữ nguyên vị trí trong Kho chung và bảo tồn `OwnerId` gốc của tác giả làm Audit Trail, chỉ reset trạng thái khuyết của Department.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/AssignVacantDepartmentLead/AssignVacantDepartmentLeadCommandHandler.cs`
- **Execution Status:** `COMPLETED`
- **Verification Evidence:** `dotnet build src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj` -> Build succeeded với 0 Error(s).

---

## 2. Action Record & Execution Summary

- **Execution Date:** 2026-10-30
- **Executor:** AI Agent (Senior Systems & Software Engineer)
- **Supervising Human Reviewer:** Authorized Human Reviewer (Project Owner)
- **Implemented Artifacts:**
  1. `OffboardDepartmentAdminCommand.cs` & `OffboardDepartmentAdminResultDto.cs`
  2. `OffboardDepartmentAdminCommandValidator.cs`
  3. `OffboardDepartmentAdminCommandHandler.cs`
  4. `DepartmentAdminsController.cs`
  5. `AssignVacantDepartmentLeadCommandHandler.cs`
  6. `OffboardDepartmentAdminModal.tsx` & `tenantCommands.ts` (Frontend)
  7. `OffboardDepartmentAdminCommandHandlerTests.cs` (Bổ sung test kịch bản `InterimHold` độc lập)
- **Verification Summary:**
  - Frontend Build: `npm run build` -> **0 Errors** (Built in 1.95s).
  - Backend Build: `dotnet build CleanArchCqrs.Application.csproj` -> **0 Errors**.

---

## 3. AI Recommendation và Human Final Review

### AI Recommendation
- **Methodology Profile:** `DETAILED`
- **Status:** `PENDING HUMAN REVIEW`
- **Đề xuất:** Hoàn thành đồng bộ toàn diện giữa Giao diện người dùng (FE), Backend Command Handler, API Request Contract và phân hệ Kế thừa Bổ nhiệm Lead:
  - Giao diện modal đã bỏ dropdown chọn TenantAdmin thừa thãi, mô tả chuẩn xác đích đến là Kho chung phòng ban.
  - Backend cung cấp enum kịch bản tường minh `DepartmentAdminOffboardScenario`.
  - Luồng bổ nhiệm Lead sau này không phá vỡ cấu trúc Kho chung phòng ban và bảo toàn 100% Audit Trail.
  - Kính trình Human Reviewer xem xét và phê duyệt nghiệm thu.

### Human Final Review
- **Status:** `APPROVED`
- **Reviewer:** Authorized Human Reviewer (Project Owner)
- **Decision:** APPROVED
- **Reviewed At:** 2026-10-30
- **Notes / Adjustments:** Phê duyệt nghiệm thu v1.4.0 đồng bộ toàn diện FE, BE và SDD.
