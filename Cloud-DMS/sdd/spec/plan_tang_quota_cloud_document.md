# Plan nghiệp vụ: Yêu cầu tăng quota dung lượng, dự án Cloud Document

| Mục | Nội dung |
|---|---|
| Phiên bản | 0.1 (bản nháp) |
| Ngày | 25/10/2026 |
| Trạng thái | Chờ xác nhận các điểm ở mục 10 trước khi chốt |

---

## 1. Mục tiêu

Cho phép người dùng trong hệ thống Cloud Document tự gửi yêu cầu tăng dung lượng lưu trữ (quota) lên cấp quản trị phía trên. Người duyệt chỉ được cấp trong phạm vi quota còn lại của chính họ. Khi yêu cầu được duyệt, quota được cập nhật tự động trong hệ thống.

Đây là tính năng mới, hiện chưa có quy trình thay thế.

## 2. Phạm vi

**Trong phạm vi phiên bản đầu (v1):**
- Tạo, xem và huỷ request tăng quota.
- Duyệt đủ, duyệt một phần hoặc từ chối request.
- Cập nhật quota tự động khi được duyệt; tự động trả về mức cũ khi hết thời hạn tạm thời.
- Thông báo qua in-app và email.
- Lưu lịch sử toàn bộ request và thay đổi quota.
- Tự động tạo folder tương ứng trên kho lưu trữ bên ngoài (Google Drive / OneDrive) khi tạo tài khoản.

**Ngoài phạm vi (v1):**
- Chi phí, ngân sách, phê duyệt của phòng tài chính.
- Dashboard tổng hợp cho admin (chưa xác nhận, xem mục 10).

## 3. Phân cấp và quota

Hệ thống có 4 cấp, quota đi từ trên xuống:

| Vai trò | Nhận quota từ | Cấp quota cho | Người duyệt request tăng quota |
|---|---|---|---|
| System admin | Kho lưu trữ bên ngoài (Google Drive / OneDrive) | Tenant admin | Chưa xác định (xem mục 10) |
| Tenant admin | System admin | Department admin | System admin (suy luận, cần xác nhận) |
| Department admin | Tenant admin | User (nhân viên) | Tenant admin |
| User (nhân viên) | Department admin | Không | Department admin |

**Nguyên tắc cốt lõi:** người duyệt chỉ được cấp tối đa bằng quota còn lại của chính họ.

## 4. Thuật ngữ

- **Quota:** dung lượng lưu trữ được cấp cho một tài khoản, đơn vị GB.
- **Quota còn lại:** quota được cấp của một tài khoản trừ đi tổng quota đã cấp cho cấp dưới (giả định, xem mục 10).
- **Request tăng quota:** yêu cầu của người dùng xin thêm quota.
- **Người yêu cầu:** người tạo request.
- **Người duyệt:** cấp trên trực tiếp của người yêu cầu, xác định theo cấu trúc tổ chức (BR-08).
- **Quota tạm thời:** quota tăng có ngày kết thúc; hết hạn thì tự động trở về mức trước khi tăng.

## 5. Quy tắc nghiệp vụ

| Mã | Quy tắc |
|---|---|
| BR-01 | Mỗi người yêu cầu chỉ có tối đa một request ở trạng thái "Chờ duyệt" cho cùng một loại quota. |
| BR-02 | Mức yêu cầu thêm không được vượt mức tăng tối đa cho mỗi lần: [giá trị cần xác nhận]. |
| BR-03 | Thời hạn là tạm thời (có ngày kết thúc, tối đa [số ngày cần xác nhận]) hoặc vĩnh viễn. |
| BR-04 | Lý do là bắt buộc. |
| BR-05 | Người duyệt chỉ được duyệt tối đa bằng quota còn lại của mình. Nếu không đủ, người duyệt chỉ có thể duyệt một phần hoặc từ chối. Muốn cấp đủ thì phải tự gửi request lên cấp trên trước. |
| BR-06 | Người yêu cầu được huỷ request khi request còn ở trạng thái "Chờ duyệt". |
| BR-07 | Từ chối bắt buộc có lý do. Người yêu cầu nhận thông báo kèm lý do. |
| BR-08 | Người duyệt là người đã tạo tài khoản của người yêu cầu. Thông tin cấp trên được xác định và hiển thị khi tài khoản được tạo (ví dụ: khi Tenant admin tạo Department admin). |
| BR-09 | Khi duyệt: quota của người yêu cầu tăng đúng mức được duyệt, quota còn lại của người duyệt giảm tương ứng. Việc này được thực hiện tự động trong hệ thống. |
| BR-10 | Khi hết thời hạn tạm thời, quota tự động trở về mức trước khi tăng. |
| BR-11 | Mọi request và thay đổi quota đều được lưu lịch sử. |
| BR-12 | Sau khi request trước đã được huỷ hoặc xử lý xong (duyệt, duyệt một phần, từ chối), người yêu cầu có thể tạo request mới. (Diễn giải, cần xác nhận.) |

