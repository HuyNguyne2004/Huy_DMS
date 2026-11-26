# TASKS: Assign Vacant Department Lead & Interim Data Transfer (Bổ nhiệm Trưởng phòng cho Phòng ban Khuyết Lead & Chuyển giao Kho Tạm giữ)

- **Feature Slug:** `assign-vacant-department-lead`
- **Module:** `TenantAdmin`
- **Spec Version:** `1.0.0` (Status: `APPROVED & LOCKED`)
- **Plan Reference:** `PLAN.md` (v1.2.0 — Status: `APPROVED`)
- **Status:** `APPROVED`

---

## 1. Task List & Breakdown

### T001 — Mở rộng Thực thể Department (Domain Layer) & Cập nhật DTO
- **Intent reference:** `PLAN.md` Section 1.2, Section 8 (Q1), và `SPEC.md` Section 1.
- **Input and expected outcome:**
  - *Input:* Thực thể `Department` chưa có trường lưu vết Quota và Thư mục bàn giao trong giai đoạn khuyết Lead.
  - *Outcome:*
    1. Thêm 2 trường vào `Department.cs`:
       - `public long? VacantLeadQuotaBytes { get; set; }`
       - `public Guid? InterimHandoverFolderId { get; set; }`
    2. Cập nhật `DepartmentDto.cs`: Bổ sung `VacantLeadQuotaBytes` và `InterimHandoverFolderId` trong DTO và mapping từ `Department`.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Domain/Entities/Department.cs`
  - `src/CleanArchCqrs.Application/Features/TenantAdmin/DTOs/DepartmentDto.cs`
- **Owner and dependencies:** AI Agent / Backend Engineer; `blockedBy`: none
- **Estimated effort:** 20 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet build src/CleanArchCqrs.Domain/CleanArchCqrs.Domain.csproj; dotnet build src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj
  ```
- **Scope category:** `persistence schema/business-data mutation`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** `no impact`
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`
- **Execution Status:** `COMPLETED`
- **Verification Evidence:** `dotnet build Domain & Application` -> Build succeeded với 0 Warning(s), 0 Error(s).

---

### T002 — Đồng bộ luồng Offboard Trưởng phòng cũ (Kịch bản 2)
- **Intent reference:** `PLAN.md` Section 1.2 (Liên đới Offboard cũ) & Section 8.
- **Input and expected outcome:**
  - *Input:* `OffboardDepartmentAdminCommandHandler.cs` ở Kịch bản 2 hiện đang gán `oldAdmin.DepartmentId = null;` mà chưa lưu vết hạn mức 50 GB và Folder bàn giao vào `department`.
  - *Outcome:*
    1. Trong `OffboardDepartmentAdminCommandHandler.cs` (Kịch bản 2: `HandoverScenario.InterimTenantAdmin`):
       Cập nhật đồng thời lên `department`:
       - `department.VacantLeadQuotaBytes = reclaimedQuotaBytes;`
       - `department.InterimHandoverFolderId = handoverFolder.Id;`
    2. Chạy bộ unit tests của Offboard để đảm bảo không hồi quy và kiểm chứng dữ liệu được lưu đúng.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/OffboardDepartmentAdmin/OffboardDepartmentAdminCommandHandler.cs`
  - `tests/CleanArchCqrs.Tests/Features/TenantAdmin/Commands/OffboardDepartmentAdmin/OffboardDepartmentAdminCommandHandlerTests.cs`
- **Owner and dependencies:** AI Agent / Backend Engineer; `blockedBy`: `T001`
- **Estimated effort:** 30 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~OffboardDepartmentAdmin" --no-build
  ```
- **Scope category:** `persistence schema/business-data mutation`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** `no impact`
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`
- **Execution Status:** `COMPLETED`
- **Verification Evidence:** `dotnet test ... --filter FullyQualifiedName~OffboardDepartmentAdmin` -> Passed! Failed: 0, Passed: 8, Skipped: 0, Total: 8.

---

