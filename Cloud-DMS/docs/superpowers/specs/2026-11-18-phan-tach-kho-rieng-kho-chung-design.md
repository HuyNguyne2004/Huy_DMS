# Phân tách Kho riêng và Kho chung

- **Ngày:** 2026-11-18
- **Phạm vi:** Backend `Cloud-DMS` và Frontend `Cloud-DMS-FE`
- **Nhánh:** `fix/folder-document-upload`
- **Liên quan:**
  - `2026-11-01-share-to-department-shared-design.md` — **vẫn hiệu lực**, không thay đổi. Spec này chỉ sửa chỗ rò rỉ và cách hiển thị.
  - `2026-11-01-department-admin-handover-design.md` — quyền đọc Kho chung của nhân viên, folder `[Chia sẻ từ]` khi offboarding.

Mọi quyết định trong tài liệu này do chủ dự án trực tiếp chốt qua hội thoại ngày 2026-11-18.

## 1. Mô hình sở hữu đã chốt

Khi Tenant Admin tạo Department Admin thì folder Kho chung của phòng được tạo. Mỗi Department Admin có **hai** kho: kho riêng cá nhân và Kho chung của phòng.

| Kho | Ai upload | Ai xem | Ai tải | Ai xoá |
|---|---|---|---|---|
| Kho riêng của nhân viên | Chính nhân viên đó | Chỉ nhân viên đó | Chỉ nhân viên đó | Chính nhân viên đó |
| Kho riêng của Department Admin | Chính họ | Chỉ họ | Chỉ họ | Chính họ |
| Kho chung của phòng | **Chỉ Department Admin** | Mọi nhân viên trong phòng | Mọi nhân viên trong phòng | Chỉ Department Admin |

Ngoại lệ duy nhất để người khác thấy file ở kho riêng: chủ file **chủ động share**.

## 2. Upload khác Share

Hai hành vi này không được lẫn vào nhau.

| | Upload vào Kho chung | Share vào Kho chung |
|---|---|---|
| Ai làm được | Chỉ Department Admin (hoặc Interim Tenant Admin) | Chủ file, với file của chính mình |
| Kho của file sau đó | File mới: `DriveKind=DepartmentShared`, `DriveOwnerId=departmentId` | Không đổi: `DriveKind=Personal`, `DriveOwnerId=<chủ file>` |
| Vị trí vật lý | Folder `<tenantCode>-<deptCode>-shared` | Vẫn trong folder cá nhân của chủ file |
| Quota | Trừ quota Kho chung của phòng | Vẫn trừ quota cá nhân của chủ file |
| Quyền người cùng phòng nhận | Theo vai trò trong Kho chung | `CanRead: true, CanWrite: false, CanDelete: false` |
| Department Admin xoá được | Được | Không. Chỉ "Gỡ khỏi Kho chung" (xoá link, file còn nguyên) |

Nhân viên **không** có quyền upload vào Kho chung. Nhân viên **có** quyền share file của mình vào Kho chung. Hai điều này không mâu thuẫn.

## 3. Khiếm khuyết cần sửa

### 3.1 `GetDepartmentFiles` rò kho riêng của mọi thành viên

`GetDepartmentFilesQueryHandler` union kho riêng của mọi thành viên vào listing cấp phòng ban, qua hai predicate xuất hiện ở **cả** query file **và** query folder:

```csharp
|| f.DepartmentId == department.Id
|| f.OwningDepartmentId == department.Id
```

File ở kho riêng của nhân viên vẫn mang `DepartmentId` của phòng, nên hai predicate này quét trúng toàn bộ — kể cả file **chưa hề được share**.

Gác quyền chỉ kiểm `isMemberOfDepartment`, nên một Employee cũng gọi được endpoint và đọc được kho riêng của đồng nghiệp.

**Yêu cầu:** listing cấp phòng ban chỉ trả về Kho chung của phòng, cộng các file được share vào phòng đó qua `DepartmentSharedLinks`. Không trả kho riêng của bất kỳ ai. Chỉ Department Admin của phòng đó, hoặc Interim Tenant Admin đang tạm quản lý phòng đó, được gọi.

### 3.2 Tên folder vật lý lộ ra UI

Backend sinh và trả về tên folder vật lý trên Google Drive:

```csharp
var sharedFolderName   = $"{tenantCode}-{deptCode}-shared";
var personalFolderName = $"{tenantCode}-{deptCode}-{currentUserId:N}";
```

`DepartmentFilesView` dựng hai node folder giả mang đúng hai tên đó (`drive-shared`, `drive-personal`) rồi re-parent mọi thứ vào. Kết quả: nav "Tài liệu & Upload" của Department Admin hiện hai folder tên `ACMER1-ITR1-shared` và `ACMER1-ITR1-e4f6ae6367ca47cba70ab55128fd5e1e`, trong đó cái `-shared` trùng chức năng với nav "Kho chung".

**Yêu cầu:** nav "Tài liệu & Upload" chỉ hiển thị **nội dung kho riêng của chính Department Admin**, ở cấp gốc, không có node folder trung gian nào. Kho chung thuộc nav "Kho chung" riêng. Tên folder vật lý không xuất hiện trong UI.

### 3.3 Kho chung của Department Admin lấy file từ endpoint rò

`SharedStoreView` lấy folder từ `/api/drive/children` (đúng) nhưng lấy **file** từ `getDepartmentFilesApi` (rò), nên Kho chung hiện lẫn file kho riêng của nhân viên.

**Yêu cầu:** lấy cả folder và file từ `/api/drive/children?drive=shared&departmentId=<id>`, giống `EmployeeSharedStoreView` đang làm.

