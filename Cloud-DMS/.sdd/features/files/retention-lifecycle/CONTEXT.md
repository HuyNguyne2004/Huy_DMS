# SDD Phase 0: Context Discovery — Uploader-Driven File Retention & Expiration Lifecycle (Thời Hạn Lưu Trữ Do Người Tải Lên Quyết Định)

- **Feature Slug:** `file-retention-lifecycle`
- **Module:** `Core Document Management / Storage Subsystem`
- **Version:** `2.0.0`
- **Scope:** Khảo sát bối cảnh, ranh giới và quy trình quản lý thời hạn lưu trữ tệp tin do Người tải lên quyết định (Uploader-Driven File Retention Policy): Ai tải tệp lên người đó tự quyết định số ngày lưu trữ (`RetentionDays`), loại bỏ hoàn toàn cơ chế thời hạn phòng ban của Trưởng phòng; áp dụng giá trị mặc định (30 ngày) khi không chọn; chủ sở hữu có quyền gia hạn; quét nền gửi thông báo trước 7 ngày; khi đến hạn (`ExpiresAt <= UtcNow`), tự động xóa vĩnh viễn trực tiếp trên Cloud Storage và CSDL để giải phóng Quota ngay lập tức; TenantAdmin giám sát Quota tập trung.
- **Status:** `PENDING HUMAN REVIEW`
- **Spec Depth Baseline:** `DETAILED`
- **Risk Posture:** `HIGH`
- **Review Route:** `Architecture & Security Review Mandatory`
- **Decision Owner:** Tech Lead & Security Lead (@arch-board)

---

## 1. Intent Packet (Mục tiêu Cốt lõi)

### WHAT (Hệ thống cần làm gì ở góc độ người dùng & nghiệp vụ)
1. **Thời hạn lưu trữ do Người tải lên tự quyết định 100% (Uploader-Driven Retention):**
   - Loại bỏ hoàn toàn quyền quyết định thời hạn của Trưởng phòng (`DepartmentAdmin`). Bỏ endpoint `PUT /api/department/retention-policy`.
   - Bất kỳ người dùng nào khi tải tệp tin lên hệ thống (dù là upload file thô hay nộp tài liệu kèm metadata) đều được quyền **chủ động chỉ định số ngày lưu trữ (`RetentionDays >= 1`)** phù hợp với mục đích sử dụng của tệp tin đó.
2. **Giá trị mặc định an toàn khi không chọn (Default Fallback):**
   - Nếu người dùng không nhập hoặc bỏ trống `RetentionDays`, hệ thống tự động gán giá trị mặc định của hệ thống (mặc định 30 ngày đọc từ cấu hình).
   - Đảm bảo 100% tệp tin trên hệ thống đều có mốc hết hạn `ExpiresAt = UtcNow + retentionDays`, không có tệp nào bị bỏ quên gây lãng phí Quota.
3. **Quyền gia hạn thời gian lưu trữ của Chủ sở hữu (Retention Extension):**
   - Người tải lên (chủ sở hữu tệp) có quyền gửi yêu cầu gia hạn thêm số ngày lưu trữ bất kỳ lúc nào qua `POST /api/files/{id}/extend-retention`.
4. **Cảnh báo trước 7 ngày gửi trực tiếp tới Người tải lên:**
   - Tác vụ quét nền tự động rà soát các tệp sắp hết hạn trước 7 ngày.
   - Gửi thông báo In-App nhắc nhở riêng cho Uploader/Owner để tải về sao lưu máy cá nhân hoặc bấm gia hạn.
   - Gửi 01 thông báo Quota tổng hợp cho TenantAdmin để theo dõi dung lượng tổ chức.
5. **Tự động Xóa Vĩnh Viễn Khi Đến Hạn (Hard Purge on Expiry):**
   - Khi tệp tin chạm mốc `ExpiresAt <= UtcNow`, hệ thống tự động **xóa vĩnh viễn luôn** trên Cloud Storage (Google Drive / S3 / MinIO) và CSDL, hoàn Quota ngay lập tức, không đưa vào Thùng rác.
6. **Giám sát Quota & Dọn dẹp sớm cho TenantAdmin:**
   - TenantAdmin truy cập trang quản trị danh sách tệp tin sắp/đã hết hạn (`GET /api/files/expiring`) trên toàn tổ chức để theo dõi Quota và chủ động dọn dẹp sớm nếu cần.

