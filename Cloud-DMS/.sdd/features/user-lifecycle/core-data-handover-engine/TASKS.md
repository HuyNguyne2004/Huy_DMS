# TASKS: Core Data Handover Engine — Pha 2: TransferUserAssetsAsync

- **Feature Slug:** `core-data-handover-engine`
- **Module:** `UserLifecycle`
- **Target Component:** `IDataHandoverEngine.TransferUserAssetsAsync` (Cỗ máy Bàn giao Tài sản số Linh hoạt Đích đến Dùng chung)
- **Version:** `1.1.0`
- **Status:** `COMPLETED`
- **Plan Reference:** [PLAN.md](PLAN.md)
- **Spec Reference:** [SPEC.md](SPEC.md)

---

## Task List & Execution Sequence

```mermaid
flowchart LR
    subgraph Phase1 ["Pha 1: Revoke Access (COMPLETED)"]
        T001["[x] T001: Interface Contract<br/>RevokeUserAccessAsync"] --> T002["[x] T002: Implementation<br/>DataHandoverEngine.cs"]
        T002 --> T003["[x] T003: DI Registration<br/>DependencyInjection.cs"]
        T003 --> T004["[x] T004: Revoke Tests<br/>5/5 PASS"]
    end

    subgraph Phase2 ["Pha 2: Transfer Assets (COMPLETED)"]
        T005["[x] T005: Contract Extension<br/>TransferAssetsRequest & Result"] --> T006["[x] T006: Implementation<br/>TransferUserAssetsAsync"]
        T006 --> T007["[x] T007: Unit Test Suite<br/>8/8 PASS"]
        T007 --> T008["[x] T008: Consumer Refactor<br/>27/27 PASS Regression"]
    end

    Phase1 --> Phase2
```

---

### [x] T001 — Định nghĩa Interface IDataHandoverEngine và Result Model (COMPLETED)
- **File:** `src/CleanArchCqrs.Application/Common/Interfaces/IDataHandoverEngine.cs`
- **Verification:** `dotnet build "Cloud-DMS\src\CleanArchCqrs.Application\CleanArchCqrs.Application.csproj"` (PASSED)

### [x] T002 — Triển khai DataHandoverEngine.RevokeUserAccessAsync trong Infrastructure (COMPLETED)
- **File:** `src/CleanArchCqrs.Infrastructure/Services/DataHandoverEngine.cs`
- **Verification:** `dotnet build "Cloud-DMS\src\CleanArchCqrs.Infrastructure\CleanArchCqrs.Infrastructure.csproj"` (PASSED)

### [x] T003 — Đăng ký Dependency Injection cho DataHandoverEngine (COMPLETED)
- **File:** `src/CleanArchCqrs.Infrastructure/DependencyInjection/DependencyInjection.cs`
- **Verification:** `dotnet build "Cloud-DMS\dotnet-clean-architecture-cqrs-starter.sln"` (PASSED)

### [x] T004 — Xây dựng Bộ Unit Test Kiểm chứng Revoke (DataHandoverEngineRevokeTests) (COMPLETED)
- **File:** `tests/CleanArchCqrs.Tests/UserLifecycle/DataHandoverEngineRevokeTests.cs`
- **Verification:** `dotnet test --filter "FullyQualifiedName~DataHandoverEngineRevokeTests"` (PASSED - 5/5 passed)

---

### [x] T005 — Mở rộng Interface Contract IDataHandoverEngine cho TransferUserAssetsAsync (COMPLETED)
- **File:** `src/CleanArchCqrs.Application/Common/Interfaces/IDataHandoverEngine.cs`
- **Action:** Thêm record `TransferAssetsRequest`, `TransferAssetsResult`, và khai báo `TransferUserAssetsAsync`.
- **Verification:** `dotnet build "Cloud-DMS\src\CleanArchCqrs.Application\CleanArchCqrs.Application.csproj"` (PASSED - 0 errors)

---