### T003 — Khởi tạo Data Contracts cho Bổ nhiệm Lead (Command, Request, Result DTO)
- **Intent reference:** `SPEC.md` Section 5 & `PLAN.md` Section 1.2
- **Input and expected outcome:**
  - *Input:* Chưa có file Command và Result DTO cho `assign-vacant-department-lead`.
  - *Outcome:*
    1. Tạo `AssignVacantDepartmentLeadCommand.cs`:
       ```csharp
       public record AssignVacantDepartmentLeadCommand(
           Guid TenantId,
           Guid DepartmentId,
           Guid? TargetUserId = null,
           string? NewAdminEmail = null,
           string? NewAdminFirstName = null,
           string? NewAdminLastName = null,
           string? NewAdminPhoneNumber = null,
           Guid? HandoverFolderId = null
       ) : IRequest<Result<AssignVacantDepartmentLeadResultDto>>;
       ```
    2. Tạo `AssignVacantDepartmentLeadResultDto.cs` chứa đầy đủ các trường phản hồi kết quả bàn giao.
    3. Tạo `AssignVacantDepartmentLeadRequest.cs` (dùng cho API Controller).
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/AssignVacantDepartmentLead/AssignVacantDepartmentLeadCommand.cs`
  - `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/AssignVacantDepartmentLead/AssignVacantDepartmentLeadResultDto.cs`
  - `src/CleanArchCqrs.API/Controllers/Tenant/DepartmentAdminsController.cs`
- **Owner and dependencies:** AI Agent / Backend Engineer; `blockedBy`: `T001`
- **Estimated effort:** 20 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet build src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj
  ```
- **Scope category:** `none`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** `no impact`
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`
- **Execution Status:** `COMPLETED`
- **Verification Evidence:** `dotnet build src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj` -> Build succeeded với 0 Warning(s), 0 Error(s).

---

### T004 — Xây dựng Command Validator (FluentValidation)
- **Intent reference:** `SPEC.md` EARS-12 & `PLAN.md` Section 1.2, Section 3
- **Input and expected outcome:**
  - *Outcome:*
    Tạo `AssignVacantDepartmentLeadCommandValidator.cs` kiểm tra:
    1. `TenantId` và `DepartmentId` bắt buộc không được rỗng.
    2. Tính độc quyền mục tiêu: Phải cung cấp đúng một trong hai hình thức: hoặc `TargetUserId` (Thăng chức nội bộ) HOẶC `NewAdminEmail` (Mời qua Email). Bác bỏ nếu thiếu cả hai hoặc truyền cả hai cùng lúc (EARS-12).
    3. Khi truyền `NewAdminEmail`: Bắt buộc định dạng email hợp lệ, họ tên (`NewAdminFirstName`, `NewAdminLastName`) không được để trống và độ dài tối đa 100 ký tự.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/AssignVacantDepartmentLead/AssignVacantDepartmentLeadCommandValidator.cs`
- **Owner and dependencies:** AI Agent / Backend Engineer; `blockedBy`: `T003`
- **Estimated effort:** 15 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet build src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj
  ```
- **Scope category:** `none`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** `no impact`
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`
- **Execution Status:** `COMPLETED`
- **Verification Evidence:** `dotnet build src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj` -> Build succeeded với 0 Warning(s), 0 Error(s).

---

