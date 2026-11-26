# TASKS: Create User & Tenant Auto-Provisioning (Tạo Người dùng & Khởi tạo Tổ chức)

- **Feature Slug:** `create-user`
- **Module:** `SystemAdmin`
- **Plan Version:** `1.2.0`
- **Status:** `APPROVED`
- **Task Count:** 4
- **Methodology Profile:**
  - Depth: `DETAILED`
  - Risk Posture: `HIGH` (Bảo mật tài khoản, cấp phát tài nguyên đa tổ chức, đồng bộ Cloud Storage Provider).
  - Review Route: `Architecture & Security Review Mandatory`

---

## 1. Task Decomposition List

### T001 — Mở rộng Domain Entity `Folder` và cấu hình Fluent API
- **Intent reference:** PLAN §1, §3; `@ears .sdd/features/system-admin/create-user/SPEC.md#EARS-03A`.
- **Input and expected outcome:**
  - *Input:* Entity `Folder` hiện tại chỉ có `TenantId`, `ParentFolderId`, `DepartmentId`, `Name`.
  - *Expected outcome:* `Folder.cs` có thêm `OwnerId` (Guid?), `Owner` (User?), và `CloudFolderId` (string?). `FolderConfiguration.cs` cấu hình đầy đủ MaxLength, HasIndex và Foreign Key không làm breaking các folder hiện hữu.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Domain/Entities/Folder.cs`
  - `src/CleanArchCqrs.Infrastructure/Persistence/Configurations/FolderConfiguration.cs`
- **Owner and dependencies:** `@architecture-team`; `blockedBy: none`.
- **Estimated effort:** 1 hour.
- **Sizing signal:** `within-guideline`.
- **Profile binding and exact verification command:** `dotnet build src/CleanArchCqrs.Domain` & `dotnet build src/CleanArchCqrs.Infrastructure`.
- **Scope category:** `persistence schema mutation`.
- **Human checkpoint:** `N/A`.
- **Shared contract and sync-back:** Chia sẻ entity `Folder` dùng chung cho cả 3 feature (`create-user`, `create-department-admin`, `create-employee`).
- **High-risk review route:** `N/A`.
- **Post-code review:** `required; Database Schema Review`.
- **Execution readiness:** `single-owned; direct; exclusive boundary`.

---

### T002 — Tạo và Thực thi Migration EF Core (`AddOwnerAndCloudFolderIdToFolders`)
- **Intent reference:** PLAN §1, §5; Consistency Map.
- **Input and expected outcome:**
  - *Input:* Domain và Configuration đã cập nhật từ T001.
  - *Expected outcome:* File Migration được sinh tự động trong `Infrastructure/Persistence/Migrations`, áp dụng thành công vào CSDL MySQL mà không gây mất dữ liệu. Bảng `Folders` có 2 cột mới `OwnerId` và `CloudFolderId`.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Infrastructure/Persistence/Migrations/*`
- **Owner and dependencies:** `@database-admin`; `blockedBy: T001`.
- **Estimated effort:** 1 hour.
- **Sizing signal:** `within-guideline`.
- **Profile binding and exact verification command:**
  ```powershell
  dotnet ef migrations add AddOwnerAndCloudFolderIdToFolders --project src/CleanArchCqrs.Infrastructure --startup-project src/CleanArchCqrs.API
  dotnet ef database update --project src/CleanArchCqrs.Infrastructure --startup-project src/CleanArchCqrs.API
  ```
- **Scope category:** `persistence schema mutation`.
- **Human checkpoint:** `required; DB Migration Verification`.
- **Shared contract and sync-back:** Áp dụng cho CSDL dùng chung.
- **High-risk review route:** `N/A`.
- **Post-code review:** `required`.
- **Execution readiness:** `single-owned; direct; exclusive boundary`.

---

### T003 — Tích hợp Cấp phát Thư mục Gốc Tenant vào `CreateUserCommandHandler`
- **Intent reference:** PLAN §1, §2, §3; `@ears .sdd/features/system-admin/create-user/SPEC.md#EARS-03A`.
- **Input and expected outcome:**
  - *Input:* `CreateUserCommandHandler.cs` hiện tại đã xử lý tạo Tenant và gán Quota nhưng chưa tự động sinh Folder gốc cho Tenant trên Google Drive và CSDL.
  - *Expected outcome:* Inject `IStorageServiceFactory`, lấy `IStorageService` của Provider được chọn, gọi `CreateFolderAsync(tenant.Name, provider.RootFolderId)`. Lưu bản ghi `Folder` gốc vào CSDL với `CloudFolderId` tương ứng. Xử lý try/catch chịu lỗi để sự cố mạng Cloud không làm rollback giao dịch tạo User/Tenant.
