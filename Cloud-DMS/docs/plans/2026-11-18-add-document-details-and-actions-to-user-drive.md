# Kế hoạch: Đồng bộ giao diện Hồ sơ tài liệu & Các nút Chỉnh sửa/Chi tiết vào màn hình Người dùng (User My Drive)

## 1. Bối cảnh & Vấn đề hiện tại

- **Khác biệt giữa 2 màn hình:**
  - **Trên Quản lý phòng ban (`DepartmentFilesView.tsx`):**
    - Mỗi card tệp có khối hiển thị thông tin hồ sơ tài liệu trực quan: Tag `🏷️ Thông tin về tệp`, Tiêu đề tài liệu, Tác giả, Năm phát hành, Từ khóa, Tóm tắt.
    - Có **nút bấm lớn nổi bật `[Thông tin về tệp]`** ngay trên thân card để mở `DocumentDetailsModal`.
    - Menu 3 chấm (`...`) tích hợp `DocumentContextMenu` với đầy đủ các hành động: **Xem chi tiết**, **Sửa thông tin tệp**, **Thay thế tệp**, **Gia hạn lưu trữ**.
  - **Trên màn hình Người dùng (`DriveView.tsx` - như ảnh bạn chụp):**
    - Thân card tệp chỉ hiển thị tên file vật lý (`test-document-200mb.pdf`), hoàn toàn **chưa hiển thị khối thông tin hồ sơ tài liệu (Metadata)** (Tiêu đề, Tác giả, Năm, Từ khóa...).
    - Thân card thiếu nút bấm to rõ ràng **`[Thông tin về tệp]`**.
    - Menu 3 chấm (`...`) hiện tại là menu tùy biến cũ chỉ có "Đổi tên", "Gắn sao", "Chia sẻ". Menu chuẩn `DocumentContextMenu` (chứa các nút Sửa, Thay thế, Gia hạn) đang bị đặt nhầm dưới điều kiện `{isReadOnly && ...}` nên người dùng bình thường không nhìn thấy.

- **Mục tiêu:**
  - Đồng bộ trải nghiệm của màn hình Người dùng (**Tài liệu & My Drive**) ngang bằng 100% với màn hình Quản lý phòng ban:
    1. Hiển thị khối hồ sơ tài liệu (Metadata Block) và nút xem chi tiết trên card dạng lưới (Grid View).
    2. Tích hợp menu ngữ cảnh 3 chấm (`DocumentContextMenu`) đầy đủ các tùy chọn: **Xem chi tiết**, **Sửa thông tin tài liệu**, **Thay thế tệp đính kèm**, **Gia hạn thời hạn lưu trữ**.
    3. Hiển thị thông tin hồ sơ tài liệu và nút thao tác trên chế độ xem dạng danh sách (List View).
    4. Đảm bảo toàn bộ luồng xem chi tiết và kích hoạt các modal con (`DocumentDetailsModal` $\rightarrow$ `EditDocumentMetadataModal`, `ReplaceDocumentFileModal`, `ExtendRetentionModal`) hoạt động mượt mà.

---

## 2. Chi tiết các giải pháp kỹ thuật cần triển khai

### Giải pháp 1: Bổ sung Khối hiển thị Hồ sơ tài liệu & Nút xem chi tiết trên Card (Grid View)
- **Vị trí:** Trong `DriveView.tsx` tại phần render file card dạng lưới (dòng ~925).
- **Thiết kế:**
  - Nếu `file.metadata` tồn tại (tài liệu đã nộp qua phân hệ Document Submission):
    - Hiển thị badge: `🏷️ Thông tin về tệp` kèm năm phát hành `Năm {file.metadata.releaseYear}`.
    - Hiển thị Tiêu đề tài liệu (`file.metadata.title`) in đậm, nổi bật hơn tên tệp gốc.
    - Hiển thị Tác giả (`file.metadata.author`), Tóm tắt ngắn (`file.metadata.abstract`), và các thẻ từ khóa (`#tag`).
    - Nút bấm trực quan:
      ```tsx
      <button
        type="button"
        onClick={(e) => {
          e.stopPropagation();
          docModals.openDetails(file.id);
        }}
        className="mt-2 w-full py-1.5 text-xs font-semibold text-emerald-700 bg-emerald-50 hover:bg-emerald-100 rounded-lg flex items-center justify-center gap-1.5 transition-colors cursor-pointer"
        title="Xem chi tiết hồ sơ tài liệu và chỉnh sửa"
      >
        <FileText className="w-3.5 h-3.5" />
        <span>Thông tin về tệp</span>
      </button>
      ```

