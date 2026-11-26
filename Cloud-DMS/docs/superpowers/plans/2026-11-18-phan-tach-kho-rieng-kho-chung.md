# Phân tách Kho riêng và Kho chung — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Department Admin và nhân viên chỉ thấy đúng kho mình được phép thấy; kho riêng của nhân viên không lọt vào bất kỳ màn hình cấp phòng ban nào.

**Architecture:** Lỗi nằm ở query và UI, không ở dữ liệu — không có migration. Backend: gỡ hai predicate rò trong `GetDepartmentFilesQueryHandler` và siết gác quyền. Frontend: ba màn hình Department Admin chuyển sang đọc `/api/drive/children`, là endpoint đã scoped đúng theo `DriveKind` + `DriveOwnerId` mà `EmployeeSharedStoreView` đang dùng làm tham chiếu.

**Tech Stack:** .NET 8, EF Core 8, MediatR, xUnit + Moq + FluentAssertions (`tests/CleanArchCqrs.Tests`); React 19 + TypeScript, Vitest + Testing Library (`Cloud-DMS-FE`).

**Spec:** `docs/superpowers/specs/2026-11-18-phan-tach-kho-rieng-kho-chung-design.md`

## Global Constraints

- Nhánh: `fix/folder-document-upload` ở **cả hai** repo, đã tách từ `main`.
- Tính năng share file cá nhân vào Kho chung (`docs/superpowers/specs/2026-11-01-share-to-department-shared-design.md`) **giữ nguyên**: không sửa `ShareToDepartmentSharedCommandHandler`, `UnshareFromDepartmentSharedCommandHandler`, `DepartmentSharedLinkCleaner`, `DepartmentSharedLinkMaterializer`, `FileAclQuery`, bảng `DepartmentSharedLinks`.
- 23 test hiện có trong `tests/CleanArchCqrs.Tests/Drive/DepartmentSharedLink*.cs` phải vẫn xanh. Không xoá test nào trong plan này.
- Không sửa `DriveAccessService`, `DriveChildrenReader`, `UploadFileCommandHandler` — đã đúng.
- Không migration, không sửa dữ liệu: `DepartmentSharedLinks` có 0 hàng, mọi file/folder đã có `DriveKind` + `DriveOwnerId` hợp lệ.
- Tài liệu và commit message bằng tiếng Việt không dấu, không thêm dòng attribution Claude.
- Lệnh backend chạy từ gốc repo `Cloud-DMS`; lệnh frontend từ `Cloud-DMS-FE` và dùng `npm.cmd`.

## Review Focus

Năm đường vào mà spec hàm ý nhưng dễ vỡ, mỗi dòng đã được gắn test vào task sở hữu nó:

- Employee gọi trực tiếp `GET /api/department/{deptId}/files` phải bị từ chối, không phải trả danh sách rỗng — Task 2.
- Department Admin của phòng A gọi endpoint với `deptId` của phòng B phải bị từ chối — Task 2.
- Interim Tenant Admin đang tạm quản lý phòng khuyết vẫn phải gọi được, nếu không màn hình quản lý lâm thời sẽ trắng — Task 2.
- File đã share vào Kho chung vẫn phải xuất hiện trong listing cấp phòng ban sau khi gỡ predicate rò, vì nó đi qua khối `linkedQuery` riêng — Task 1.
- File ở Kho chung do bàn giao (`[Chia sẻ từ]`, `DriveKind=DepartmentShared`) vẫn phải xuất hiện — Task 1.

---

### Task 1: Chặn rò kho riêng trong listing cấp phòng ban

Test `GetDepartmentFiles_ExcludesEmployeesPersonalFiles` đã tồn tại và đang **xanh một cách sai**: fixture `personalFile` không set `DepartmentId`, nên predicate rò không kích hoạt. Trên DB thật file Personal của nhân viên luôn có `DepartmentId`. Bước đầu là sửa fixture cho khớp production để test đỏ thật.

**Files:**
- Modify: `src/CleanArchCqrs.Application/Features/DepartmentAdmin/Queries/GetDepartmentFiles/GetDepartmentFilesQueryHandler.cs:106-107` (query file) và `:270` (query folder)
- Test: `tests/CleanArchCqrs.Tests/Drive/DriveQueryHandlerTests.cs:57`

**Interfaces:**
- Consumes: không có task trước.
- Produces: `GetDepartmentFilesQueryHandler` trả `Result<DepartmentStorageSummaryDto>` chỉ chứa file/folder của Kho chung phòng đó cộng file đến từ `DepartmentSharedLinks`. Chữ ký không đổi.

