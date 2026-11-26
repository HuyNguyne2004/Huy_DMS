# Task list: Chức năng yêu cầu tăng quota, dự án Cloud Document

| Mục | Nội dung |
|---|---|
| Nguồn | plan_tang_quota_cloud_document.md (v0.1, bản nháp) |
| Ngày tạo | 25/10/2026 |
| Trạng thái | Chưa bắt đầu |

## Cách đọc file

- **T-xx** là task. **Q-xx** là câu hỏi mở cần bạn trả lời.
- **BR, E, US** là mã quy tắc, luồng ngoại lệ và user story trong plan.
- **⛔ Q-xx** nghĩa là task chỉ làm được sau khi câu hỏi đó được chốt. Task không có ⛔ có thể bắt đầu ngay.
- **Xong khi** là tiêu chí để đóng task.

---

## Câu hỏi mở cần chốt trước

| Mã | Câu hỏi | Ở plan |
|---|---|---|
| Q-1 | Ai duyệt khi Tenant admin xin thêm quota? | Mục 10, câu 1 |
| Q-2 | Quota của System admin có tăng được trong hệ thống này không? | Mục 10, câu 2 |
| Q-3 | "Loại quota" là gì, có ngoài kho lưu trữ không? | Mục 10, câu 3 |
| Q-4 | Giá trị cụ thể: mức tăng tối đa (BR-02), thời hạn tối đa (BR-03), số ngày leo thang M (E-03) | Mục 10, câu 4 |
| Q-5 | Khi duyệt một phần, người yêu cầu có chấp nhận hay từ chối không? | Mục 10, câu 5 |
| Q-6 | Cách tính quota còn lại của người duyệt | Mục 10, câu 6 |
| Q-7 | Xử lý thế nào khi dữ liệu đang vượt mức cũ sau khi quota tạm thời hết hạn | Mục 10, câu 7 |
| Q-8 | Request đang chờ xử lý thế nào khi người duyệt bị xoá hoặc đổi vai trò | Mục 10, câu 8 |
| Q-9 | Xử lý thế nào khi tên folder trùng, tài khoản đổi tên hoặc bị xoá | Mục 10, câu 9 |
| Q-10 | Xác nhận BR-12: được tạo request mới sau khi request cũ đã xử lý xong | Mục 10, câu 10 |
| Q-11 | Cơ chế thực thi quota trên Google Drive / OneDrive (theo dõi và chặn ở ứng dụng, hay cơ chế khác) | Mục 10, câu 11 |
| Q-12 | Có cần đồng bộ hai chiều khi người dùng tự đổi dung lượng trên Drive/OneDrive không | Mục 10, câu 12 |
| Q-13 | **Luồng cấp quota ban đầu khi tạo tài khoản cấp dưới.** Plan v0.1 chưa mô tả luồng này. Mặc định đề xuất: người tạo nhập mức cấp, không vượt quota còn lại của mình (cùng quy tắc BR-05). | Chưa có trong plan |

---

## Phase 0: Chuẩn bị

- [ ] **T-01** Chốt Q-1 đến Q-13 và cập nhật plan lên v1.0.
  *Xong khi:* plan không còn giả định nào chưa được xác nhận.
- [ ] **T-02** Khảo sát Google Drive API và Microsoft Graph (OneDrive): tạo folder bằng tài khoản dịch vụ, đếm dung lượng theo folder, giới hạn API.
  *Xong khi:* có tài liệu ngắn so sánh khả năng của hai nền tảng, dùng để trả lời Q-11.
- [ ] **T-03** Kiểm tra hệ thống Cloud Document hiện có: các bảng, service liên quan đến account, phân quyền, thông báo, scheduler.
  *Xong khi:* có danh sách điểm tích hợp và điểm trùng lặp với thiết kế mới.

## Phase 1: Dữ liệu và phân cấp

- [ ] **T-04** Model Account có `role` (System / Tenant / Department / User) và `parent_id`. *Tham chiếu:* BR-08.
  *Xong khi:* mỗi account (trừ System admin) có đúng một cấp trên, và không thể đổi cấp trên tuỳ ý.
- [ ] **T-05** Model Quota theo account và loại quota: `granted`, `allocated_to_children`, `remaining = granted − allocated`. *Chặn bởi:* ⛔ Q-3 (loại quota), ⛔ Q-6 (công thức).
  *Xong khi:* unit test cho công thức đúng với các kịch bản phân bổ.