### Giải pháp 2: Chuẩn hóa Menu 3 chấm (`...`) bằng `DocumentContextMenu`
- **Vị trí:** Thay thế menu xổ xuống thủ công ở góc trên bên phải card (Grid View) và cột Thao tác (List View).
- **Hành động cung cấp:**
  1. 📄 **Xem chi tiết thông tin** (`docModals.openDetails(file.id)`)
  2. ✏️ **Sửa thông tin tệp** (`docModals.openEdit(file.id)`)
  3. 🔄 **Thay thế tệp mới** (`docModals.openReplace(file.id, file.name)`)
  4. ⏰ **Gia hạn lưu trữ** (`docModals.openExtend(file.id)`)
  5. 🔗 **Chia sẻ**, ⭐ **Gắn dấu sao**, ✏️ **Đổi tên**, 🗑️ **Xóa vào thùng rác**

### Giải pháp 3: Nâng cấp chế độ xem Danh sách (List View)
- Trong bảng danh sách tệp (`DriveView.tsx` dòng ~1180):
  - Hiển thị kèm Tiêu đề tài liệu (`file.metadata?.title`) dưới tên file vật lý.
  - Cột thao tác có nút xanh icon `FileText` và menu 3 chấm mở nhanh các chức năng chỉnh sửa.

---

## 3. Các bước thực hiện cụ thể

| Bước | Tệp tin tác động | Mô tả công việc |
| :--- | :--- | :--- |
| **Bước 1** | `Cloud-DMS-FE/src/features/user/views/DriveView.tsx` | Cập nhật thân Card Grid View: Thêm khối hiển thị Metadata (`title`, `author`, `abstract`, `keywords`) và nút bấm lớn `[Thông tin về tệp]`. |
| **Bước 2** | `Cloud-DMS-FE/src/features/user/views/DriveView.tsx` | Khắc phục menu 3 chấm: Đưa `DocumentContextMenu` ra ngoài điều kiện `isReadOnly` để người dùng cá nhân sử dụng đầy đủ 4 tính năng. |
| **Bước 3** | `Cloud-DMS-FE/src/features/user/views/DriveView.tsx` | Cập nhật List View: Hiển thị tiêu đề tài liệu và nút thao tác hồ sơ tệp. |
| **Bước 4** | Kiểm thử & Build Frontend | Chạy `npm run build` kiểm tra kiểu dữ liệu, kiểm tra luồng click mở Modal chi tiết, chỉnh sửa tiêu đề/tác giả, thay thế tệp và gia hạn lưu trữ. |

---

## 4. Tiêu chí nghiệm thu (DoD)

1. [ ] Tệp `test-document-200mb.pdf` (và mọi tệp có metadata) trên màn hình My Drive hiển thị đầy đủ Tiêu đề, Tác giả, Năm phát hành và nút bấm **"Thông tin về tệp"**.
2. [ ] Bấm nút mở đúng modal **Chi tiết thông tin tệp** (`DocumentDetailsModal`).
3. [ ] Từ `DocumentDetailsModal`, các nút **"Sửa thông tin tệp"**, **"Thay thế tệp"**, **"Gia hạn lưu trữ"** mở đúng modal tương ứng và cập nhật thành công.
4. [ ] Menu 3 chấm (`...`) trên Card có đầy đủ các tùy chọn quản lý tài liệu.
5. [ ] Frontend biên dịch sạch 100%, không phát sinh lỗi.
