# Báo cáo nghiệm thu: Phân tách Kho riêng và Kho chung

- **Ngày:** 2026-11-18
- **Nhánh:** `fix/folder-document-upload` (cả hai repo)
- **Spec:** `docs/superpowers/specs/2026-11-18-phan-tach-kho-rieng-kho-chung-design.md`
- **Plan:** `docs/superpowers/plans/2026-11-18-phan-tach-kho-rieng-kho-chung.md`

## Commit

| Repo | Commit | Nội dung |
|---|---|---|
| `Cloud-DMS` | `33725c3` | docs: spec và plan |
| `Cloud-DMS` | `b7b18d7` | Task 1 — gỡ rò kho riêng trong listing phòng ban |
| `Cloud-DMS` | `c75f7b9` | Task 2 — siết quyền gọi listing phòng ban |
| `Cloud-DMS` | `f54ab65` | Task 3 — bỏ tên folder vật lý khỏi API |
| `Cloud-DMS-FE` | `e11365a` | Task 4 — nav Tài liệu chỉ còn kho riêng |
| `Cloud-DMS-FE` | `f318c53` | Task 5 — Kho chung đọc một nguồn dữ liệu |
| `Cloud-DMS` | `8bfb13f` | Fix pass — fail-closed khi principal không có hồ sơ DMS |
| `Cloud-DMS-FE` | `6415d08` | Fix pass — đường ghi về kho riêng, khôi phục breadcrumb, bỏ refire, lọc báo cáo |

## Review toàn nhánh

Một reviewer context mới (Opus) đọc cả hai diff cùng spec, plan và ledger. Kết quả: **2 Critical + 4 Important**, kết luận "chưa sẵn sàng merge". Đã xử trong một fix pass:

| Finding | Xử lý |
|---|---|
| **C1** — `if (currentUser != null)` không có `else` → caller có token nhưng thiếu hàng `Users` đi thẳng qua tầng kiểm quyền, đọc được Kho chung của bất kỳ phòng đang hoạt động nào, kể cả khác tenant | Đã fix, **test RED→GREEN** |
| **C2** — màn hình đọc `drive=personal` nhưng vẫn ghi vào Kho chung (modal tạo thư mục mặc định `shared`; `uploadSelection` truyền `createFolder(..., 'shared', department.id)` nên upload thư mục lớn rơi vào Kho chung) | Đã fix, **không có test riêng** |
| **I3** — breadcrumb rỗng vĩnh viễn: suy bằng `parentId` nhưng endpoint chỉ trả con trực tiếp | Đã fix, **test RED→GREEN** |
| **I5** — báo cáo dung lượng phòng ban cộng cả kho riêng của chính admin | Đã fix, không có test riêng |
| **I6** — mỗi ký tự trong ô tìm kiếm refire một request | Đã fix, không có test riêng |
| **I4** — `DriveFileDto` không có `Metadata` nên card "Thông tin về tệp" không render được trên màn hình này | **Không fix** — xem phần dưới |

Ba trong bốn Important là hồi quy do chính việc đổi đường đọc mà không đổi đường ghi, nên review toàn nhánh là bước có giá trị nhất của lần này.

### Important 4 — quyết định không sửa

Sửa đúng cách phải thêm `Metadata` vào `DriveFileDto` và `DriveChildrenReader` — file mà plan đã khoanh là "đang đúng, không sửa" — và sẽ đổi luôn đường drive của nhân viên vốn đang đúng và có test. Nên tách thành thay đổi riêng có test riêng. **Hệ quả nếu để vậy:** Trưởng phòng mất lối vào modal chi tiết tài liệu từ màn hình "Tài liệu & Upload" (vẫn vào được từ màn hình document-submission).

### Hạng mục reviewer để ngỏ — đã đóng bằng SQL

Reviewer cảnh báo hàng cũ có `DriveOwnerId = Guid.Empty` sẽ biến mất sau khi gỡ predicate. Đã query: **0/15 file và 0/7 folder** đang hoạt động có `DriveOwnerId` NULL, `Guid.Empty`, hoặc không tồn tại trong `Users`/`Departments`. Không hàng nào biến mất.

## Đã kiểm bằng test tự động

| Bộ test | Kết quả |
|---|---|
| `CleanArchCqrs.Tests` | **998 passed**, 0 failed, 7 skipped / 1005 |
| `CloudDms.UnitTests` | **127 passed**, 0 failed |
| `AuthService.UnitTests` | **86 passed**, 0 failed |
| `Cloud-DMS-FE` Vitest | **111 passed**, 16 file |
| `Cloud-DMS-FE` `tsc --noEmit` | sạch |