- [ ] **T-06** Model QuotaRequest: người yêu cầu, người duyệt (snapshot lúc tạo), loại quota, mức hiện tại (snapshot), mức yêu cầu, mức được duyệt, thời hạn, lý do, trạng thái, thời điểm, người quyết định, lý do từ chối. *Tham chiếu:* mục 7.
  *Xong khi:* có đủ 5 trạng thái: Chờ duyệt, Đã duyệt, Duyệt một phần, Từ chối, Đã huỷ.
- [ ] **T-07** Model QuotaGrant cho quota tạm thời: request, account, mức tăng, `expires_at`, trạng thái `active` / `expired`. *Tham chiếu:* BR-03, BR-10.
- [ ] **T-08** Model QuotaHistory dạng chỉ thêm (append-only). *Tham chiếu:* BR-11.
  *Xong khi:* không có API nào sửa hoặc xoá bản ghi lịch sử.
- [ ] **T-09** Model Notification: kênh in-app / email, trạng thái đã đọc. *Tham chiếu:* US-04.

## Phase 2: Phân bổ quota ban đầu

- [ ] **T-10** Luồng cấp quota ban đầu khi tạo tài khoản cấp dưới. *Chặn bởi:* ⛔ Q-13. *Tham chiếu:* quy tắc chung ở mục 3.
  *Xong khi:* người tạo không cấp vượt quota còn lại của mình, và mức cấp được ghi vào `allocated` của người tạo.
- [ ] **T-11** Màn hình và API hiển thị quota: tổng, đã phân bổ cho cấp dưới, còn lại. *Chặn bởi:* ⛔ Q-11 (cột "đã dùng" lấy từ đâu).
  *Xong khi:* số liệu khớp với T-05.
- [ ] **T-12** Danh mục loại quota theo Q-3.
  *Chặn bởi:* ⛔ Q-3.
  *Xong khi:* mỗi request gắn đúng một loại quota.

## Phase 3: Tạo và huỷ request (US-01, US-02)

- [ ] **T-13** API tạo request: kiểm tra BR-01 đến BR-04, gán người duyệt là cấp trên, trạng thái ban đầu là "Chờ duyệt". *Chặn bởi:* ⛔ Q-4 (giá trị BR-02, BR-03). Phần kiểm tra BR-01 và BR-04 làm được ngay.
  *Xong khi:* mỗi quy tắc bị vi phạm đều trả lỗi rõ ràng; request hợp lệ được tạo đúng trạng thái.
- [ ] **T-14** Chặn tạo request khi người dùng không có cấp trên (ví dụ System admin). *Chặn bởi:* ⛔ Q-1.
  *Xong khi:* không tạo được request và hiển thị lý do.
- [ ] **T-15** API huỷ request khi đang "Chờ duyệt". *Tham chiếu:* BR-06, E-01.
  *Xong khi:* nếu người duyệt đang xử lý cùng lúc, chỉ một trong hai thao tác thành công, không có trạng thái mâu thuẫn.
- [ ] **T-16** Cho phép tạo request mới sau khi request trước đã xử lý xong. *Chặn bởi:* ⛔ Q-10. *Tham chiếu:* BR-12.
  *Xong khi:* BR-01 vẫn được giữ, không có hai request chờ cùng loại.
- [ ] **T-17** Màn hình người yêu cầu: nút "Yêu cầu tăng quota", form 5 trường, quota hiện tại chỉ đọc, báo lỗi dưới từng trường. *Tham chiếu:* US-01, mục 6.1.
  *Chặn bởi:* ⛔ Q-11 (phần gợi ý khi dùng 90% và 100%).
  *Xong khi:* không sửa được mức hiện tại; form báo lỗi đúng trường.

## Phase 4: Duyệt request (US-03)

- [ ] **T-18** API danh sách request chờ duyệt: chỉ trả về request có người duyệt là người đang đăng nhập. *Tham chiếu:* US-03.
  *Xong khi:* có test phân quyền, không lộ request của người khác.
- [ ] **T-19** API duyệt đủ và duyệt một phần, chạy trong một transaction và khoá dòng quota của người duyệt. *Tham chiếu:* BR-05, BR-09, E-04. *Chặn bởi:* ⛔ Q-5 (chỉ phần duyệt một phần, tuỳ cách người yêu cầu phản hồi).
  *Xong khi:* hai lần duyệt đồng thời không làm tổng phân bổ vượt quota còn lại. **Đây là điểm kiểm thử quan trọng nhất.**
