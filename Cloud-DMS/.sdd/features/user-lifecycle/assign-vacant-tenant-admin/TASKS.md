# TASKS: Assign Vacant Tenant Admin (Mời Quản trị viên Doanh nghiệp Mới cho Tổ chức Khuyết Admin)

- **Feature Slug:** `assign-vacant-tenant-admin`
- **Module:** `UserLifecycle` (phối hợp chặt chẽ với phân hệ `SystemAdmin`)
- **Spec Version:** `1.0.0` (Status: `APPROVED & LOCKED`)
- **Plan Reference:** `PLAN.md` (v1.0.0 — Status: `APPROVED`)
- **Status:** `APPROVED`
- **Methodology Profile:** `DETAILED`
- **Risk Posture:** `MEDIUM`
- **Decision Owner:** Product Owner & Tech Lead (`@architecture-team`)

---

## 1. Task Breakdown & Dependency Graph

```mermaid
flowchart TD
    T001["T001: Khởi tạo Contracts & DTOs cho Bổ nhiệm Quản trị viên Mới<br/>(Command, Validator, ResultDto)"]
    T002["T002: Khởi tạo Contracts cho Gửi lại lời mời & Hủy lời mời<br/>(Resend & Cancel Commands, DTOs)"]
    T003["T003: Triển khai Command Handler Mời Quản trị viên mới<br/>(Atomic Tx, Zero File Transfer, Send Gmail)"]
    T004["T004: Triển khai Command Handlers Gửi lại & Hủy lời mời<br/>(Token Regeneration, Invalidation, AuditLog)"]
    T005["T005: Mở rộng AcceptInvitationCommandHandler<br/>(Tự động giải phóng cờ IsInterimManaged của Tenant)"]
    T006["T006: Mở rộng Endpoints tại Controller (API Layer)<br/>(Assign, Resend, Cancel Endpoints với [Authorize])"]
    T007["T007: Bộ Unit Tests Backend Toàn diện<br/>(7 Test Scenarios cho toàn bộ nghiệp vụ)"]
    T008["T008: Frontend API Client & Types<br/>(systemAdminCommands.ts & SystemTenant Types)"]
    T009["T009: Xây dựng Modal Mời Quản trị viên mới<br/>(AssignTenantAdminModal.tsx)"]
    T010["T010: Tích hợp Giao diện Chi tiết Tenant<br/>(TenantDetailsModal.tsx: Banner, Nút Gửi lại & Hủy)"]
    T011["T011: Kiểm thử Toàn diện & Xác thực Gate<br/>(dotnet test + npm run build)"]

    T001 --> T003
    T002 --> T004
    T003 --> T006
    T004 --> T006
    T005 --> T006
    T003 --> T007
    T004 --> T007
    T005 --> T007
    T006 --> T007
    T001 --> T008
    T002 --> T008
    T006 --> T008
    T008 --> T009
    T009 --> T010
    T008 --> T010
    T007 --> T011
    T010 --> T011
```

---

## 2. Detailed Task Records

