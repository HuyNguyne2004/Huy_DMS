# Kế hoạch: Tích hợp nút "Nộp tài liệu" vào màn hình Người dùng (User Workspace - My Drive)

## 1. Bối cảnh & Mục tiêu

- **Hiện trạng:** 
  - Tại màn hình **Quản lý phòng ban** (`DepartmentFilesView.tsx`), nút **"Nộp tài liệu"** màu xanh ngọc (Emerald) đã được tích hợp đầy đủ, hỗ trợ người dùng nộp tài liệu kèm siêu dữ liệu (Metadata: Tiêu đề, Tác giả, Năm/tháng/ngày phát hành, Thời hạn lưu trữ, Tóm tắt, Từ khóa...).
  - Tại màn hình **Người dùng / My Drive** (`src/features/user/views/DriveView.tsx`), toolbar mới chỉ có nút `+ Mới` (với các tùy chọn: Thư mục mới, Tải tệp lên thô không có metadata, Tải thư mục lên). 
  - Mặc dù `DriveView.tsx` đã nhúng sẵn hook `useDocumentModals` và container `<DocumentModalsContainer />`, giao diện người dùng vẫn chưa có nút bấm trực tiếp để kích hoạt modal nộp tài liệu này.

- **Mục tiêu:**
  - Bổ sung nút **"Nộp tài liệu"** vào thanh công cụ chính và menu hành động của màn hình **Tài liệu & My Drive** (`DriveView.tsx`).
  - Tự động nhận diện thư mục hiện tại (`currentFolderId`) khi nộp.
  - Tự động làm mới danh sách tài liệu (`onRefreshItems`) ngay sau khi nộp thành công mà không cần tải lại trang.
  - Thêm nút hành động nhanh tại vùng trạng thái trống (Empty State: *"Không tìm thấy tài liệu nào"*).

---

## 2. Chi tiết các điểm cần thay đổi trên giao diện

### Vị trí 1: Thanh công cụ chính (Primary Action Bar)
- **Vị trí:** Đặt cạnh nút `+ Mới` trên thanh công cụ của `DriveView.tsx` (dòng ~436).
- **Thiết kế:**
  ```tsx
  <button
    onClick={() => docModals.openSubmission()}
    className="inline-flex items-center gap-2 px-4 py-2 bg-emerald-600 hover:bg-emerald-700 text-white rounded-full text-sm font-semibold shadow-xs hover:shadow-sm transition-all active:scale-[0.98] cursor-pointer"
    title="Nộp tài liệu kèm thông tin mô tả chuẩn hóa (Tiêu đề, Tác giả, Ngày ban hành, Thời hạn lưu...)"
  >
    <FileText className="w-4 h-4 stroke-[2.2]" />
    <span>Nộp tài liệu</span>
  </button>
  ```

### Vị trí 2: Tùy chọn trong Dropdown Menu `+ Mới`
- **Vị trí:** Bên trong menu xổ xuống khi bấm nút `+ Mới` (dòng ~460).
- **Thiết kế:** Thêm tùy chọn nổi bật có icon `<FileText />`:
  ```tsx
  <button
    onClick={() => {
      setIsNewMenuOpen(false);
      docModals.openSubmission();
    }}
    className="flex items-center gap-3 w-full px-4 py-2.5 text-sm text-emerald-700 hover:bg-emerald-50 transition-colors text-left cursor-pointer font-medium"
  >
    <FileText className="w-4 h-4 text-emerald-600 shrink-0" />
    <span>Nộp tài liệu mới</span>
  </button>
  ```

### Vị trí 3: Vùng trạng thái trống (Empty State CTA)
- **Vị trí:** Khi thư mục chưa có file nào (dòng ~608).
- **Thiết kế:** Thêm 2 nút bấm thao tác nhanh ngay dưới dòng mô tả:
  - Nút **"Nộp tài liệu"** (Màu xanh ngọc Emerald).
  - Nút **"Tải tệp lên"** (Tải file thông thường).

---

## 3. Các bước triển khai cụ thể

| Bước | Tệp tin tác động | Mô tả công việc |
| :--- | :--- | :--- |
| **Bước 1** | `Cloud-DMS-FE/src/features/user/views/DriveView.tsx` | Import thêm icon `FileText` từ `lucide-react`. |
| **Bước 2** | `Cloud-DMS-FE/src/features/user/views/DriveView.tsx` | Thêm nút **"Nộp tài liệu"** vào Toolbar bên cạnh nút `+ Mới`. |
| **Bước 3** | `Cloud-DMS-FE/src/features/user/views/DriveView.tsx` | Bổ sung mục **"Nộp tài liệu mới"** vào danh sách Dropdown Menu `+ Mới`. |
| **Bước 4** | `Cloud-DMS-FE/src/features/user/views/DriveView.tsx` | Bổ sung nút bấm hành động nhanh tại vùng Empty State (`Không tìm thấy tài liệu nào`). |
| **Bước 5** | Kiểm thử giao diện & luồng nộp | Kiểm tra nút bấm hiển thị đẹp mắt, mở modal thành công, tự động gắn `currentFolderId` và làm mới danh sách sau khi nộp tệp (cả tệp nhỏ $\le$ 50MB và tệp 200MB vừa tạo). |

---

## 4. Tiêu chí nghiệm thu (DoD)

1. [x] Màn hình **Tài liệu & My Drive** của User có nút màu xanh **"Nộp tài liệu"** với icon tài liệu chuẩn.
2. [x] Bấm nút mở đúng modal **"Tạo Hồ Sơ Tài Liệu Mới"** (`DocumentSubmissionModal`).
3. [x] Thêm tùy chọn "Nộp tài liệu mới" bên trong Dropdown menu `+ Mới`.
4. [x] Thêm nút hành động nhanh tại vùng Empty State khi chưa có tài liệu.
5. [x] Đã build kiểm tra Frontend sạch 100% không có lỗi TypeScript hay Vite bundling.