- [ ] **Step 1: Sửa fixture test hiện có cho khớp production**

Trong `GetDepartmentFiles_ExcludesEmployeesPersonalFiles`, thêm vào `personalFile` hai thuộc tính mà production luôn có:

```csharp
DepartmentId = dept.Id,
OwningDepartmentId = dept.Id,
```

- [ ] **Step 2: Chạy test để thấy nó đỏ**

Run: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~GetDepartmentFiles_ExcludesEmployeesPersonalFiles"`
Expected: FAIL — `Files.Should().HaveCount(1)` nhận 2 vì `personal.docx` lọt vào.

- [ ] **Step 3: Thêm test folder cũng không được rò**

Thêm test `GetDepartmentFiles_ExcludesEmployeesPersonalFolders` vào cùng file, dùng lại `SeedTenantDeptAdmin`:

```csharp
// Folder cá nhân của nhân viên, có DepartmentId như production
var personalFolder = new Folder { Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "rieng-cua-nv",
    OwnerId = employee.Id, DepartmentId = dept.Id, ParentFolderId = null,
    DriveKind = DriveKind.Personal, DriveOwnerId = employee.Id };
// Folder Kho chung
var sharedFolder = new Folder { Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "kho-chung",
    OwnerId = adminUser.Id, DepartmentId = dept.Id, ParentFolderId = null,
    DriveKind = DriveKind.DepartmentShared, DriveOwnerId = dept.Id };

result.Value!.Folders!.Should().HaveCount(1);
result.Value.Folders![0].Id.Should().Be(sharedFolder.Id);
```

- [ ] **Step 4: Thêm test file được share vẫn còn, và file bàn giao vẫn còn**

Hai test nữa trong cùng file, chứng minh việc gỡ predicate không làm mất thứ phải thấy:

```csharp
// GetDepartmentFiles_KeepsFileSharedViaDepartmentSharedLink
// personalFile (DriveKind=Personal, DepartmentId=dept.Id) + 1 hàng DepartmentSharedLink
//   { TenantId, DepartmentId = dept.Id, FileEntryId = personalFile.Id, TargetFolderId = null, SharedByUserId = employee.Id }
// => Files chứa personalFile.Id

// GetDepartmentFiles_KeepsHandoverFileInSharedDrive
// file DriveKind=DepartmentShared, DriveOwnerId=dept.Id, OwnerId=employee.Id
// => Files chứa file đó
```

- [ ] **Step 5: Chạy cả bốn test để xác nhận đỏ đúng chỗ**

Run: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~DriveQueryHandlerTests"`
Expected: hai test exclude FAIL; hai test keep PASS (chúng đã đúng từ trước).

- [ ] **Step 6: Gỡ hai predicate rò**

Trong `GetDepartmentFilesQueryHandler.cs`, xoá `|| f.DepartmentId == department.Id` và `|| f.OwningDepartmentId == department.Id` khỏi `scope` (dòng 106-107), và xoá `|| f.DepartmentId == department.Id` khỏi `folderQuery` (dòng 270). Giữ nguyên nhánh `(f.DriveKind == DriveKind.DepartmentShared && f.DriveOwnerId == department.Id)`, nhánh kho riêng của chính người gọi, và toàn bộ khối `linkedQuery` từ dòng 184.

- [ ] **Step 7: Chạy lại toàn bộ test project**