### T001 — Khởi tạo Contracts & DTOs cho Bổ nhiệm Quản trị viên Mới (`AssignVacantTenantAdmin`)
- **Intent reference:** `SPEC.md` Section 5.1 & EARS-01..07.
- **Input and expected outcome:**
  - *Input:* Chưa có Command, Validator và DTO cho nghiệp vụ mời Quản trị viên mới.
  - *Expected outcome:*
    - Tạo `AssignVacantTenantAdminCommand(TenantId, Email, FirstName, LastName, PhoneNumber, Note)`.
    - Tạo `AssignVacantTenantAdminCommandValidator`: kiểm tra bắt buộc các trường, định dạng email chuẩn RFC 5322, chặn email active trong hệ thống.
    - Tạo `AssignVacantTenantAdminResultDto`.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/AssignVacantTenantAdmin/AssignVacantTenantAdminCommand.cs`
  - `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/AssignVacantTenantAdmin/AssignVacantTenantAdminCommandValidator.cs`
  - `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/AssignVacantTenantAdmin/AssignVacantTenantAdminResultDto.cs`
- **Owner and dependencies:** Backend Engineer / AI Agent; `blockedBy`: none.
- **Estimated effort:** 25 phút.
- **Sizing signal:** `within-guideline`.
- **Profile binding and exact verification command:** `dotnet build src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj`.
- **Scope category:** `none`.
- **Human checkpoint:** N/A.
- **Execution readiness:** `single-owned; direct`.

---

### T002 — Khởi tạo Contracts cho Gửi lại Lời mời & Hủy Lời mời (`Resend` & `Cancel`)
- **Intent reference:** `SPEC.md` Section 5.2, EARS-10, EARS-12 & Q1 trong `PLAN.md`.
- **Input and expected outcome:**
  - *Input:* Chưa có Command và DTO cho thao tác gửi lại lời mời và hủy lời mời đang chờ.
  - *Expected outcome:*
    - Tạo `ResendVacantTenantAdminInvitationCommand(TenantId)` & `ResendVacantTenantAdminInvitationResultDto`.
    - Tạo `CancelVacantTenantAdminInvitationCommand(TenantId)` & `CancelVacantTenantAdminInvitationResultDto`.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/ResendVacantTenantAdminInvitation/ResendVacantTenantAdminInvitationCommand.cs`
  - `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/ResendVacantTenantAdminInvitation/ResendVacantTenantAdminInvitationResultDto.cs`
  - `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/CancelVacantTenantAdminInvitation/CancelVacantTenantAdminInvitationCommand.cs`
  - `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/CancelVacantTenantAdminInvitation/CancelVacantTenantAdminInvitationResultDto.cs`
- **Owner and dependencies:** Backend Engineer / AI Agent; `blockedBy`: none.
- **Estimated effort:** 20 phút.
- **Sizing signal:** `within-guideline`.
- **Profile binding and exact verification command:** `dotnet build src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj`.
- **Scope category:** `none`.
- **Human checkpoint:** N/A.
- **Execution readiness:** `single-owned; direct`.

---

### T003 — Triển khai Command Handler chính (`AssignVacantTenantAdminCommandHandler`)
- **Intent reference:** `SPEC.md` EARS-01..12, EARS-16..18 & `PLAN.md` Section 1.1 B.
- **Input and expected outcome:**
  - *Input:* Có command và validator từ T001.
  - *Expected outcome:*
    - Triển khai `AssignVacantTenantAdminCommandHandler`:
      1. Kiểm tra quyền `SystemAdmin` của caller qua `ICurrentUserService`.
      2. Kiểm tra `Tenant` tồn tại và đang ở trạng thái khuyết Admin (`IsInterimManaged == true` hoặc chưa có Admin active).
      3. Kiểm tra email người mới: nếu trùng tài khoản active -> Báo lỗi `400 BadRequest`.
      4. Xử lý tài khoản người mới: nếu trùng tài khoản tự do (unassigned / inactive) -> Tái sử dụng bản ghi, gán `TenantId = tenant.Id`, gán role `TenantAdmin`; nếu chưa có -> Tạo mới `User` (`IsActive = false`, `TenantId = tenant.Id`, `Role = TenantAdmin`, `Quota = 0`).
      5. Bọc trong Database Transaction nguyên tử (`ExecutionStrategy.ExecuteAsync`).
      6. Sinh mã token an toàn 64 ký tự (hạn 48 giờ) lưu vào `EmailVerificationTokens`.
      7. Ghi `AuditLog` loại `INVITE_VACANT_TENANT_ADMIN`.
      8. Commit CSDL thành công.
      9. Gọi gửi Gmail mời kích hoạt qua `_emailService.SendTenantAdminInvitationAsync` ngoài transaction (bọc trong `try/catch` có logging cảnh báo, không làm rollback CSDL nếu mạng SMTP gián đoạn).
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/AssignVacantTenantAdmin/AssignVacantTenantAdminCommandHandler.cs`
- **Owner and dependencies:** Backend Engineer / AI Agent; `blockedBy`: `T001`.
- **Estimated effort:** 50 phút.
- **Sizing signal:** `within-guideline`.
- **Profile binding and exact verification command:** `dotnet build src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj`.
- **Scope category:** `Business-data mutation` & `Identity Provisioning`.
- **Human checkpoint:** `MANDATORY`.
- **Execution readiness:** `single-owned; direct`.

---

### T004 — Triển khai Handlers cho Gửi lại Lời mời & Hủy Lời mời
- **Intent reference:** `SPEC.md` EARS-10, EARS-12 & `PLAN.md` Section 1.1 B.
- **Input and expected outcome:**
  - *Input:* Có commands từ T002.
  - *Expected outcome:*
    - `ResendVacantTenantAdminInvitationCommandHandler`:
      * Tìm token pending gần nhất của Tenant.
      * Vô hiệu hóa token cũ, sinh token 64 ký tự mới (hạn 48 giờ tính từ lúc bấm).
      * Gửi lại Gmail qua `_emailService.SendTenantAdminInvitationAsync`.
      * Ghi `AuditLog` loại `RESEND_VACANT_TENANT_ADMIN_INVITATION`.
    - `CancelVacantTenantAdminInvitationCommandHandler`:
      * Tìm lời mời pending và tài khoản người dùng tương ứng.
      * **Cơ chế Dọn dẹp Thông minh (Smart Cleanup):**
        + Nếu tài khoản là tài khoản mới toanh chưa từng kích hoạt (`LastLoginAt == null`, `EmailConfirmed == false` - trường hợp gửi nhầm cho người ngoài): **XÓA HẲN 100% (Hard-Delete)** bản ghi `User` và các token, role liên quan khỏi CSDL để dọn sạch hoàn toàn rác, không lưu email người lạ trong hệ thống.
        + Nếu tài khoản là cựu nhân sự đã có từ trước: Hủy token (`IsUsed = true`), gỡ `TenantId = null`, bảo tồn danh tính cũ.
      * Ghi `AuditLog` loại `CANCEL_VACANT_TENANT_ADMIN_INVITATION`.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/ResendVacantTenantAdminInvitation/ResendVacantTenantAdminInvitationCommandHandler.cs`
  - `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/CancelVacantTenantAdminInvitation/CancelVacantTenantAdminInvitationCommandHandler.cs`