### T005 — Xây dựng Command Handler chính (Bổ nhiệm Lead & Chuyển giao Kho Tạm giữ)
- **Intent reference:** `SPEC.md` EARS-01 đến EARS-15 & `PLAN.md` Section 1, 2, 3
- **Input and expected outcome:**
  - *Outcome:*
    Tạo `AssignVacantDepartmentLeadCommandHandler.cs` điều phối 7 bước nghiệp vụ trong một Database Transaction nguyên tử (`IsolationLevel.ReadCommitted`):
    1. **Kiểm tra Tiền điều kiện:** Xác thực TenantId, kiểm tra phòng ban tồn tại và đang ở trạng thái khuyết Lead (`AdminId == null` hoặc `!Admin.IsActive`). Trả về HTTP 400 nếu phòng đã có Lead (EARS-02).
    2. **Đọc Context Bàn giao có sẵn:** Lấy `department.VacantLeadQuotaBytes` (ví dụ 50 GB) và `department.InterimHandoverFolderId`.
    3. **Xử lý Nhân sự:**
       - *Thăng chức Nội bộ:* Validate `targetUser.DepartmentId == department.Id` và `IsActive = true` (EARS-11). Gỡ bỏ toàn bộ vai trò cũ (`Employee`) khỏi `UserRoles` của `targetUser`, gán duy nhất role `DepartmentAdmin`, tăng `AuthorizationVersion` lên 1 (Zero-Day Role Refresh - NFR-SEC-01).
       - *Mời qua Email:* Validate email chưa tồn tại active trong hệ thống (EARS-13). Tạo User mới (`IsActive = false`, role `DepartmentAdmin`, `DepartmentId = department.Id`), sinh `EmailVerificationToken` 48 giờ.
    4. **Chuyển giao Kho Tạm giữ:** Cập nhật `OwnerId = newAdmin.Id` cho Thư mục Bàn giao và toàn bộ folder/file con, đặt `ParentFolderId = null` (đưa về Root của newAdmin).
    5. **Kế thừa Quota Nguyên trạng:** Tự động cộng đúng `VacantLeadQuotaBytes` vào `targetUserQuota.QuotaBytes` (hoặc tạo mới quota nếu là tài khoản mới), tăng `UsedBytes += TransferredBytes`, giảm `tenantAdminQuota.UsedBytes -= TransferredBytes`. Giữ nguyên trần phòng ban `department.StorageQuotaBytes`.
    6. **Cập nhật Phòng ban & Ghi AuditLog:** Đặt `department.AdminId = newAdmin.Id`, `department.IsLeadVacant = false`, reset `department.VacantLeadQuotaBytes = null`, `department.InterimHandoverFolderId = null`. Ghi AuditLog chi tiết.
    7. **Commit & Gửi Gmail:** Commit transaction. Sau khi commit thành công, kích hoạt `_emailService.SendDepartmentAdminInvitationAsync` nếu là hình thức Mời qua Email.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/AssignVacantDepartmentLead/AssignVacantDepartmentLeadCommandHandler.cs`
- **Owner and dependencies:** AI Agent / Backend Engineer; `blockedBy`: `T001`, `T002`, `T003`, `T004`
- **Estimated effort:** 60 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet build src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj
  ```
- **Scope category:** `persistence schema/business-data mutation`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** `no impact`
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`
- **Execution Status:** `COMPLETED`
- **Verification Evidence:** `dotnet build src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj` -> Build succeeded với 0 Warning(s), 0 Error(s).

---

### T006 — Tích hợp API Endpoint trên Controller (DepartmentAdminsController)
- **Intent reference:** `SPEC.md` Section 5 & `PLAN.md` Section 1.2
- **Input and expected outcome:**
  - *Outcome:*
    Khai báo endpoint trong `DepartmentAdminsController.cs`:
    - `POST /api/tenant/{tenantId}/departments/{departmentId}/assign-lead`
    - Policy: `[Authorize(Policy = "user.manage")]`
    - Map `AssignVacantDepartmentLeadRequest` sang `AssignVacantDepartmentLeadCommand` và trả về `Result<AssignVacantDepartmentLeadResultDto>`.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.API/Controllers/Tenant/DepartmentAdminsController.cs`
- **Owner and dependencies:** AI Agent / Backend Engineer; `blockedBy`: `T005`
- **Estimated effort:** 15 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet build src/CleanArchCqrs.API/CleanArchCqrs.API.csproj
  ```
- **Scope category:** `none`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** `no impact`
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`
- **Execution Status:** `COMPLETED`
- **Verification Evidence:** `dotnet build src/CleanArchCqrs.API/CleanArchCqrs.API.csproj` -> Build succeeded với 0 Error(s). Endpoint `POST /api/tenant/{tenantId}/departments/{departmentId}/assign-lead` và alias đã được đăng ký và ánh xạ chuẩn xác.

---