Run: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj`
Expected: PASS, gồm cả 23 test `DepartmentSharedLink*`.

- [ ] **Step 8: Commit**

```bash
git add src/CleanArchCqrs.Application/Features/DepartmentAdmin/Queries/GetDepartmentFiles/GetDepartmentFilesQueryHandler.cs tests/CleanArchCqrs.Tests/Drive/DriveQueryHandlerTests.cs
git commit -m "fix(department): khong tra kho rieng cua nhan vien trong listing phong ban"
```

---

### Task 2: Siết quyền gọi listing cấp phòng ban

**Files:**
- Modify: `src/CleanArchCqrs.Application/Features/DepartmentAdmin/Queries/GetDepartmentFiles/GetDepartmentFilesQueryHandler.cs:49-71`
- Test: `tests/CleanArchCqrs.Tests/Drive/DriveQueryHandlerTests.cs`

**Interfaces:**
- Consumes: `GetDepartmentFilesQueryHandler(IApplicationDbContext, IDriveAccessService, ICurrentUserService? = null, ILogger? = null)` từ Task 1.
- Produces: handler trả `Result.Failure` khi người gọi không phải Department Admin của phòng đó và không phải Interim Tenant Admin của phòng đó.

- [ ] **Step 1: Viết ba test quyền**

Thêm vào `DriveQueryHandlerTests.cs`, mock `ICurrentUserService.UserId` trả về từng nhân vật:

```csharp
// GetDepartmentFiles_Employee_IsDenied
//   currentUser = employee thuộc dept => result.IsSuccess == false
// GetDepartmentFiles_DepartmentAdminOfOtherDepartment_IsDenied
//   currentUser = admin cua dept khac => result.IsSuccess == false
// GetDepartmentFiles_InterimTenantAdmin_IsAllowed
//   currentUser = TenantAdmin, driveAccessMock.EnsureCanManageAsync(DepartmentShared, dept.Id, _) tra DriveRef
//   => result.IsSuccess == true
```

- [ ] **Step 2: Chạy để thấy test Employee đỏ**

Run: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~GetDepartmentFiles_Employee_IsDenied"`
Expected: FAIL — hiện tại Employee pass vì chỉ kiểm `isMemberOfDepartment`.

- [ ] **Step 3: Thay nhánh kiểm quyền**

Trong block `if (currentUserId.HasValue)`, bỏ biến `isMemberOfDepartment` và điều kiện dùng nó. Thay bằng: giải vai trò qua `QuotaAccountRoles.Resolve(currentUser)`; cho qua khi là `DepartmentAdmin` và `currentUser.DepartmentId == department.Id`; với `TenantAdmin` thì uỷ quyền cho `driveAccessService.EnsureCanManageAsync(DriveKind.DepartmentShared, request.DepartmentId, ct)` và bắt `DriveAccessDeniedException` thành `Result.Failure`; mọi trường hợp còn lại trả `Result.Failure` với thông báo hiện có. Giữ nguyên nhánh `else` fallback cho unit test không mock `currentUserService`.

- [ ] **Step 4: Chạy lại test project**

Run: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/CleanArchCqrs.Application/Features/DepartmentAdmin/Queries/GetDepartmentFiles/GetDepartmentFilesQueryHandler.cs tests/CleanArchCqrs.Tests/Drive/DriveQueryHandlerTests.cs
git commit -m "fix(department): chi DepartmentAdmin cua phong va interim TenantAdmin doc duoc listing phong ban"
```

---

### Task 3: Bỏ tên folder vật lý khỏi response

**Files:**
- Modify: `src/CleanArchCqrs.Application/Features/DepartmentAdmin/DTOs/DepartmentStorageSummaryDto.cs`
- Modify: `src/CleanArchCqrs.Application/Features/DepartmentAdmin/Queries/GetDepartmentFiles/GetDepartmentFilesQueryHandler.cs:88-91,307-308`
- Test: `tests/CleanArchCqrs.Tests/Drive/DriveQueryHandlerTests.cs`

**Interfaces:**
- Consumes: DTO từ Task 1.
- Produces: `DepartmentStorageSummaryDto` không còn `SharedFolderName` và `PersonalFolderName`. Task 4 và 6 dựa vào việc hai field này đã biến mất.

- [ ] **Step 1: Viết test**

```csharp
// GetDepartmentFiles_DoesNotExposePhysicalFolderNames
// Dùng reflection trên DepartmentStorageSummaryDto, hoặc assert trực tiếp
// rằng DTO không còn hai property đó:
typeof(DepartmentStorageSummaryDto).GetProperty("SharedFolderName").Should().BeNull();
typeof(DepartmentStorageSummaryDto).GetProperty("PersonalFolderName").Should().BeNull();
```

- [ ] **Step 2: Chạy để thấy đỏ**

Run: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~DoesNotExposePhysicalFolderNames"`
Expected: FAIL — hai property vẫn còn.

- [ ] **Step 3: Xoá field và chỗ sinh giá trị**

Bỏ `SharedFolderName` và `PersonalFolderName` khỏi record `DepartmentStorageSummaryDto`. Trong handler, xoá hai biến `sharedFolderName`/`personalFolderName` (dòng 88-91) và hai đối số tương ứng ở chỗ khởi tạo DTO (dòng 307-308). Giữ `CurrentUserId`. Biến `tenantCode`/`deptCode` nếu không còn chỗ dùng thì xoá luôn.