- **Owner and dependencies:** Backend Engineer / AI Agent; `blockedBy`: `T002`, `T003`.
- **Estimated effort:** 40 phút.
- **Sizing signal:** `within-guideline`.
- **Profile binding and exact verification command:** `dotnet build src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj`.
- **Scope category:** `Security Token Refresh & Revocation`.
- **Human checkpoint:** N/A.
- **Execution readiness:** `single-owned; direct`.

---

### T005 — Mở rộng `AcceptInvitationCommandHandler` Tự động Giải phóng Tenant
- **Intent reference:** `SPEC.md` EARS-14, EARS-15, EARS-19 & `PLAN.md` Section 1.1 B.
- **Input and expected outcome:**
  - *Input:* `AcceptInvitationCommandHandler.cs` hiện tại đã xử lý kích hoạt tài khoản nhưng chưa giải phóng cờ `IsInterimManaged` của Tenant khi TenantAdmin được mời kích hoạt.
  - *Expected outcome:*
    - Khi người dùng hoàn tất kích hoạt và đặt mật khẩu, nếu `user.Tenant != null && user.Tenant.IsInterimManaged`:
      * Đặt `tenant.IsInterimManaged = false`, `tenant.VacantAdminUserId = null`, `tenant.InterimManagedByUserId = null`, `tenant.InterimStartedAt = null`.
      * Ghi `AuditLog` loại `ASSIGN_VACANT_TENANT_ADMIN_ACTIVATED`.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Users/Commands/AcceptInvitation/AcceptInvitationCommand.cs`
- **Owner and dependencies:** Backend Engineer / AI Agent; `blockedBy`: none.
- **Estimated effort:** 25 phút.
- **Sizing signal:** `within-guideline`.
- **Profile binding and exact verification command:** `dotnet build src/CleanArchCqrs.Application/CleanArchCqrs.Application.csproj`.
- **Scope category:** `Governance State Change`.
- **Human checkpoint:** `MANDATORY`.
- **Execution readiness:** `single-owned; direct`.

---

### T006 — Mở rộng Endpoints tại Controller (API Layer)
- **Intent reference:** `SPEC.md` Section 5.2 & `PLAN.md` Section 1.1 D.
- **Input and expected outcome:**
  - *Input:* Các handlers T003, T004 đã hoàn thành.
  - *Expected outcome:*
    - Thêm 3 endpoints trong `TenantsController.cs`:
      1. `POST /api/admin/tenants/{tenantId}/assign-admin`
      2. `POST /api/admin/tenants/{tenantId}/resend-admin-invitation`
      3. `POST /api/admin/tenants/{tenantId}/cancel-admin-invitation`
    - Cả 3 endpoint đều có attribute `[Authorize(Roles = "SystemAdmin")]`.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.API/Controllers/TenantsController.cs` (hoặc `AdminTenantsController.cs`)