13 test mới viết cho thay đổi này:

- `GetDepartmentFiles_ExcludesEmployeesPersonalFiles` — test **đã tồn tại** nhưng xanh sai vì fixture không set `DepartmentId`; đã sửa fixture cho khớp production rồi mới gỡ predicate.
- `GetDepartmentFiles_ExcludesEmployeesPersonalFolders`
- `GetDepartmentFiles_KeepsFileSharedViaDepartmentSharedLink`
- `GetDepartmentFiles_KeepsHandoverFileInSharedDrive`
- `GetDepartmentFiles_Employee_IsDenied`
- `GetDepartmentFiles_DepartmentAdminOfOtherDepartment_IsDenied`
- `GetDepartmentFiles_TenantAdminWithoutInterimAuthority_IsDenied`
- `GetDepartmentFiles_InterimTenantAdmin_IsAllowed`
- `GetDepartmentFiles_DoesNotExposePhysicalFolderNames`
- `mapDriveChildrenToItems` — 10 test (không node folder giả, không tên folder vật lý, giữ `parentId`, suy loại tệp, `isPendingHandover`, `ownerFallback`, ưu tiên `authorName`)

23 test của tính năng share vào Kho chung (`DepartmentSharedLink*`) vẫn xanh, không xoá test nào.

## Chưa kiểm — cần chủ dự án làm

**Tám mục nghiệm thu ở §6 của spec chưa được chạy.** Chúng cần đăng nhập bằng tài khoản thật qua UI; tôi không có mật khẩu của `kayt1206.js+r1da@gmail.com`, `kayt1206.js+r1nv1@gmail.com`, `kayt1206.js+r1nv2@gmail.com`, và stack dev đang tắt.

Cách chạy: `.\scripts\dev\start.ps1` rồi vào <https://localhost:8443>.

Kỳ vọng rõ nhất để nhận ra fix có tác dụng: Department Admin của Phòng IT mở nav **"Tài liệu & Upload"** phải thấy **rỗng** (kho riêng của họ có 0 file trên DB hiện tại) và **không còn** thấy 6 file của nv1, cũng không còn hai folder `ACMER1-ITR1-shared` và `ACMER1-ITR1-e4f6ae6367ca47cba70ab55128fd5e1e`.

Hai mục không có test tự động phủ:

- Nhân viên mở "Kho chung phòng" không được có nút upload. `EmployeeSharedStoreView` chỉ gọi `getDriveChildren` và `downloadFile`, không có đường upload — cần xác nhận bằng mắt.
- Báo cáo dung lượng phòng ban không chứa tên file kho riêng của nhân viên.

## Lỗi có sẵn từ trước, không thuộc thay đổi này

Hai thứ đã đỏ trên `main` trước khi plan bắt đầu. Tôi không sửa vì không liên quan quyền riêng tư và sẽ làm bẩn diff.

1. **`tests/CloudDms.IntegrationTests` không biên dịch.** `NoOpMultipartStorage` và `TrackingMultipartStorage` thiếu `IMultipartObjectStorage.UploadPartAsync` (CS0535). Interface đổi ở `ea6762d` (2026-11-17) còn test double sửa lần cuối ở `974d414` (2026-11-08). **Hệ quả: `dotnet build` toàn solution đang fail, nên CI (`.github/workflows/ci.yml` chạy `dotnet build --configuration Release`) đang đỏ từ `ea6762d`.**

2. **`tests/CleanArchCqrs.Tests` cũng không biên dịch được lúc bắt đầu.** `InvitationLifecycleTests.cs:492` gọi `GetPendingInvitationsQueryHandler` 2 tham số trong khi handler đã thêm `IAuthIdentityClient`. Cái này tôi **buộc phải sửa** để chạy được test nào, bằng `Mock<IAuthIdentityClient>` trả `IsActivatedAsync=false` theo pattern sẵn có ở dòng 305/339 cùng file. Nằm trong commit `b7b18d7`.

3. **`CloudDms.SecurityTests`: 22/33 fail** vì là bộ integration gọi API thật qua HTTP (CORS, JWT, rate limit, security headers) và stack đang tắt. 42 lần báo lỗi kết nối socket. Không phải lỗi logic.

## Ghi chú kỹ thuật

- Không có migration và không sửa dữ liệu. `DepartmentSharedLinks` có 0 hàng; mọi file/folder đã có `DriveKind` + `DriveOwnerId` hợp lệ. Lỗi chỉ ở query và UI.
- Test backend chạy bằng `-c Release` vì process `CleanArchCqrs.API` của stack dev giữ `CleanArchCqrs.Application.dll` trong `bin/Debug` làm build fail (MSB3027).