- [ ] **Step 4: Chạy lại test project và build solution**

Run: `dotnet build dotnet-clean-architecture-cqrs-starter.sln` rồi `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj`
Expected: build PASS, test PASS.

- [ ] **Step 5: Commit**

```bash
git add src/CleanArchCqrs.Application/Features/DepartmentAdmin
git commit -m "fix(department): khong tra ten folder vat ly cua storage ra API"
```

---

### Task 4: "Tài liệu & Upload" của Department Admin chỉ còn kho riêng

**Files:**
- Modify: `Cloud-DMS-FE/src/features/department-admin/views/DepartmentFilesView.tsx:198-310`
- Test: `Cloud-DMS-FE/src/features/department-admin/views/DepartmentFilesView.test.tsx` (tạo mới)

**Interfaces:**
- Consumes: `folderApi.getDriveChildren(drive: 'personal' | 'shared', opts: { departmentId?: string; folderId?: string | null })` có sẵn trong `Cloud-DMS-FE/src/features/user/api/folderApi.ts`, trả `{ folders, files, breadcrumb, isReadOnly }`.
- Produces: không task nào phụ thuộc.

- [ ] **Step 1: Viết test**

Tạo `DepartmentFilesView.test.tsx`. Mock hai module: `@/features/user/api/folderApi` (nơi có `folderApi.getDriveChildren`) và `@/features/tenants/api/fileApi` (nơi có `getDepartmentFilesApi`):

```tsx
// khong_goi_endpoint_cap_phong_ban: render => getDepartmentFilesApi khong duoc goi
// doc_kho_rieng_qua_drive_children: getDriveChildren duoc goi voi ('personal', {...})
// khong_hien_node_folder_vat_ly: man hinh khong chua chuoi '-shared' va khong chua
//   chuoi khop /^[A-Z0-9]+-[A-Z0-9]+-[0-9a-f]{32}$/
// hien_file_cua_kho_rieng: getDriveChildren tra 1 file 'bao-cao.pdf' => text do xuat hien
```

- [ ] **Step 2: Chạy để thấy đỏ**

Run: `npx vitest run src/features/department-admin/views/DepartmentFilesView.test.tsx`
Expected: FAIL — view vẫn gọi `getDepartmentFilesApi` và vẫn dựng hai node folder giả.

- [ ] **Step 3: Chuyển view sang đọc kho riêng**

Thay `getDepartmentFilesApi` bằng `folderApi.getDriveChildren('personal', { folderId: currentFolderId })`. Xoá hai hằng `ROOT_SHARED_ID`, `ROOT_PERSONAL_ID`, hai node folder giả và toàn bộ logic `effectiveParentId` re-parent — `getDriveChildren` đã trả thẳng con của folder hiện tại nên không cần dựng cây ảo. Bỏ nhãn `'Kho chung'`/`'Thư mục chung phòng ban'` khỏi `tags` vì màn này không còn Kho chung. Giữ nguyên các luồng upload và tạo folder.

- [ ] **Step 4: Chạy test và lint**

Run: `npx vitest run src/features/department-admin/views/DepartmentFilesView.test.tsx` rồi `npm.cmd run lint`
Expected: test PASS, lint sạch.

- [ ] **Step 5: Commit**

```bash
git add src/features/department-admin/views/DepartmentFilesView.tsx src/features/department-admin/views/DepartmentFilesView.test.tsx
git commit -m "fix(department): nav Tai lieu chi hien kho rieng, bo node folder vat ly"
```

---

### Task 5: Kho chung của Department Admin đọc endpoint đã scoped

> Đây là **dọn dẹp, không phải sửa lỗi**. Sau Task 1 và 2, `getDepartmentFilesApi` đã không còn trả kho riêng của nhân viên, nên `SharedStoreView` hết rò ngay cả khi không làm task này. Giá trị của task: màn hình chỉ còn **một** nguồn dữ liệu thay vì hai (folder từ `getDriveChildren`, file từ endpoint cấp phòng ban), nên folder và file không thể lệch nhau về folder hiện tại, và màn hình không còn phụ thuộc endpoint cấp phòng ban. Bỏ qua được nếu muốn giảm phạm vi.

**Files:**
- Modify: `Cloud-DMS-FE/src/features/department-admin/views/SharedStoreView.tsx:73-95`
- Test: `Cloud-DMS-FE/src/features/department-admin/views/SharedStoreView.test.tsx` (tạo mới)