- **Owner and dependencies:** Backend Engineer / AI Agent; `blockedBy`: `T003`, `T004`.
- **Estimated effort:** 20 phút.
- **Sizing signal:** `within-guideline`.
- **Profile binding and exact verification command:** `dotnet build src/CleanArchCqrs.API/CleanArchCqrs.API.csproj`.
- **Scope category:** `none`.
- **Human checkpoint:** N/A.
- **Execution readiness:** `single-owned; direct`.

---

### T007 — Xây dựng Bộ Unit Tests Backend Toàn diện
- **Intent reference:** `SPEC.md` Section 7 (Acceptance Criteria 1..7).
- **Input and expected outcome:**
  - *Input:* Các Handlers T003, T004, T005 đã triển khai.
  - *Expected outcome:*
    - Tạo `AssignVacantTenantAdminCommandHandlerTests.cs` kiểm thử đầy đủ:
      1. Mời thành công với email mới toanh -> tạo user pending, token 64 ký tự 48h, gọi Gmail.
      2. Mời thành công với email cựu nhân sự cũ -> tái sử dụng bản ghi, gán TenantId mới.
      3. Chặn đứng khi email đã thuộc tài khoản `IsActive = true`.
      4. Chặn đứng khi caller không phải `SystemAdmin`.
      5. Gửi lại lời mời (`Resend`) -> vô hiệu token cũ, gia hạn token mới 48h.
      6. Hủy lời mời (`Cancel`) -> Xóa hẳn bản ghi user nếu gửi nhầm người ngoài, hoặc gỡ TenantId nếu là cựu nhân sự cũ.
      7. `AcceptInvitation` thành công -> tự động giải phóng cờ `IsInterimManaged = false`.
- **Layer and file boundary:**
  - `tests/CleanArchCqrs.Tests/SystemAdmin/AssignVacantTenantAdminCommandHandlerTests.cs`
- **Owner and dependencies:** QA / Backend Engineer / AI Agent; `blockedBy`: `T003`, `T004`, `T005`, `T006`.
- **Estimated effort:** 45 phút.
- **Sizing signal:** `within-guideline`.
- **Profile binding and exact verification command:** `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~AssignVacantTenantAdmin" --no-build`.
- **Scope category:** `none`.
- **Human checkpoint:** N/A.
- **Execution readiness:** `single-owned; direct`.

---

### T008 — Cập nhật Frontend API Client & TypeScript Types
- **Intent reference:** `SPEC.md` Section 5.2 & `PLAN.md` Section 1.1 E.
- **Input and expected outcome:**
  - *Input:* Đã có endpoint backend từ T006.
  - *Expected outcome:*
    - Thêm types: `AssignTenantAdminPayload`, `AssignTenantAdminResultDto`.
    - Thêm 3 hàm API trong `systemAdminCommands.ts`:
      * `assignVacantTenantAdminApi(tenantId: string, payload: AssignTenantAdminPayload)`
      * `resendVacantTenantAdminInvitationApi(tenantId: string)`
      * `cancelVacantTenantAdminInvitationApi(tenantId: string)`
- **Layer and file boundary:**
  - `Cloud-DMS-FE/src/features/system-admin/types/index.ts`
  - `Cloud-DMS-FE/src/features/system-admin/api/systemAdminCommands.ts`
- **Owner and dependencies:** Frontend Engineer / AI Agent; `blockedBy`: `T006`.
- **Estimated effort:** 20 phút.
- **Sizing signal:** `within-guideline`.
- **Profile binding and exact verification command:** `npm run build` (trong thư mục `Cloud-DMS-FE`).
- **Scope category:** `none`.
- **Human checkpoint:** N/A.
- **Execution readiness:** `single-owned; direct`.

---