- [ ] **T-20** Kiểm tra mức duyệt: không vượt mức yêu cầu, không vượt quota còn lại. *Tham chiếu:* E-04.
  *Xong khi:* duyệt vượt bị chặn và người duyệt thấy lý do.
- [ ] **T-21** API từ chối, lý do bắt buộc. *Tham chiếu:* BR-07.
  *Xong khi:* không từ chối được khi thiếu lý do.
- [ ] **T-22** Khi duyệt: tăng quota người yêu cầu, tăng `allocated` của người duyệt, tạo QuotaGrant nếu là tạm thời. *Tham chiếu:* BR-03, BR-09.
  *Xong khi:* nếu một bước lỗi thì toàn bộ được rollback.
- [ ] **T-23** Màn hình duyệt: danh sách, chi tiết, nút duyệt đủ / duyệt một phần / từ chối, hiển thị quota còn lại của người duyệt.
  *Xong khi:* không nhập được mức duyệt lớn hơn quota còn lại.

## Phase 5: Quota tạm thời (US-06)

- [ ] **T-24** Job định kỳ kiểm tra QuotaGrant đã hết hạn: trả quota về mức cũ, đổi trạng thái sang `expired`, ghi lịch sử, gửi thông báo. *Tham chiếu:* E-05, BR-10.
  *Xong khi:* chạy lại nhiều lần không trừ sai; ngày hết hạn tính theo múi giờ Asia/Saigon.
- [ ] **T-25** Khi trả quota hết hạn, giảm `allocated` của người duyệt tương ứng để hai bên khớp nhau. *Chặn bởi:* ⛔ Q-6. *Tham chiếu:* BR-09, BR-10.
  *Xong khi:* tổng phân bổ luôn khớp với tổng quota tạm thời còn hiệu lực.
- [ ] **T-26** Xử lý trường hợp dữ liệu đang vượt mức cũ khi quota hết hạn. *Chặn bởi:* ⛔ Q-7.
  *Xong khi:* hành vi đúng theo quyết định Q-7.

## Phase 6: Thông báo và nhắc (US-04, US-05)

- [ ] **T-27** Dịch vụ thông báo in-app và email, với các mẫu: có request mới, duyệt, duyệt một phần, từ chối (kèm lý do), hết hạn tạm thời. *Tham chiếu:* US-04, E-05.
  *Xong khi:* mỗi sự kiện gửi đúng người nhận và đúng nội dung.
- [ ] **T-28** Job nhắc người duyệt khi request chờ quá 3 ngày. *Tham chiếu:* E-02.
  *Xong khi:* không nhắc lặp quá tần suất đã cấu hình.
- [ ] **T-29** Job leo thang khi request chờ quá M ngày, chuyển lên cấp trên của người duyệt. *Tham chiếu:* E-03. *Chặn bởi:* ⛔ Q-4 (giá trị M).
  *Xong khi:* leo thang đúng một lần ở mỗi mốc, và người duyệt cũ vẫn thấy request.
- [ ] **T-30** Xử lý request đang chờ khi người duyệt bị xoá hoặc đổi vai trò. *Chặn bởi:* ⛔ Q-8.
  *Xong khi:* không còn request "mồ côi" ở trạng thái chờ.

## Phase 7: Lịch sử (US-07)

- [ ] **T-31** Ghi lịch sử cho mọi sự kiện: tạo, huỷ, duyệt, duyệt một phần, từ chối, cấp quota ban đầu, trả quota hết hạn, leo thang. *Tham chiếu:* BR-11.
  *Xong khi:* mỗi bản ghi có đủ các trường nêu ở US-07.
- [ ] **T-32** Màn hình và API xem lịch sử theo tài khoản và theo request, lọc theo thời gian và trạng thái. *Tham chiếu:* US-07.
  *Xong khi:* người dùng chỉ thấy lịch sử liên quan đến mình. *Giả định:* người liên quan là người yêu cầu, người duyệt và cấp trên của họ. Cần xác nhận khi chốt T-01.

## Phase 8: Đồng bộ folder trên kho lưu trữ (US-08, mục 9)

- [ ] **T-33** Adapter cho Google Drive và OneDrive: tạo folder, kiểm tra folder đã tồn tại, lấy dung lượng. *Chặn bởi:* ⛔ Q-11.
  *Xong khi:* có test chạy được trên tài khoản thử nghiệm của cả hai nền tảng.