## 6. Luồng nghiệp vụ

### 6.1 Luồng chính

1. Người yêu cầu mở màn hình quota và chọn "Yêu cầu tăng quota". Hệ thống gợi ý tạo request khi quota đã dùng đến 90% hoặc 100%.
2. Người yêu cầu nhập:
   - **Loại quota** (hệ thống điền sẵn)
   - **Mức hiện tại** (hệ thống điền sẵn, không sửa được)
   - **Mức yêu cầu thêm**
   - **Thời hạn:** tạm thời (chọn ngày kết thúc) hoặc vĩnh viễn
   - **Lý do** (bắt buộc)
3. Hệ thống kiểm tra BR-01 đến BR-04. Nếu không hợp lệ thì báo lỗi và không gửi.
4. Gửi thành công thì request ở trạng thái "Chờ duyệt". Người duyệt nhận thông báo (in-app và email).
5. Người duyệt xem request và chọn một trong ba:
   - **Duyệt đủ:** mức duyệt bằng mức yêu cầu (phải nhỏ hơn hoặc bằng quota còn lại)
   - **Duyệt một phần:** mức duyệt nhỏ hơn mức yêu cầu (phải nhỏ hơn hoặc bằng quota còn lại)
   - **Từ chối:** nhập lý do
6. Hệ thống cập nhật quota (BR-09), ghi lịch sử và thông báo người yêu cầu.

### 6.2 Luồng ngoại lệ

| Mã | Tình huống | Xử lý |
|---|---|---|
| E-01 | Người yêu cầu huỷ khi request còn "Chờ duyệt" | Chuyển sang "Đã huỷ", ghi lịch sử. Người duyệt không còn xử lý được request này. |
| E-02 | Người duyệt chưa xử lý sau 3 ngày | Hệ thống nhắc người duyệt. |
| E-03 | Chưa xử lý sau M ngày (đề xuất M = 7) | Leo thang lên cấp trên của người duyệt. |
| E-04 | Quota còn lại của người duyệt không đủ | Hệ thống không cho duyệt vượt mức. Người duyệt chọn duyệt một phần hoặc từ chối. |
| E-05 | Hết thời hạn quota tạm thời | Hệ thống tự trả về mức cũ, thông báo người dùng và ghi lịch sử. |

## 7. Trạng thái

**Request:**

| Trạng thái | Ý nghĩa |
|---|---|
| Chờ duyệt | Đã gửi, chưa được xử lý |
| Đã duyệt | Được duyệt đủ mức yêu cầu |
| Duyệt một phần | Được duyệt thấp hơn mức yêu cầu |
| Từ chối | Bị từ chối, có lý do |
| Đã huỷ | Người yêu cầu tự huỷ |

**Quota tạm thời (sau khi duyệt):** Đang hiệu lực → Đã hết hạn (tự động trả về mức cũ).

## 8. User story và tiêu chí chấp nhận

**US-01: Gửi request tăng quota**
Là người dùng, tôi muốn gửi request tăng quota để có thêm dung lượng khi cần.
- Hiển thị quota hiện tại và không cho sửa.
- Thiếu lý do thì không gửi được.
- Mức yêu cầu vượt giới hạn BR-02 thì báo lỗi.
- Đã có request "Chờ duyệt" cùng loại thì không cho tạo mới.

**US-02: Huỷ request**
Là người dùng, tôi muốn huỷ request khi chưa được xử lý.
- Nút huỷ chỉ hiện khi trạng thái là "Chờ duyệt".
- Sau khi huỷ, người duyệt không còn thao tác được trên request đó.

**US-03: Xử lý request của cấp dưới**
Là người duyệt, tôi muốn duyệt đủ, duyệt một phần hoặc từ chối request của cấp dưới trực tiếp.
- Chỉ thấy request của cấp dưới trực tiếp.
- Mức duyệt không vượt quota còn lại.
- Từ chối bắt buộc có lý do.
- Sau khi xử lý, quota và lịch sử được cập nhật.

**US-04: Thông báo kết quả**
Là người yêu cầu, tôi muốn biết kết quả của request.
- Gửi in-app và email khi request được duyệt, duyệt một phần hoặc từ chối.
- Nội dung có mức được duyệt. Nếu bị từ chối thì có lý do.

**US-05: Nhắc và leo thang**
Là người duyệt, tôi muốn được nhắc khi có request chưa xử lý.
- Nhắc sau 3 ngày chưa xử lý.
- Leo thang sau M ngày (xem mục 10).