### T009 — Xây dựng Modal Mời Quản trị viên Mới (`AssignTenantAdminModal.tsx`)
- **Intent reference:** `SPEC.md` Section 1.2, 5.2 & `PLAN.md` Section 1.1 E.
- **Input and expected outcome:**
  - *Input:* Có API client từ T008.
  - *Expected outcome:*
    - Tạo `AssignTenantAdminModal.tsx`:
      * Header cảnh báo: "Bổ nhiệm Quản trị viên Doanh nghiệp Mới".
      * Banner kiến trúc: **Zero File Transfer by Design**, **Zero Quota Leakage**, **Zero Secret Policy**.
      * Form nhập: Họ & Tên đệm (bắt buộc), Tên (bắt buộc), Email kích hoạt (bắt buộc), Số điện thoại (tùy chọn), Ghi chú.
      * Xử lý loading spinner, bắt lỗi email trùng hoặc lỗi validation từ backend.
      * Nút "Gửi Lời Mời & Chuyển giao", "Hủy".
- **Layer and file boundary:**
  - `Cloud-DMS-FE/src/features/system-admin/components/AssignTenantAdminModal.tsx`
- **Owner and dependencies:** Frontend Engineer / AI Agent; `blockedBy`: `T008`.
- **Estimated effort:** 45 phút.
- **Sizing signal:** `within-guideline`.
- **Profile binding and exact verification command:** `npm run build` (trong thư mục `Cloud-DMS-FE`).
- **Scope category:** `none`.
- **Human checkpoint:** N/A.
- **Execution readiness:** `single-owned; direct`.

---

### T010 — Tích hợp Giao diện Chi tiết Tenant (`TenantDetailsModal.tsx`)
- **Intent reference:** `SPEC.md` Section 1.2 & UI/UX Design trong `PLAN.md`.
- **Input and expected outcome:**
  - *Input:* Modal T009 và API client T008 đã sẵn sàng.
  - *Expected outcome:*
    - Trong `TenantDetailsModal.tsx`, khi `tenant.isInterimManaged === true`:
      * **Trường hợp 1 (Chưa có lời mời pending):** Hiển thị Banner cam cảnh báo tiếp quản lâm thời kèm nút: **"✉️ Mời Quản trị viên mới qua Email"** (click mở `AssignTenantAdminModal`).
      * **Trường hợp 2 (Đang có lời mời pending):** Hiển thị Card thông tin màu xanh dương: *"Đang chờ Quản trị viên mới kích hoạt email ({email}) - Hết hạn trong {thời gian}"* kèm 2 nút bấm: **"🔄 Gửi lại lời mời"** và **"❌ Hủy lời mời"**.
- **Layer and file boundary:**
  - `Cloud-DMS-FE/src/features/system-admin/components/TenantDetailsModal.tsx`
- **Owner and dependencies:** Frontend Engineer / AI Agent; `blockedBy`: `T009`.
- **Estimated effort:** 40 phút.
- **Sizing signal:** `within-guideline`.
- **Profile binding and exact verification command:** `npm run build` (trong thư mục `Cloud-DMS-FE`).
- **Scope category:** `none`.
- **Human checkpoint:** N/A.
- **Execution readiness:** `single-owned; direct`.

---

### T011 — Kiểm thử Toàn diện & Xác thực Gate Cuối cùng (E2E Verification)
- **Intent reference:** Toàn bộ `SPEC.md` và `PLAN.md`.
- **Input and expected outcome:**
  - *Input:* Toàn bộ code Backend và Frontend đã hoàn tất.
  - *Expected outcome:*
    - Chạy toàn bộ test Backend: `dotnet test` -> Toàn bộ test của `AssignVacantTenantAdmin` và `OffboardTenantAdmin` đều PASS 100%.
    - Chạy build Frontend: `npm run build` -> Exit code 0, không có lỗi TypeScript hay cú pháp.
- **Layer and file boundary:**
  - Toàn bộ repository.
- **Owner and dependencies:** QA / Lead Engineer / AI Agent; `blockedBy`: `T007`, `T010`.
- **Estimated effort:** 30 phút.
- **Sizing signal:** `within-guideline`.
- **Profile binding and exact verification command:**
  1. `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~AssignVacantTenantAdmin" --no-build`
  2. `cd Cloud-DMS-FE && npm run build`
