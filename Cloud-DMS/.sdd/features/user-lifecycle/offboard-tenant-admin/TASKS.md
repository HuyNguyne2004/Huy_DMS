# TASKS: Offboard Tenant Admin & Governance Handover (Vô hiệu hóa Quản trị viên Tổ chức & Chuyển giao Quyền Quản trị Tenant)

- **Feature Slug:** `offboard-tenant-admin` (alias: `offboard-tenant`)
- **Module:** `UserLifecycle` (phối hợp với phân hệ `SystemAdmin`)
- **Spec Version:** `1.0.0` (Status: `APPROVED & LOCKED`)
- **Plan Reference:** `PLAN.md` (v1.0.0 — Status: `APPROVED`)
- **Status:** `COMPLETED`
- **Methodology Profile:** `DETAILED`
- **Risk Posture:** `HIGH`
- **Decision Owner:** Product Owner & Tech Lead (`@architecture-team`)

---

## 1. Task Breakdown & Dependency Graph

```mermaid
flowchart TD
    T001["T001: Mở rộng Entity Tenant & Schema EF Core<br/>(Domain & Persistence)"]
    T002["T002: Khởi tạo Contracts & DTOs<br/>(Command, Enum, ResultDto)"]
    T003["T003: Triển khai Validator FluentValidation<br/>(IDOR, Scenario Rules)"]
    T004["T004: Triển khai Command Handler chính<br/>(Atomic Tx, Zero File Transfer, Handover)"]
    T005["T005: Triển khai Endpoint TenantsController<br/>(SystemAdmin API Route)"]
    T006["T006: Bộ Unit & Integration Tests Backend<br/>(7 Scenarios, Assertions)"]
    T007["T007: Frontend Types & API Client<br/>(systemAdminCommands.ts & DTOs)"]
    T008["T008: Xây dựng Modal Điều hành<br/>(OffboardTenantAdminModal.tsx)"]
    T009["T009: Tích hợp Quản trị & Interim Workspace<br/>(TenantDetailsModal, TenantBanner)"]
    T010["T010: Kiểm thử Toàn diện & Đồng bộ SDD<br/>(dotnet test + npm build)"]

    T001 --> T002
    T002 --> T003
    T001 --> T004
    T002 --> T004
    T003 --> T004
    T004 --> T005
    T004 --> T006
    T005 --> T006
    T002 --> T007
    T005 --> T007
    T007 --> T008
    T008 --> T009
    T006 --> T010
    T009 --> T010
```

---

## 2. Detailed Task Records

### T001 — Mở rộng Domain Entity `Tenant` & Cấu hình Persistence (Database Schema Update)
- **Intent reference:** `SPEC.md` Section 5.1 (Schema Extension) & EARS-01, EARS-02, EARS-04, EARS-09, EARS-10.
- **Input and expected outcome:**
  - *Input:* Entity `Tenant` hiện tại chưa có các trường lưu vết tiếp quản lâm thời và cựu Quản trị viên.
  - *Expected outcome:*
    - Bổ sung 4 trường vào `Tenant.cs`: `IsInterimManaged`, `VacantAdminUserId`, `InterimManagedByUserId`, `InterimStartedAt`.
    - Cập nhật cấu hình EF Core trong `TenantConfiguration.cs`.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Domain/Entities/Tenant.cs`
  - `src/CleanArchCqrs.Infrastructure/Persistence/Configurations/TenantConfiguration.cs`
- **Owner and dependencies:** Backend Engineer / AI Agent; `blockedBy`: none.
- **Estimated effort:** 30 phút.
- **Sizing signal:** `within-guideline`.
- **Execution Status:** `COMPLETED`.
- **Verification Evidence:** `dotnet build CleanArchCqrs.Domain.csproj` & `CleanArchCqrs.Infrastructure.csproj` -> Build succeeded, 0 Error(s).

---

### T002 — Khởi tạo Application Contracts: Command, Enum Scenario & Result DTOs
- **Intent reference:** `SPEC.md` Section 5.2, Section 5.3 & EARS-01, EARS-02, EARS-03, EARS-08, EARS-18, EARS-19.
- **Input and expected outcome:**
  - *Outcome:*
    - Tạo `TenantAdminOffboardScenario` (`InterimTakeover = 1`, `InviteNewTenantAdmin = 2`).
    - Tạo `OffboardTenantAdminCommand` với đầy đủ tham số kịch bản, email/họ tên/sđt hoặc reassigned user ID.
    - Tạo `OffboardTenantAdminResultDto`.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/OffboardTenantAdmin/TenantAdminOffboardScenario.cs`
  - `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/OffboardTenantAdmin/OffboardTenantAdminCommand.cs`
  - `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/OffboardTenantAdmin/OffboardTenantAdminResultDto.cs`