**US-06: Tự động trả quota khi hết hạn**
Là hệ thống, tôi cần trả quota về mức cũ khi hết thời hạn tạm thời.
- Đúng ngày kết thúc, quota về mức trước khi tăng.
- Người dùng được thông báo và sự kiện được ghi lịch sử.

**US-07: Xem lịch sử**
Là admin, tôi muốn xem lịch sử request và thay đổi quota.
- Mỗi bản ghi có: người yêu cầu, người duyệt, loại quota, mức cũ, mức yêu cầu, mức được duyệt, thời hạn, trạng thái, lý do, thời điểm.

**US-08: Tạo folder trên kho lưu trữ**
Là admin, khi tạo tài khoản cấp dưới, tôi muốn folder tương ứng được tạo tự động trên kho lưu trữ (xem mục 9).

## 9. Đồng bộ folder trên kho lưu trữ bên ngoài

Mỗi tài khoản được tạo sẽ có một folder trong kho lưu trữ của System admin (Google Drive hoặc OneDrive), lồng theo cấu trúc tổ chức:

```
Kho lưu trữ của System admin (Google Drive / OneDrive)
└── [Tên Tenant admin]
    └── [Tên Department admin]
        └── [Tên User]
```

| Sự kiện | Hành động |
|---|---|
| System admin tạo Tenant admin | Tạo folder [tên Tenant admin] ở thư mục gốc |
| Tenant admin tạo Department admin | Tạo folder [tên Department admin] trong folder Tenant admin |
| Department admin tạo User | Tạo folder [tên User] trong folder Department admin |

Trường hợp tên folder trùng, tài khoản bị đổi tên hoặc bị xóa: xem câu hỏi mở số 9.

## 10. Điểm cần xác nhận trước khi chốt

**Nhóm A: Nghiệp vụ**

1. **Ai duyệt khi Tenant admin xin thêm quota?** Mình đang suy luận là System admin.
2. **Quota của System admin có tăng được không?** Ví dụ mua thêm dung lượng từ Google hoặc Microsoft có nằm trong hệ thống này không, hay là ngoài phạm vi?
3. **"Loại quota" nghĩa là gì?** Mình đang hiểu là kho lưu trữ (Google Drive hoặc OneDrive). Có loại nào khác không?
4. **Giá trị cụ thể:** mức tăng tối đa mỗi lần (BR-02), thời hạn tạm thời tối đa (BR-03), số ngày leo thang M (E-03). Mình đề xuất M = 7 để bạn chỉnh.
5. **Khi duyệt một phần,** người yêu cầu có được chấp nhận hay từ chối phần được duyệt không? Mặc định đề xuất: không, chỉ nhận thông báo.
6. **Quota còn lại của người duyệt được tính thế nào?** Mình giả định: quota được cấp trừ đi tổng quota đã cấp cho cấp dưới. Cách khác là trừ theo dung lượng đã dùng. Bạn chọn cách nào?
7. **Khi quota tạm thời hết hạn mà dữ liệu đang dùng vượt mức cũ,** xử lý thế nào? Mình đề xuất: không xoá dữ liệu, chỉ chặn tạo mới hoặc tải lên cho đến khi dưới mức cũ.
8. **Khi người duyệt bị xoá hoặc đổi vai trò,** request đang chờ chuyển cho ai? Đề xuất: chuyển lên cấp trên của người duyệt cũ.
9. **Khi tài khoản bị xoá, đổi tên, hoặc trùng tên folder,** folder và quota xử lý thế nào?
10. **Xác nhận BR-12:** người yêu cầu được tạo request mới sau khi request cũ đã huỷ hoặc được xử lý xong. Đúng ý bạn không?

**Nhóm B: Kỹ thuật (cần team dev xác nhận)**

11. **Cơ chế thực thi quota trên Google Drive / OneDrive.** Theo hiểu biết của mình, hai nền tảng này không có giới hạn dung lượng riêng cho từng folder con như một tính năng gốc. Vậy quota sẽ được theo dõi và chặn ở tầng ứng dụng (đếm dung lượng qua API), hay có cơ chế khác? Đây là điểm ảnh hưởng lớn nhất đến độ phức tạp kỹ thuật, cần xác nhận trước khi ước lượng.
12. **Đồng bộ hai chiều.** Nếu người dùng tự thay đổi dung lượng trực tiếp trên Google Drive hoặc OneDrive, hệ thống có cần biết không?

## 11. Tiêu chí hoàn thành plan

- Bạn đã trả lời các điểm ở mục 10, đặc biệt là nhóm A (1, 2, 3, 6) và nhóm B (11).
- Các giá trị số ở BR-02, BR-03 và E-03 đã được chốt.
- Sau khi chốt, plan được cập nhật lên v1.0 và chuyển sang bước thiết kế màn hình và API.