- **Scope category:** `none`.
- **Human checkpoint:** `MANDATORY`.
- **Execution readiness:** `single-owned; direct`.

---

## AI Agent Recommendation

- **Status:** PENDING HUMAN REVIEW
- **Scope:** SDD Phase 3 Task Decomposition cho Feature `assign-vacant-tenant-admin` (`.sdd/features/user-lifecycle/assign-vacant-tenant-admin/TASKS.md`).
- **Recommendation:** Phê duyệt danh sách 11 nhiệm vụ phân rã chi tiết (T001 đến T011). Mọi task đều có ranh giới rõ ràng (Layer & File Boundary), lệnh kiểm chứng chính xác (`dotnet test`, `npm run build`), phụ thuộc chặt chẽ (`blockedBy`), và tuân thủ tuyệt đối nguyên tắc Zero File Transfer & Zero Quota Leakage. Sau khi phê duyệt, chuyển sang thực thi `/add-execute`.
- **Evidence:** 
  - Kế thừa 100% các thành phần kiến trúc từ `PLAN.md` và yêu cầu từ `SPEC.md`.
  - Phân tách rõ ràng giữa Backend (T001 - T007) và Frontend (T008 - T010), khép lại bằng Verification Gate (T011).
- **Risks and assumptions:** 
  - Không có rủi ro về overlap ranh giới; các task Backend độc lập có thể triển khai tuần tự theo đúng dependency graph.
- **Required human decision:** Human reviewer phê duyệt nội dung TASKS.md để chính thức bắt đầu thực thi code (Pha 4: Execution).

---

## Human Final Review

- **Status:** APPROVED
- **Decision:** Phê duyệt toàn bộ 11 nhiệm vụ trong TASKS.md cho tính năng Assign Vacant Tenant Admin, đồng ý bắt đầu thực thi code (Pha 4: Execution).
- **Reviewer:** User (Product Owner / Tech Lead)
- **Reviewed at:** 2026-11-09T00:02:07+07:00
- **Follow-up:** Bắt đầu thực thi mã nguồn theo kế hoạch nhiệm vụ đã duyệt (T001 -> T011).

---

## 3. Execution Summary & Verification Evidence

- **Trạng thái thực thi:** `100% HOÀN TẤT (11/11 TASKS COMPLETED)`
- **Thời gian hoàn thành:** 2026-11-09
- **Bằng chứng kiểm định (Verification Evidence):**
  1. **Backend Verification:**
     - Lệnh chạy: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~AssignVacantTenantAdmin | FullyQualifiedName~OffboardTenantAdmin"`
     - Kết quả: **`Passed! - Failed: 0, Passed: 14, Skipped: 0, Total: 14, Duration: 4 s`**
     - Đã kiểm chứng 100% các kịch bản:
       - Mời admin mới với email mới -> Tạo pending user, sinh token 64 ký tự 48h, gọi Gmail.
       - Mời cựu nhân sự cũ -> Tái sử dụng bản ghi, gán TenantId mới (Account Identity Preservation).
       - Chặn khi email đã thuộc tài khoản active khác.
       - Chặn khi caller không phải SystemAdmin.
       - Gửi lại lời mời (Resend) -> Hủy token cũ, sinh token mới gia hạn 48h.
       - Hủy lời mời (Cancel) kèm Smart Cleanup -> Xóa hẳn tài khoản nếu là người ngoài, hoặc gỡ TenantId nếu là cựu nhân sự cũ.
       - Kích hoạt qua `AcceptInvitation` -> Giải phóng cờ `IsInterimManaged = false, VacantAdminUserId = null`.
  2. **Frontend Verification:**
     - Lệnh chạy: `npm --prefix "d:\Ky 9\DoAn_2\Cloud-DMS-FE" run build`
     - Kết quả: **`✓ built in 1.76s`** (Exit code 0, không có bất kỳ lỗi TypeScript nào).
     - Component Modal: `AssignTenantAdminModal.tsx` đã hoàn thành và export tại index.
     - Tích hợp chi tiết Tenant: `TenantDetailsModal.tsx` hiển thị Banner Tiếp quản lâm thời, nút "Mời Quản trị viên mới", thông tin Pending kèm 2 nút "Gửi lại lời mời" và "Hủy lời mời (Smart Cleanup)".