### 3.4 Báo cáo dung lượng phòng ban liệt kê file kho riêng nhân viên

`DepartmentStorageReportView` dùng cùng endpoint rò.

**Yêu cầu:** báo cáo không được chứa file kho riêng của nhân viên. Department Admin không thấy gì về kho riêng của nhân viên, kể cả tên file. Việc cấp và giám sát quota đã có đường riêng (`DepartmentQuotasController`, `GetDepartmentQuotaBreakdown` cộng `QuotaAllocations.GrantedBytes`), không phụ thuộc listing file.

### 3.5 Thùng rác lọc theo phòng ban nên rò kho riêng của nhân viên

Phát hiện khi nghiệm thu thủ công ngày 2026-11-18, sau khi 3.1–3.4 đã sửa.

`GetTrashFilesQueryHandler` lọc cùng kiểu sai như 3.1:

```csharp
isDeptAdmin ? (f.DepartmentId == userDeptId || f.OwningDepartmentId == userDeptId)
            : (f.OwnerId == context.Actor.UserId || f.DeletedByUserId == context.Actor.UserId)
```

Với Department Admin, thùng rác trả về mọi file có `DepartmentId` của phòng — gồm cả file nhân viên đã xoá từ kho riêng của họ. Nhánh Employee cũng sai hướng khác: `f.OwnerId == me` kéo cả file nhân viên từng tạo nhưng đã bàn giao vào Kho chung và bị Trưởng phòng xoá, trong khi file đó không còn thuộc kho riêng của họ.

**Yêu cầu:** thùng rác là **của từng người** — chỉ kho riêng của chính người đang gọi, không phân biệt vai trò. Thùng rác của Kho chung có màn hình riêng: nav "Kho chung" gọi `GET api/drive/trash?drive=shared`, đã scoped theo `DriveKind` + `DriveOwnerId`, nên không lặp lại ở đây.

Hệ quả: `GET api/files/trash` không còn cần biết người gọi có phải Trưởng phòng hay không, nên bỏ luôn hai truy vấn `Users` và `UserRoles` chỉ dùng để tính `isDeptAdmin`.

## 4. Những phần KHÔNG thay đổi

- Tính năng share file cá nhân vào Kho chung: giữ nguyên command, ACL grant, bảng `DepartmentSharedLinks`, 23 test hiện có.
- Nhãn "Liên kết" và tên tác giả trong Kho chung: giữ, vì đó là thứ cho Department Admin biết file không thuộc phòng nên không xoá được.
- `DataHandoverEngine`: folder `[Chia sẻ từ] <tên> - <ngày>` khi offboarding vẫn vào Kho chung với `DriveKind=DepartmentShared`.
- `DepartmentSharedLinkMaterializer`: vẫn do offboarding và chuyển phòng gọi.
- Luồng upload: `UploadFileCommandHandler` đã gác đúng, không sửa.
- `DriveAccessService`, `DriveChildrenReader`: đã scoped đúng, không sửa.

## 5. Dữ liệu hiện trường (2026-11-18)

Không cần migration. Dữ liệu ở tầng lưu trữ đã đúng; lỗi chỉ ở query và UI.

- `DepartmentSharedLinks`: **0 hàng**.
- File chưa xoá: Personal — `kayt1206.js+r1nv1@gmail.com` 6, `thanhchhe161893@fpt.edu.vn` 6. DepartmentShared — Phòng Kinh doanh 1, Phong Nghiem Thu 2.
- Folder chưa xoá: Personal — `anhthichemquaroi@gmail.com` 1, `thanhchhe161893@fpt.edu.vn` 1. DepartmentShared — Phong IT 2, Phòng Kinh doanh 1, Phong Nghiem Thu 2.
- Phòng IT (`ACMER1`/`ITR1`): Department Admin `kayt1206.js+r1da@gmail.com` có **0** file kho riêng; Employee `kayt1206.js+r1nv1@gmail.com` có **6**. GUID `e4f6ae6367ca47cba70ab55128fd5e1e` trong tên folder là Id của Department Admin.

Nên hiện tại 100% những gì Department Admin của Phòng IT thấy ở "Tài liệu & Upload" là file của nv1.

## 6. Nghiệm thu

1. Department Admin mở "Tài liệu & Upload": thấy đúng nội dung kho riêng của chính mình ở cấp gốc; không có node `ACMER1-ITR1-*`; không thấy file nào của nhân viên.
2. Department Admin mở "Kho chung": thấy file và folder của Kho chung, cộng file được share kèm nhãn "Liên kết" và tên tác giả; không thấy file kho riêng chưa share của nhân viên.
3. Nhân viên mở "Kho chung phòng": thấy file do Department Admin upload và folder `[Chia sẻ từ]`; tải về được; không có nút upload.
4. nv1 upload một file: nv2 và Department Admin đều không thấy.
5. nv1 share file đó vào Kho chung: cả phòng thấy và tải được; Department Admin không xoá được, chỉ gỡ được; file vẫn ở "Tài liệu của tôi" của nv1 và vẫn tính quota nv1.
6. nv1 gỡ share: file lập tức chỉ nv1 thấy.
7. Employee gọi trực tiếp `GET /api/department/{deptId}/files`: bị từ chối.
8. Báo cáo dung lượng phòng ban không chứa tên file kho riêng của nhân viên.
9. nv1 xoá một file trong kho riêng: chỉ nv1 thấy file đó trong thùng rác của mình; Department Admin và nv2 **không** thấy.
10. Department Admin xoá một file trong Kho chung: file đó xuất hiện trong thùng rác của nav "Kho chung" (không phải thùng rác của nav "Tài liệu & Upload"), và khôi phục được từ đó.