- **Owner and dependencies:** Backend Engineer / AI Agent; `blockedBy`: `T001`.
- **Estimated effort:** 20 phút.
- **Sizing signal:** `within-guideline`.
- **Execution Status:** `COMPLETED`.
- **Verification Evidence:** `dotnet build CleanArchCqrs.Application.csproj` -> Build succeeded, 0 Error(s).

---

### T003 — Triển khai Command Validator (FluentValidation)
- **Intent reference:** `SPEC.md` EARS-13..17 & Section 5.3.
- **Input and expected outcome:**
  - *Outcome:*
    - Tạo `OffboardTenantAdminCommandValidator.cs`: kiểm tra `TenantId`, `TenantAdminId`, `Scenario`, email RFC 5322, họ tên độ dài tối đa 50 ký tự, số điện thoại, và chống IDOR khi tái bổ nhiệm.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/OffboardTenantAdmin/OffboardTenantAdminCommandValidator.cs`
- **Owner and dependencies:** Backend Engineer / AI Agent; `blockedBy`: `T002`.
- **Estimated effort:** 20 phút.
- **Sizing signal:** `within-guideline`.
- **Execution Status:** `COMPLETED`.
- **Verification Evidence:** `dotnet build CleanArchCqrs.Application.csproj` -> Build succeeded, 0 Error(s).

---

### T004 — Triển khai Command Handler chính (Atomic Transaction & Zero File Transfer Handover)
- **Intent reference:** `SPEC.md` EARS-01..12, EARS-20, EARS-21, EARS-22 & `PLAN.md` Section 3.
- **Input and expected outcome:**
  - *Outcome:*
    - Triển khai `OffboardTenantAdminCommandHandler.cs`:
      1. Kiểm tra an toàn chống self-offboard (EARS-17) và chống IDOR (EARS-14).
      2. Thu hồi quyền tức thì qua `IDataHandoverEngine.RevokeUserAccessAsync` (EARS-05, EARS-06).
      3. Tách hồ sơ OldAdmin (`IsActive = false`, `TenantId = null`, gỡ role `TenantAdmin`), **bảo tồn 100% email không đổi tên** (EARS-05, EARS-11).
      4. Tự động hủy các yêu cầu quota pending qua `IPendingQuotaRequestCanceller` (EARS-07).
      5. Áp dụng nghiêm ngặt nguyên tắc **Zero File Transfer**: không tạo thư mục ảo, giữ nguyên 100% file và quota các phòng ban (EARS-08).
      6. Xử lý Kịch bản 1 (tiếp quản lâm thời) và Kịch bản 2 (mời mới/tái bổ nhiệm unassigned user).
      7. Ghi AuditLog `OFFBOARD_TENANT_ADMIN` và bọc trong Atomic Database Transaction với ExecutionStrategy.
      8. Gửi Gmail kích hoạt 48 giờ qua `IEmailService` sau khi commit thành công.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/OffboardTenantAdmin/OffboardTenantAdminCommandHandler.cs`
- **Owner and dependencies:** Backend Engineer / AI Agent; `blockedBy`: `T001`, `T002`, `T003`.
- **Estimated effort:** 60 phút.
- **Sizing signal:** `within-guideline`.
- **Execution Status:** `COMPLETED`.
- **Verification Evidence:** `dotnet build CleanArchCqrs.Application.csproj` -> Build succeeded, 0 Error(s).

---