- **Layer and file boundary:**
  - `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/CreateUser/CreateUserCommandHandler.cs`
- **Owner and dependencies:** `@backend-engineer`; `blockedBy: T002`.
- **Estimated effort:** 2 hours.
- **Sizing signal:** `within-guideline`.
- **Profile binding and exact verification command:** `dotnet build src/CleanArchCqrs.Application`.
- **Scope category:** `external side-effect & business data mutation`.
- **Human checkpoint:** `N/A`.
- **Shared contract and sync-back:** Đảm bảo thư mục gốc của Tenant sẵn sàng làm `parentFolderId` cho các thư mục phòng ban sau này.
- **High-risk review route:** `Architecture & Security Review Mandatory`.
- **Post-code review:** `required; Cloud Storage Integration Review`.
- **Execution readiness:** `single-owned; direct; exclusive boundary`.

---

### T004 — Kiểm thử Tích hợp & Xác minh Đồng bộ Google Drive
- **Intent reference:** PLAN §5 Consistency Map, SPEC §6 Acceptance Criteria.
- **Input and expected outcome:**
  - *Input:* Code và CSDL đã hoàn thiện từ T001–T003.
  - *Expected outcome:* Toàn bộ Solution biên dịch không cảnh báo lỗi (`0 Errors`). Chạy thử luồng tạo Tenant với StorageProvider (Google Drive) qua API:
    1. Kiểm tra trên CSDL có bản ghi `Folder` với `ParentFolderId = null`, `OwnerId = null`, `CloudFolderId != null`.
    2. Kiểm tra trên Google Drive thực tế xuất hiện thư mục `[TenantName]` nằm trong `CloudDMS_Root`.
- **Layer and file boundary:**
  - Solution `CleanArchCqrs.sln` / API endpoint `/api/admin/users`.
- **Owner and dependencies:** `@qa-engineer`; `blockedBy: T003`.
- **Estimated effort:** 1.5 hours.
- **Sizing signal:** `within-guideline`.
- **Profile binding and exact verification command:**
  ```powershell
  dotnet build
  ```
- **Scope category:** `verification & integration`.
- **Human checkpoint:** `required; Final Verification Checkpoint`.
- **Shared contract and sync-back:** `/sdd-trace` và `/git-validate` trước khi commit.
- **High-risk review route:** `N/A`.
- **Post-code review:** `required`.
- **Execution readiness:** `single-owned; direct`.

---

## 2. Dependency Graph & Execution Order

```mermaid
flowchart LR
    T001[T001: Domain & Config Update] --> T002[T002: EF Core Migration]
    T002 --> T003[T003: Handler Provisioning Integration]
    T003 --> T004[T004: Build & Integration Verification]
```

---

## 3. Definition of Done (DoD) Checklist

- [ ] Entity `Folder` và `FolderConfiguration` có `OwnerId` và `CloudFolderId`.
- [ ] Migration EF Core tạo và cập nhật CSDL MySQL thành công.
- [ ] `CreateUserCommandHandler` tự động tạo thư mục Tenant trên Google Drive và CSDL khi có chọn `StorageProviderId`.
- [ ] Có cơ chế bắt lỗi an toàn (Fault-Tolerance) khi Google Drive API gặp lỗi.
- [ ] `dotnet build` trả về 0 Errors, 0 Warnings nghiêm trọng.
- [ ] Xác minh thư mục thực tế xuất hiện trên Google Drive.

---

## 4. AI Recommendation và Human Final Review

### AI Recommendation
- **Status:** `APPROVED`
- **Đề xuất:** Phê duyệt danh sách 4 task (T001–T004) cho feature `create-user` để bắt đầu thực thi code (qua `/add-execute`).

### Human Final Review
- **Status:** `APPROVED`
- **Reviewer:** Authorized Human Reviewer
- **Decision:** APPROVED — Duyệt 4 tasks và cho phép thực thi.
- **Reviewed At:** 2026-10-21T20:14:00+07:00
- **Notes / Adjustments:** Triển khai code và sau khi làm xong chạy các skill đánh giá bảo mật và hiệu năng.