**Interfaces:**
- Consumes: `folderApi.getDriveChildren` như Task 4.
- Produces: không task nào phụ thuộc.

- [ ] **Step 1: Viết test**

```tsx
// doc_kho_chung_qua_drive_children: getDriveChildren duoc goi voi ('shared', { departmentId: deptId })
// khong_goi_endpoint_cap_phong_ban: getDepartmentFilesApi khong duoc goi
// hien_file_duoc_share_kem_nhan: getDriveChildren tra 1 file { isSharedLink: true,
//   authorName: 'Nguyen Van A' } => hien ten file va 'Nguyen Van A'
```

- [ ] **Step 2: Chạy để thấy đỏ**

Run: `npx vitest run src/features/department-admin/views/SharedStoreView.test.tsx`
Expected: FAIL — `fetchDriveItems` vẫn gọi `getDepartmentFilesApi`.

- [ ] **Step 3: Đổi nguồn dữ liệu file**

Trong `fetchDriveItems`, thay `getDepartmentFilesApi(deptId, folderId, ...)` bằng `folderApi.getDriveChildren('shared', { departmentId: deptId, folderId })` và map `files` của response. Giữ nguyên `isSharedLink` và `authorName` để nhãn "Liên kết" và tên tác giả vẫn hiển thị. Bỏ import `getDepartmentFilesApi`.

- [ ] **Step 4: Chạy test và lint**

Run: `npx vitest run src/features/department-admin/views/SharedStoreView.test.tsx` rồi `npm.cmd run lint`
Expected: test PASS, lint sạch.

- [ ] **Step 5: Commit**

```bash
git add src/features/department-admin/views/SharedStoreView.tsx src/features/department-admin/views/SharedStoreView.test.tsx
git commit -m "fix(department): kho chung doc tu drive children thay vi listing phong ban"
```

---

### Task 6: Nghiệm thu toàn bộ

> `DepartmentStorageReportView` không có task riêng: nó đọc thẳng `res.files` nên sau Task 1 và 2 đã hết chứa file kho riêng của nhân viên mà không cần sửa dòng nào ở client. Yêu cầu 3.4 của spec được nghiệm thu ở Step 3 dưới đây.

**Files:**
- Modify: không sửa code.

**Interfaces:**
- Consumes: Task 1-5.

- [ ] **Step 1: Chạy toàn bộ test backend**

Run: `dotnet build dotnet-clean-architecture-cqrs-starter.sln` rồi `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj` và `dotnet test tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj`
Expected: PASS. Ghi lại số test; nếu có test đỏ sẵn từ trước thì nêu tên, không im lặng bỏ qua.

- [ ] **Step 2: Chạy toàn bộ test frontend**

Run: `npm.cmd test` rồi `npm.cmd run lint`
Expected: PASS, lint sạch.

- [ ] **Step 3: Nghiệm thu thủ công theo mục 6 của spec**

Bật stack bằng `.\scripts\dev\start.ps1`, rồi chạy tám mục nghiệm thu trong spec với tài khoản Phòng IT: Department Admin `kayt1206.js+r1da@gmail.com`, Employee `kayt1206.js+r1nv1@gmail.com` (đang có 6 file kho riêng), Employee `kayt1206.js+r1nv2@gmail.com`. Kỳ vọng rõ nhất: Department Admin mở "Tài liệu & Upload" thấy **rỗng** vì kho riêng của họ có 0 file, và không còn thấy 6 file của nv1.

Hai mục cần chú ý riêng vì không có test tự động phủ:

- Mục 3 của spec: nhân viên mở "Kho chung phòng" **không được có nút upload**. `EmployeeSharedStoreView` hiện chỉ gọi `getDriveChildren` và `downloadFile`, không có đường upload — xác nhận lại bằng mắt.
- Mục 8 của spec: mở Báo cáo dung lượng phòng ban và đối chiếu không có tên file nào thuộc kho riêng của nv1.

- [ ] **Step 4: Commit báo cáo nghiệm thu**

Ghi kết quả vào `docs/superpowers/reports/2026-11-18-phan-tach-kho-rieng-kho-chung.md`, phân biệt rõ mục đã kiểm bằng test tự động, mục kiểm thủ công, và mục chưa kiểm.

```bash
git add docs/superpowers/reports/2026-11-18-phan-tach-kho-rieng-kho-chung.md
git commit -m "docs(department): bao cao nghiem thu phan tach kho rieng kho chung"
```