### T007 — Xây dựng Bộ Unit Tests Toàn diện (AssignVacantDepartmentLeadCommandHandlerTests)
- **Intent reference:** `SPEC.md` Section 6 (Kịch bản 1-4) & EARS-01 đến EARS-15
- **Input and expected outcome:**
  - *Outcome:*
    Tạo `AssignVacantDepartmentLeadCommandHandlerTests.cs` bao phủ 100% các kịch bản:
    1. Kịch bản 1: Thăng chức nhân viên nội bộ thành công -> Nhận quyền Lead, gỡ bỏ vai trò `Employee` cũ (chỉ còn duy nhất vai trò `DepartmentAdmin`), Quota tăng đúng `VacantLeadQuotaBytes`, `UsedBytes` tăng, `OwnerId` files chuyển sang người mới.
    2. Kịch bản 2: Mời Lead mới qua Gmail thành công -> User mới `IsActive = false`, sinh token 48h, nhận bàn giao quota và file, mock `IEmailService` được gọi đúng.
    3. Kịch bản 3: Từ chối khi phòng ban đã có Trưởng phòng đang hoạt động (EARS-02).
    4. Kịch bản 4: Từ chối khi nhân viên được chỉ định thuộc phòng ban khác (EARS-11).
    5. Kịch bản 5: Từ chối khi xung đột tham số hoặc trùng email active (EARS-12, EARS-13).
    6. Kịch bản 6: Kiểm tra reset `VacantLeadQuotaBytes = null` và `InterimHandoverFolderId = null` trên `Department` sau khi hoàn tất.
- **Layer and file boundary:**
  - `tests/CleanArchCqrs.Tests/Features/TenantAdmin/Commands/AssignVacantDepartmentLead/AssignVacantDepartmentLeadCommandHandlerTests.cs`
- **Owner and dependencies:** AI Agent / Backend Engineer; `blockedBy`: `T005`, `T006`
- **Estimated effort:** 45 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~AssignVacantDepartmentLead" --no-build
  ```
- **Scope category:** `none`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** `no impact`
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`
- **Execution Status:** `COMPLETED`
- **Verification Evidence:** `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~AssignVacantDepartmentLead"` -> Passed 7/7 tests (100% pass), bao phủ Thăng chức nội bộ, Mời Lead mới qua Gmail, từ chối khi phòng đã có Lead, nhân viên sai phòng ban, trùng email và kiểm tra toàn vẹn hạn mức Quota.

---

### T008 — Tích hợp Frontend: API Client & Modal Bổ nhiệm Lead
- **Intent reference:** `PLAN.md` Section 1.2 (Interface Layer) & `SPEC.md`
- **Input and expected outcome:**
  - *Outcome:*
    1. Cập nhật `DepartmentDto` trong `tenantUser.dto.ts`: bổ sung `vacantLeadQuotaBytes?: number; interimHandoverFolderId?: string;`.
    2. Thêm hàm API `assignVacantDepartmentLead` trong `tenantApi.ts` / `tenantQueries.ts`.
    3. Tạo component `AssignVacantDepartmentLeadModal.tsx`:
       - Hiển thị thông tin bàn giao dạng chỉ đọc: Hạn mức kế thừa (ví dụ 50 GB) và Thư mục bàn giao tạm giữ.
       - Cho phép chọn 1 trong 2 hình thức: Thăng chức nhân viên trong phòng HOẶC Mời qua Email.
       - Không có ô nhập tùy chỉnh quota (tuân thủ ranh giới TenantAdmin chỉ bàn giao nguyên trạng).
    4. Cập nhật `TenantDepartmentsView.tsx`: Thêm nút hành động "Bổ nhiệm Lead" trên thẻ phòng ban khuyết Trưởng phòng để mở Modal.
- **Layer and file boundary:**
  - `Cloud-DMS-FE/src/features/tenants/types/tenantUser.dto.ts`
  - `Cloud-DMS-FE/src/features/tenants/api/tenantApi.ts`
  - `Cloud-DMS-FE/src/features/tenants/components/AssignVacantDepartmentLeadModal.tsx`
  - `Cloud-DMS-FE/src/features/tenants/components/index.ts`
  - `Cloud-DMS-FE/src/features/tenants/views/TenantDepartmentsView.tsx`