### [x] T006 — Triển khai DataHandoverEngine.TransferUserAssetsAsync trong Infrastructure (COMPLETED)
- **File:** `src/CleanArchCqrs.Infrastructure/Services/DataHandoverEngine.cs`
- **Action:** Hiện thực đầy đủ quy trình 8 bước: Preflight, Container folder, Folders re-parenting, Files re-parenting, Outbox chunking 200, Share cleanup, Return result. Áp dụng chuẩn tối ưu: Defense-in-depth `TenantId`, tính toán In-memory `transferredBytes` & `transferredFilesCount`.
- **Verification:** `dotnet build "Cloud-DMS\src\CleanArchCqrs.Infrastructure\CleanArchCqrs.Infrastructure.csproj"` (PASSED - 0 errors)

---

### [x] T007 — Xây dựng Bộ Unit Test Suite Kiểm chứng Toàn diện & Biên Nâng cao (DataHandoverEngineTransferTests) (COMPLETED)
- **File:** `tests/CleanArchCqrs.Tests/UserLifecycle/DataHandoverEngineTransferTests.cs`
- **Action:** Xây dựng 13 unit test cases trên EF Core In-Memory kiểm chứng:
  1. Kho chung phòng ban (`DepartmentShared`)
  2. Kho cá nhân người nhận (`Personal`)
  3. Loose files & child files re-parenting
  4. Bảo toàn `OwnerId` gốc
  5. Đồng bộ thùng rác `IsDeleted` không đổi cha
  6. Bảo lưu chia sẻ outgoing & xóa incoming
  7. Phát sinh outbox event `DocumentPermissionsChanged`
  8. Xử lý lỗi ngoại lệ input & self-transfer
  9. *Nâng cao:* Cây thư mục lồng sâu 5 tầng (`Root -> L1 -> L2 -> L3 -> L4`) không bị làm phẳng
  10. *Nâng cao:* User trắng tài sản (0 files, 0 folders) - hoàn tất êm thấm với count = 0
  11. *Nâng cao:* 100% tài sản nằm trong thùng rác - chỉ cập nhật `DriveOwnerId`, giữ nguyên cấu trúc
  12. *Nâng cao:* Phòng thủ chiều sâu Multi-Tenant cô lập tuyệt đối tài nguyên ngoại lai
  13. *Nâng cao:* Xử lý lô lớn 250 files vượt ngưỡng chunk 200 messages vào outbox table
- **Verification:** `dotnet test --filter "FullyQualifiedName~DataHandoverEngineTransferTests"` (PASSED - 13/13 passed)

---

### [x] T008 — Refactor OffboardDepartmentAdmin Tích hợp TransferUserAssetsAsync & Chạy Test Hồi quy (COMPLETED)
- **File:** `src/CleanArchCqrs.Application/Features/TenantAdmin/Commands/OffboardDepartmentAdmin/OffboardDepartmentAdminCommandHandler.cs`
- **Action:** Thay thế toàn bộ mã lặp Bước 4 & 5 bằng lời gọi `_dataHandoverEngine.TransferUserAssetsAsync`. Rút gọn hơn 100 dòng code thủ công.
- **Verification:** `dotnet test --filter "FullyQualifiedName~DataHandoverEngine|FullyQualifiedName~Offboard"` (PASSED - 32/32 tests passed, 0 failed)

---

## Consistency & Verification Summary

| Test Suite | Files | Test Count | Result |
| :--- | :--- | :---: | :---: |
| **Pha 1: Revoke Access** | `DataHandoverEngineRevokeTests.cs` | 5 | **PASSED** |
| **Pha 2: Asset Transfer** | `DataHandoverEngineTransferTests.cs` | 13 | **PASSED** |
| **Consumer: Dept Admin** | `OffboardDepartmentAdminCommandHandlerTests.cs` | 8 | **PASSED** |
| **Consumer: Shared Drive** | `OffboardHandoverToSharedDriveTests.cs` | 6 | **PASSED** |
| **TỔNG HỢP** | Toàn bộ 4 test suites liên quan | **32** | **32/32 PASSED (100%)** |