### WHY (Tại sao cần tính năng này & giải quyết vấn đề gì)
- **Tôn trọng quyền chủ động của người tạo tài liệu:** Người trực tiếp tạo ra hoặc tải tệp lên là người hiểu rõ nhất tài liệu đó cần lưu trữ trong bao lâu (tệp nháp tạm vài ngày vs tài liệu nghiên cứu nhiều tháng/năm). Việc để Trưởng phòng áp đặt một con số chung cho cả phòng ban là không thực tế và gây phiền toái.
- **Giải phóng Quota triệt để (Zero-Waste Storage):** Tệp hết hạn được tiêu hủy dứt điểm trên Cloud Storage và CSDL, giúp tổ chức tiết kiệm chi phí đám mây tối đa.
- **Tránh mất dữ liệu bất ngờ:** Luôn có cảnh báo trước 7 ngày để người dùng kịp tải về máy cá nhân hoặc bấm gia hạn.

---

## 2. Actors & Roles

| Tác nhân / Vai trò | Trách nhiệm & Quyền hạn đối với Retention |
| :--- | :--- |
| **Uploader / Owner (Người tải lên)** | **Toàn quyền quyết định thời hạn của tệp mình tải lên:** Chọn `RetentionDays` khi upload; nhận thông báo nhắc nhở trước 7 ngày; chủ động tải backup hoặc gia hạn (`extend-retention`). Xem danh sách file sắp hết hạn của mình (`GET /api/files/my-expiring`). |
| **DepartmentAdmin** | Không còn quyền áp đặt thời hạn lưu trữ chung cho phòng ban. Đóng vai trò là Uploader thông thường đối với tệp của mình. |
| **TenantAdmin** | **Giám sát Quota & Dọn dẹp tệp tin hết hạn:** Nhận thông báo Quota tổng hợp; truy cập trang quản lý `GET /api/files/expiring`; thực hiện xóa dọn dẹp sớm các file hết hạn trên toàn Tenant để giải phóng dung lượng. |
| **Background Worker** | Tiến trình quét tự động: rà soát tệp sắp hết hạn để gửi cảnh báo trước 7 ngày; tự động xóa vĩnh viễn (Permanent Purge) khi tệp chạm mốc hết hạn `ExpiresAt <= UtcNow`. |

---

## 3. Change Impact Record

```markdown
- Changed intent, requirement, architecture, or task assumption: 
  1. Loại bỏ 100% quyền cấu hình thời hạn phòng ban của Trưởng phòng (bỏ PUT /api/department/retention-policy).
  2. Trao toàn quyền quyết định RetentionDays cho Người tải tệp lên (Uploader / Owner) khi upload.
  3. Áp dụng giá trị mặc định 30 ngày khi Uploader không chọn.
  4. Cho phép Uploader chủ động gia hạn thời gian lưu trữ.
  5. Giữ nguyên cơ chế cảnh báo trước 7 ngày và Hard Purge khi đến hạn.
- Feature Lock boundary affected: Chuyển đổi mô hình cốt lõi từ Department-Based sang Uploader-Driven.
- Material state-change classification: Major business rule change & Contract deprecation.
- Downstream artifacts invalidated: SPEC.md (đã cập nhật v2.0.0), PLAN.md, TASKS.md.
- Review follow-up: Architecture & Security Review Mandatory.
```

---

## 4. AI Recommendation & Human Final Review

### AI Agent Recommendation
- **Status:** `PENDING HUMAN REVIEW`
- **Assessment:** Ngữ cảnh v2.0.0 đã cập nhật mô hình chuẩn xác theo quyết định của Human Project Owner: Loại bỏ vai trò áp đặt của Trưởng phòng, trao 100% quyền quyết định thời hạn lưu trữ cho chính người tải tệp lên (Uploader-Driven).
- **Next Step:** Human Reviewer phê duyệt `CONTEXT.md` v2.0.0.

### Human Final Review
- **Reviewer:** PENDING HUMAN REVIEW
- **Decision:** PENDING HUMAN REVIEW
- **Timestamp:** PENDING HUMAN REVIEW