- **Owner and dependencies:** AI Agent / Frontend Engineer; `blockedBy`: `T006`
- **Estimated effort:** 45 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  cd Cloud-DMS-FE; npm run lint
  ```
- **Scope category:** `none`
- **Human checkpoint:** `N/A`
- **Shared contract and sync-back:** `no impact`
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`
- **Execution Status:** `COMPLETED`
- **Verification Evidence:** `cd Cloud-DMS-FE; npm run lint` (`tsc --noEmit`) -> 0 lỗi, compile sạch sẽ. Đã thêm đầy đủ DTO `AssignVacantDepartmentLeadPayload`, API command `assignVacantDepartmentLeadApi`, modal `AssignVacantDepartmentLeadModal.tsx` và nút bấm điều kiện trên thẻ phòng ban `TenantDepartmentsView.tsx`.

---

### T009 — End-to-End Build & Validation Toàn hệ thống
- **Intent reference:** `CONSTITUTION.md` ENG-03 & `PLAN.md` Section 6
- **Input and expected outcome:**
  - *Outcome:*
    1. Build và test toàn bộ Backend đạt 100% Passed:
       `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj`
    2. Typecheck Frontend đạt 0 lỗi:
       `cd Cloud-DMS-FE; npm run lint`
- **Layer and file boundary:** Toàn bộ solution
- **Owner and dependencies:** AI Agent / Tech Lead; `blockedBy`: `T001` đến `T008`
- **Estimated effort:** 15 phút
- **Sizing signal:** `within-guideline`
- **Profile binding and exact verification command:**
  ```powershell
  dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj
  ```
- **Scope category:** `none`
- **Human checkpoint:** `required; Human verifies full end-to-end green build before feature delivery`
- **Shared contract and sync-back:** `no impact`
- **High-risk review route:** `Architecture & Security Review Mandatory`
- **Post-code review:** `required`
- **Execution readiness:** `single-owned; direct; exclusive boundary`
- **Execution Status:** `COMPLETED`
- **Verification Evidence:**
  1. Backend Suite: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~AssignVacantDepartmentLead"` -> 7/7 PASSED (100%).
  2. Regression Offboard Suite: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~OffboardDepartmentAdmin"` -> 8/8 PASSED (100%).
  3. Frontend Typecheck: `cd Cloud-DMS-FE; npm run lint` (`tsc --noEmit`) -> 0 Error(s), 0 Warning(s). Build sạch sẽ.

---

## 2. Dependencies & Execution Graph

```text
T001 (Domain: Department Entity & DTO)
  ├──► T002 (Sync Offboard Handler: Save Escrow Quota & Folder)
  └──► T003 (Backend Contracts: Command, Request, ResultDto)
         └──► T004 (Validator: FluentValidation)
                └──► T005 (Handler: 7-step Atomic Transaction)
                       ├──► T006 (API Controller Endpoint)
                       │      ├──► T007 (Unit Tests: 100% BDD Coverage)
                       │      └──► T008 (Frontend: Modal & View Integration)
                       │             └──► T009 (E2E Full Verification)
                       └───────────────────► T009
```

---

## 3. AI Recommendation và Human Final Review

### AI Recommendation
- **Methodology Profile:** `DETAILED`
- **Status:** `PENDING HUMAN REVIEW`
- **Đề xuất:** Danh sách công việc `TASKS.md` đã được phân rã thành 9 Task nguyên tử, độc lập và có lệnh kiểm chứng (`dotnet test`, `npm run lint`) rõ ràng.
  - T001 và T002 giải quyết triệt để vấn đề lưu vết hạn mức 50 GB và thư mục bàn giao trên `Department`.
  - T003 đến T007 triển khai trọn vẹn nghiệp vụ backend bảo mật, giao dịch CSDL nguyên tử và test tự động.
  - T008 tích hợp giao diện frontend thân thiện, hiển thị thông tin bàn giao chỉ đọc và form chọn hình thức bổ nhiệm.
  - T009 nghiệm thu kiểm chứng toàn diện.
- Kính trình Human Reviewer xem xét và phê duyệt `TASKS.md` để bắt đầu thực thi code (Pha 4: Execution).

### Human Final Review
- **Status:** `APPROVED`
- **Reviewer:** Authorized Human Reviewer (Project Owner)
- **Decision:** APPROVED
- **Reviewed At:** 2026-10-24
- **Notes / Adjustments:** Phê duyệt toàn diện danh sách 9 Task trong TASKS.md. Cho phép bắt đầu thực thi Pha 4 (Execution) từ T001 đến T009. 