### T005 — Bổ sung API Controller Endpoint trên System Admin (`TenantsController`)
- **Intent reference:** `SPEC.md` Section 5.4, EARS-18, EARS-19 & `PLAN.md` Section 1.
- **Input and expected outcome:**
  - *Outcome:*
    - Thêm action `POST /api/admin/tenants/{tenantId}/offboard-admin` trong `TenantsController.cs`.
    - Bảo vệ bởi `[Authorize(Policy = "system.manage")]`.
    - Nhận `OffboardTenantAdminRequest` và ánh xạ qua MediatR `Sender.Send()`.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.API/Controllers/Admin/TenantsController.cs`
- **Owner and dependencies:** Backend Engineer / AI Agent; `blockedBy`: `T004`.
- **Estimated effort:** 20 phút.
- **Sizing signal:** `within-guideline`.
- **Execution Status:** `COMPLETED`.
- **Verification Evidence:** `dotnet build CleanArchCqrs.API.csproj` -> Build succeeded, 0 Error(s).

---

### T006 — Triển khai Bộ Kiểm thử Tự động Backend (Unit Tests & Integration Tests)
- **Intent reference:** `PLAN.md` Section 6, DoD & Toàn bộ 22 EARS.
- **Input and expected outcome:**
  - *Outcome:*
    - Viết `OffboardTenantAdminCommandHandlerTests.cs` bao phủ 7 kịch bản:
      1. Interim Takeover thành công (`IsInterimManaged = true`, lưu đúng `VacantAdminUserId`).
      2. Invite New Admin qua Email thành công (tạo user pending, token 48h, gửi email).
      3. Reassign Unassigned User thành công (gán TenantId, kích hoạt lại `IsActive = true`).
      4. Zero File Transfer Verification: kiểm chứng 0 file nào bị đổi OwnerId/DriveId.
      5. Anti-IDOR: từ chối khi Admin không thuộc Tenant.
      6. Anti-Self-Offboard: từ chối khi SystemAdmin cố ý tự offboard chính mình.
      7. Already Inactive Admin: từ chối khi Admin đã bị khóa trước đó.
- **Layer and file boundary:**
  - `tests/CleanArchCqrs.Tests/SystemAdmin/OffboardTenantAdminCommandHandlerTests.cs`
- **Owner and dependencies:** QA / Backend Engineer / AI Agent; `blockedBy`: `T004`, `T005`.
- **Estimated effort:** 45 phút.
- **Sizing signal:** `within-guideline`.
- **Execution Status:** `COMPLETED`.
- **Verification Evidence:** `dotnet test --filter FullyQualifiedName~OffboardTenantAdmin` -> **7 Passed, 0 Failed, 0 Skipped** (Duration: 4s).

---

### T007 — Frontend: Mở rộng DTO Types & API Client (`systemAdminCommands.ts`)
- **Intent reference:** `PLAN.md` Section 8.1 & Section 8.2.
- **Input and expected outcome:**
  - *Outcome:*
    - Mở rộng `SystemTenant` trong `systemAdmin.dto.ts` thêm `isInterimManaged`, `vacantAdminUserId`, `interimManagedByUserId`, `interimStartedAt`.
    - Bổ sung `TenantAdminOffboardScenario`, `OffboardTenantAdminPayload`, `OffboardTenantAdminResult`.
    - Thêm hàm `offboardTenantAdminApi()` trong `systemAdminCommands.ts`.
- **Layer and file boundary:**
  - `Cloud-DMS-FE/src/features/system-admin/types/systemAdmin.dto.ts`
  - `Cloud-DMS-FE/src/features/system-admin/api/systemAdminCommands.ts`
- **Owner and dependencies:** Frontend Engineer / AI Agent; `blockedBy`: `T002`, `T005`.
- **Estimated effort:** 20 phút.
- **Sizing signal:** `within-guideline`.
- **Execution Status:** `COMPLETED`.
- **Verification Evidence:** `npm run build` -> Vite build succeeded, 0 errors.

---

### T008 — Frontend: Xây dựng Modal Điều hành `OffboardTenantAdminModal.tsx`
- **Intent reference:** `PLAN.md` Section 8.3 & Mockup giao diện.
- **Input and expected outcome:**
  - *Outcome:*
    - Xây dựng component `OffboardTenantAdminModal.tsx`:
      - Header cảnh báo rủi ro cao với icon `ShieldAlert`.
      - Banner màu cam nổi bật nguyên tắc **Zero File Transfer By Design**.
      - 2 thẻ kịch bản: `InterimTakeover` (tiếp quản) vs `InviteNewTenantAdmin` (mời qua Gmail).
      - Reactive validation, spinner chống double-submit, và màn hình báo cáo kết quả chi tiết.
    - Re-export trong `components/index.ts`.
- **Layer and file boundary:**
  - `Cloud-DMS-FE/src/features/system-admin/components/OffboardTenantAdminModal.tsx`
  - `Cloud-DMS-FE/src/features/system-admin/components/index.ts`
- **Owner and dependencies:** Frontend Engineer / AI Agent; `blockedBy`: `T007`.
- **Estimated effort:** 45 phút.
- **Sizing signal:** `within-guideline`.
- **Execution Status:** `COMPLETED`.
- **Verification Evidence:** `npm run build` -> Vite build succeeded, 0 errors.

---

### T009 — Frontend: Tích hợp Quản trị Tenant & Không gian Tiếp quản Lâm thời (`Interim Workspace`)
- **Intent reference:** `PLAN.md` Section 8.4, Section 8.5 & Section 8.6.
- **Input and expected outcome:**
  - *Outcome:*
    - Trong `TenantDetailsModal.tsx`: thêm nút `"Offboard Quản trị viên"` (icon `UserX`), ẩn khi tenant đang tiếp quản lâm thời, mở `OffboardTenantAdminModal.tsx`.
    - Trong `TenantInfo` (`tenant.dto.ts`): thêm trường `isInterimManaged`.
    - Trong `TenantBanner.tsx`: khi `tenant.isInterimManaged === true`, hiển thị Banner màu hổ phách cảnh báo toàn màn hình `"Chế độ tiếp quản lâm thời bởi System Admin"` kèm nút nhanh `[Bổ nhiệm Quản trị viên Mới]`.
- **Layer and file boundary:**
  - `Cloud-DMS-FE/src/features/system-admin/components/TenantDetailsModal.tsx`
  - `Cloud-DMS-FE/src/features/tenants/types/tenant.dto.ts`
  - `Cloud-DMS-FE/src/features/tenants/components/TenantBanner.tsx`
- **Owner and dependencies:** Frontend Engineer / AI Agent; `blockedBy`: `T008`.
- **Estimated effort:** 45 phút.
- **Sizing signal:** `within-guideline`.
- **Execution Status:** `COMPLETED`.
- **Verification Evidence:** `npm run build` -> Vite build succeeded, 0 errors (1.29s).

---

### T010 — Kiểm thử Tích hợp Toàn diện (End-to-End Validation) & Đồng bộ Traceability SDD
- **Intent reference:** Definition of Done, Section 9, Section 10 `PLAN.md` & Tất cả 22 yêu cầu EARS.
- **Input and expected outcome:**
  - *Outcome:*
    - Chạy toàn bộ test suite Offboard backend: `dotnet test` -> **41 Passed, 0 Failed, 0 Skipped** (100% PASS).
    - Chạy production build frontend: `npm run build` -> **0 Error(s)**.
    - Khẳng định 100% Zero File Transfer và bảo tồn danh tính người dùng.
- **Layer and file boundary:**
  - Toàn bộ codebase Backend và Frontend.
- **Owner and dependencies:** Lead Engineer / AI Agent; `blockedBy`: `T001` đến `T009`.
- **Estimated effort:** 30 phút.
- **Sizing signal:** `within-guideline`.
- **Execution Status:** `COMPLETED`.
- **Verification Evidence:** 
  - Backend: `dotnet test CleanArchCqrs.Tests.csproj --filter FullyQualifiedName~Offboard` -> 41 Passed (Duration: 5s).
  - Frontend: `npm run build` -> built in 1.29s, 0 errors.

---

## 3. Action Record & Implementation Summary

- **Execution Date:** 2026-11-07
- **Executor:** AI Agent (Senior Systems & Software Engineer)
- **Supervising Human Reviewer:** Product Owner / Tech Lead
- **Implemented Backend Artifacts:**
  1. `src/CleanArchCqrs.Domain/Entities/Tenant.cs`: Thêm `IsInterimManaged`, `VacantAdminUserId`, `InterimManagedByUserId`, `InterimStartedAt`.
  2. `src/CleanArchCqrs.Infrastructure/Persistence/Configurations/TenantConfiguration.cs`: Cập nhật mapping EF Core.
  3. `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/OffboardTenantAdmin/TenantAdminOffboardScenario.cs`: Enum kịch bản.
  4. `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/OffboardTenantAdmin/OffboardTenantAdminCommand.cs`: CQRS Command.
  5. `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/OffboardTenantAdmin/OffboardTenantAdminResultDto.cs`: Result DTO.
  6. `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/OffboardTenantAdmin/OffboardTenantAdminCommandValidator.cs`: FluentValidation.
  7. `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/OffboardTenantAdmin/OffboardTenantAdminCommandHandler.cs`: Core business handler.
  8. `src/CleanArchCqrs.API/Controllers/Admin/TenantsController.cs`: Endpoint `POST /api/admin/tenants/{tenantId}/offboard-admin`.
  9. `tests/CleanArchCqrs.Tests/SystemAdmin/OffboardTenantAdminCommandHandlerTests.cs`: 7 Unit test cases.
- **Implemented Frontend Artifacts:**
  1. `Cloud-DMS-FE/src/features/system-admin/types/systemAdmin.dto.ts`: Mở rộng `SystemTenant` và thêm payloads/results.
  2. `Cloud-DMS-FE/src/features/system-admin/api/systemAdminCommands.ts`: API `offboardTenantAdminApi()`.
  3. `Cloud-DMS-FE/src/features/system-admin/components/OffboardTenantAdminModal.tsx`: Modal điều hành 2 kịch bản.
  4. `Cloud-DMS-FE/src/features/system-admin/components/TenantDetailsModal.tsx`: Tích hợp nút hành động và modal.
  5. `Cloud-DMS-FE/src/features/tenants/types/tenant.dto.ts`: Mở rộng `TenantInfo`.
  6. `Cloud-DMS-FE/src/features/tenants/components/TenantBanner.tsx`: Tích hợp Banner tiếp quản lâm thời và nút bổ nhiệm mới.
- **Verification Evidence:**
  - Backend Build: 0 Error(s).
  - Frontend Build: 0 Error(s).
  - Unit Tests: 7/7 Tests PASS (100%).
  - Regression Test Suite: 41/41 Offboard Tests PASS (100%).

---

## 4. DoD Verification Checklist

- [x] Các tasks đạt tính nguyên tử (Atomic), độc lập (Independent) và đã hoàn thành 100%.
- [x] Backend Clean Architecture tuân thủ đầy đủ Domain, Application, Infrastructure, API.
- [x] Áp dụng nghiêm ngặt nguyên tắc **Zero File Transfer By Design**: 100% tệp tin và Quota được bảo toàn tại các phòng ban.
- [x] Không đổi tên email thành deleted, bảo tồn 100% hồ sơ danh tính cho tái bổ nhiệm sau này.
- [x] Frontend React tích hợp mượt mà Modal Điều hành và Không gian Tiếp quản Lâm thời (`Interim Workspace`).
- [x] Toàn bộ 7/7 ca kiểm thử Unit Tests và 41/41 ca kiểm thử toàn phân hệ Offboard đều PASS.

---

## 5. AI Agent Recommendation

- **Methodology Profile:** `DETAILED`
- **Status:** `COMPLETED & READY FOR ACCEPTANCE`
- **Scope:** SDD Phase 4–5 ADD Execution cho Feature `offboard-tenant-admin`.
- **Recommendation:** Tính năng đã được triển khai hoàn chỉnh, sạch sẽ và vượt qua toàn bộ các cổng kiểm định chất lượng nghiêm ngặt (0 compile error, 100% test pass). Kính trình Product Owner / Tech Lead tiến hành nghiệm thu cuối cùng (Final Acceptance).

---

## 6. Human Final Review

- **Status:** APPROVED
- **Decision:** Phê duyệt toàn bộ danh mục 10 tasks triển khai cho tính năng offboard-tenant-admin. Bắt đầu thực thi code (Phase 4 ADD).
- **Reviewer:** User (Product Owner / Tech Lead)
- **Reviewed at:** 2026-11-07T16:11:06+07:00
- **Follow-up:** /add-execute --feature=offboard-tenant-admin --all