- [ ] **T-34** Tự tạo folder khi tạo Tenant admin, Department admin, User, đúng thư mục cha. Gọi lại không tạo folder trùng. Lưu `folder_id` vào account. *Tham chiếu:* mục 9. *Phụ thuộc:* T-33.
  *Xong khi:* cấu trúc folder khớp sơ đồ ở mục 9.
- [ ] **T-35** Xử lý lỗi khi tạo folder: thử lại có giãn cách. Nếu vẫn lỗi thì đánh dấu account là "chờ tạo folder" và cho admin thử lại. *Chặn bởi:* ⛔ Q-9.
  *Giả định:* tài khoản vẫn được tạo khi folder lỗi.
  *Xong khi:* lỗi API không làm hỏng việc tạo tài khoản.
- [ ] **T-36** Quy tắc tên folder trùng, đổi tên và xoá tài khoản. *Chặn bởi:* ⛔ Q-9.
  *Xong khi:* quy tắc được ghi lại và có test.
- [ ] **T-37** Thực thi quota ở tầng ứng dụng: đếm dung lượng và chặn tải lên khi vượt quota. *Chặn bởi:* ⛔ Q-11 (chỉ làm nếu Q-11 chọn cách này).
  *Xong khi:* khi vượt quota, thao tác tải lên bị từ chối kèm thông báo rõ.
- [ ] **T-38** Đồng bộ hai chiều dung lượng với Drive / OneDrive. *Chặn bởi:* ⛔ Q-12 (chỉ làm nếu Q-12 chọn có).
  *Xong khi:* theo đúng quyết định Q-12.

## Phase 9: Kiểm thử

- [ ] **T-39** Unit test cho BR-01 đến BR-12 và công thức quota còn lại.
- [ ] **T-40** Test đồng thời cho duyệt và huỷ (T-15, T-19).
- [ ] **T-41** Test job hết hạn, job nhắc và job leo thang bằng đồng hồ giả. Kiểm tra múi giờ Asia/Saigon.
- [ ] **T-42** Integration test với Google Drive và OneDrive trên môi trường thử nghiệm. *Chặn bởi:* ⛔ Q-11.
- [ ] **T-43** Test E2E các luồng: User → Department admin, Department admin → Tenant admin, Tenant admin → System admin. Các nhánh: huỷ, từ chối, duyệt một phần, không đủ quota, hết hạn.
- [ ] **T-44** UAT với BA và người dùng đại diện, kiểm tra US-01 đến US-08.

## Phase 10: Triển khai

- [ ] **T-45** Feature flag, bật theo từng tenant, bật dần.
- [ ] **T-46** Tài liệu ngắn cho người dùng và admin.
- [ ] **T-47** Theo dõi sau khi bật: số request, thời gian xử lý trung bình, lỗi tạo folder, job nào thất bại.

---

## Thứ tự thực hiện

1. **Phase 0:** T-02 và T-03 làm ngay. T-01 chờ bạn trả lời câu hỏi.
2. **Phase 1:** làm được gần hết. Chỉ T-05 phụ thuộc Q-3 và Q-6.
3. **Phase 3 và 4:** làm được phần lõi. Phần giới hạn giá trị và duyệt một phần chờ Q-4 và Q-5.
4. **Phase 2, 5, 6:** chờ Q-4, Q-6, Q-7, Q-8, Q-13.
5. **Phase 8:** chờ Q-11. T-02 là bước giải Q-11 nhanh nhất.
6. **Phase 9 và 10:** làm sau khi các phase trước xong.

## Việc có thể làm ngay (không bị chặn)

T-02, T-03, T-04, T-06, T-07, T-08, T-09, T-13 (phần kiểm tra BR-01 và BR-04), T-15, T-18, T-20, T-21, T-22, T-27, T-31.

## Rủi ro chính

- **Q-11:** nếu Drive và OneDrive không có giới hạn dung lượng theo folder, phải xây cơ chế đếm và chặn riêng. Điều này ảnh hưởng nhiều nhất đến lịch và độ chính xác.
- **Race condition khi duyệt (T-19):** phải có test đồng thời trước khi bật tính năng.
- **Lệch số liệu:** quota trong hệ thống có thể lệch với quota thực trên kho lưu trữ (Q-12).
- **Folder lỗi (T-35):** tài khoản có thể tồn tại mà chưa có folder, cần có cơ chế nhắc và thử lại.
