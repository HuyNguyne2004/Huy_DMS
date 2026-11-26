# Kế hoạch: Tái tạo 100% Giao diện Card tài liệu & Menu thao tác từ Department sang My Drive của User

## 1. Mục tiêu cốt lõi

Áp dụng **y hệt 100%** kiến trúc giao diện, thẻ card tài liệu, nút xem thông tin tệp và menu ngữ cảnh từ [DepartmentFilesView.tsx](file:///d:/Ky%209/DoAn_2/Cloud-DMS-FE/src/features/department-admin/views/DepartmentFilesView.tsx) sang màn hình Người dùng [DriveView.tsx](file:///d:/Ky%209/DoAn_2/Cloud-DMS-FE/src/features/user/views/DriveView.tsx), không thay đổi bất kỳ logic hay phong cách hiển thị nào.

---

## 2. Chi tiết các thành phần sao chép nguyên mẫu từ Department

### A. Cấu trúc Thẻ Card dạng lưới (Grid View Card)
Sao chép nguyên bản từ dòng `1685 – 1838` của `DepartmentFilesView.tsx`:

1. **Card Container & Header:**
   - Nền xám xanh chuẩn Google Drive: `bg-[#F0F4F9] hover:bg-[#E5EEF8] border border-slate-200/80 rounded-2xl`.
   - Sử dụng bộ Icon `getGoogleDriveIcon` (PDF đỏ, Sheet xanh, Doc xanh dương, Code tím, Zip vàng...).
   - Hiển thị tên tệp in đậm, nhãn cảnh báo `Quá lớn để quét virus` nếu có.
   - Nút icon màu xanh `<FileText className="w-4 h-4" />` góc trên bên phải để mở `docModals.openDetails(file.id)`.
   - Tích hợp component menu 3 chấm chuẩn: `<DocumentContextMenu file={file} docModals={docModals} ... />`.

2. **Card Body (Tờ giấy tài liệu trắng A4 - Document Preview Sheet):**
   - Hộp trắng bo góc: `bg-white mx-3 mb-3 rounded-xl p-3.5 shadow-2xs border border-slate-200/90 h-44`.
   - **Khi tệp có hồ sơ siêu dữ liệu (`file.metadata`):**
     - Huy hiệu xanh: `🏷️ Thông tin về tệp` kèm `Năm {file.metadata.releaseYear}`.
     - Tiêu đề tài liệu (`file.metadata.title`) hiển thị 2 dòng đậm nét.
     - Tác giả: `Tác giả: {file.metadata.author}`.
     - Tóm tắt: `"{file.metadata.abstract}"`.
     - Thẻ từ khóa: `#{keyword}`.
     - **Nút bấm lớn nổi bật:**
       ```tsx
       <button
         type="button"
         onClick={(e) => {
           e.stopPropagation();
           docModals.openDetails(file.id);
         }}
         className="mt-1 w-full py-1 text-[11px] font-semibold text-emerald-700 bg-emerald-50 hover:bg-emerald-100 rounded-lg flex items-center justify-center gap-1.5 transition-colors cursor-pointer"
       >
         <FileText className="w-3.5 h-3.5" />
         <span>Thông tin về tệp</span>
       </button>
       ```
   - **Khi tệp không có `file.metadata`:**
     - Hiển thị xem trước nội dung tệp / tên tài liệu.
     - Vẫn có nút bấm: `[Thông tin về tệp]` để người dùng click xem chi tiết tệp và bổ sung hồ sơ bất cứ lúc nào.

---

### B. Cấu trúc Bảng danh sách (List View Row)
Sao chép nguyên bản từ dòng `1855 – 1915` của `DepartmentFilesView.tsx`:
- Mỗi hàng trong bảng hiển thị Icon Google Drive + Tên tệp.
- Cột thao tác bên phải có đầy đủ 3 nút chuẩn:
  1. Nút icon `FileText` xanh ngọc: Gọi `docModals.openDetails(file.id)` để xem chi tiết.
  2. Nút icon `Download`: Tải tệp xuống máy tính.
  3. `<DocumentContextMenu />`: Mở menu 3 chấm với đầy đủ:
     - 📄 **Xem chi tiết hồ sơ tài liệu**
     - ✏️ **Chỉnh sửa thông tin tài liệu**
     - 🔄 **Thay thế tệp đính kèm**
     - ⏰ **Gia hạn thời hạn lưu trữ**
     - ⭐ **Gắn dấu sao**, 🔗 **Chia sẻ**, 🗑️ **Xóa tệp**

---

### C. Helper `getGoogleDriveIcon`
- Chuyển hàm `getGoogleDriveIcon` từ `DepartmentFilesView.tsx` sang `DriveView.tsx` để đồng bộ hoàn toàn bộ icon phân loại tệp tin theo đúng chuẩn giao diện Google Drive.

---

## 3. Các bước thực hiện cụ thể

| Bước | Vị trí file | Nội dung công việc |
| :--- | :--- | :--- |
| **Bước 1** | `Cloud-DMS-FE/src/features/user/views/DriveView.tsx` | Bổ sung hàm `getGoogleDriveIcon` giống hệt bên `DepartmentFilesView.tsx`. |
| **Bước 2** | `Cloud-DMS-FE/src/features/user/views/DriveView.tsx` | Thay thế toàn bộ khối render thẻ Card dạng lưới (`viewMode === 'grid'`) bằng khối thẻ Card chuẩn của Department (gồm Header icon + 3-dots `DocumentContextMenu` + Body tờ giấy A4 có khối Metadata & nút bấm to `[Thông tin về tệp]`). |
| **Bước 3** | `Cloud-DMS-FE/src/features/user/views/DriveView.tsx` | Thay thế các nút thao tác trong chế độ xem danh sách (`viewMode === 'list'`) y hệt như bên Department. |
| **Bước 4** | Kiểm thử & Xác minh | Chạy `npm run build` để đảm bảo 0 lỗi TypeScript, kiểm tra hiển thị tệp `test-document-200mb.pdf` có đầy đủ tờ giấy A4, khối metadata, nút xem thông tin và menu 3 chấm. |

---

## 4. Tiêu chí nghiệm thu (DoD)

1. [ ] Thẻ card tệp ở màn hình User My Drive giống 100% màn hình Department Admin.
2. [ ] Thân card có tờ giấy A4 trắng hiển thị đầy đủ Tiêu đề, Tác giả, Năm, Từ khóa, Tóm tắt và nút bấm to **"Thông tin về tệp"**.
3. [ ] Bấm nút **"Thông tin về tệp"** (hoặc icon `FileText`) mở ra đúng `DocumentDetailsModal` với các nút **Sửa thông tin tệp**, **Thay thế tệp**, **Gia hạn lưu trữ**.
4. [ ] Menu 3 chấm (`...`) mở ra `DocumentContextMenu` với đầy đủ 4 tính năng quản lý tài liệu.
5. [ ] Chế độ xem danh sách (List View) đồng bộ các nút thao tác tương ứng.
6. [ ] Mã nguồn sạch sẽ, `npm run build` đạt 100% thành công.
