# Hướng dẫn quản trị: Yêu cầu tăng quota lưu trữ

Áp dụng cho người duyệt (TenantAdmin/DepartmentAdmin — người đã tạo tài khoản của requester) và
SystemAdmin.

## 1. Xem danh sách yêu cầu đang chờ mình duyệt

`GET /api/quota/requests/pending-for-me` — trả danh sách yêu cầu `Status = Pending` mà bạn là người
duyệt (`ApproverId`), sắp xếp cũ nhất trước.

## 2. Duyệt đủ / duyệt một phần

`POST /api/quota/requests/{requestId}/decide`

Body: `{ "approvedAdditionalBytes": 1073741824 }`

- Chỉ đúng người duyệt (`ApproverId`) của yêu cầu mới duyệt được.
- Số byte duyệt KHÔNG được vượt mức đã yêu cầu, và KHÔNG được vượt quota còn lại của chính bạn.
- Nếu `approvedAdditionalBytes` bằng đúng mức yêu cầu → trạng thái `Approved`; nhỏ hơn → `PartiallyApproved`.

## 3. Từ chối

`POST /api/quota/requests/{requestId}/reject`

Body: `{ "rejectionReason": "Lý do từ chối (bắt buộc)" }`

## 4. Bật/tắt tính năng cho một tổ chức (SystemAdmin)

`PUT /api/admin/tenants/{tenantId}/quota-request-feature`

Body: `{ "enabled": true }`

- Chỉ SystemAdmin gọi được (`Authorize(Roles = "SystemAdmin")`).
- Mặc định tính năng TẮT cho mọi tenant (cũ và mới) — phải bật tay từng tenant.
- Khi tắt, mọi endpoint của `QuotaRequestsController` (tạo/huỷ/duyệt/từ chối/xem chờ duyệt/xem lịch sử)
  trả lỗi "Tính năng yêu cầu tăng quota chưa được bật cho tổ chức của bạn." cho TenantAdmin/
  DepartmentAdmin/Employee của tenant đó. SystemAdmin không bị ảnh hưởng bởi cờ này (không thuộc tenant
  nào). Các API quota cũ (xem quota, cấp quota qua `TenantQuotaController`) KHÔNG bị ảnh hưởng bởi cờ này;
  từ final review C-1, 2 API đó chỉ SystemAdmin gọi được (`Authorize(Roles = "SystemAdmin")`), còn
  cấp quota phòng ban (`PUT /api/tenant/{tenantId}/departments/{departmentId}/quota`) chỉ cho SystemAdmin
  hoặc TenantAdmin của chính tenant đó.

## 5. Thử lại tạo folder khi lỗi (T-33 → T-37)

Khi tạo tài khoản, hệ thống tự tạo folder trên Drive/OneDrive. Nếu lỗi, tài khoản ở trạng thái
`ProvisioningState = Failed` và job nền tự thử lại định kỳ. Để thử lại ngay:

`POST /api/admin/users/{userId}/retry-folder-provisioning` (`Authorize(Policy = "user.manage")`)

Trả về kết quả ngay (đồng bộ) — `Ready` (thành công), `Skipped` (không cần tạo), hoặc `Failed` (vẫn lỗi,
job nền sẽ tiếp tục thử).

## 6. Xem lịch sử quota

`GET /api/quota/requests/history` — SystemAdmin xem được lịch sử của MỌI tài khoản; TenantAdmin xem được
lịch sử của tổ chức mình; DepartmentAdmin xem được lịch sử của phòng ban mình (tham số
`accountId`/`quotaRequestId`/`fromDate`/`toDate`/`page`/`pageSize` dùng để lọc thêm, không mở rộng phạm
vi — xem chi tiết ở `docs/quota-feature/user-guide.md` mục 4).

## 7. Theo dõi sau khi bật (SystemAdmin)

`GET /api/admin/quota-requests/metrics?fromDate=...&toDate=...` (`Authorize(Roles = "SystemAdmin")`,
chỉ SystemAdmin) — trả về:

- Số yêu cầu theo từng trạng thái (Pending/Approved/PartiallyApproved/Rejected/Cancelled) trong khoảng
  thời gian (lọc theo `CreatedAt`; bỏ `fromDate`/`toDate` để lấy toàn bộ).
- Thời gian xử lý trung bình (giờ), tính từ lúc tạo đến lúc được quyết định — chỉ tính các yêu cầu đã có
  kết quả.
- Số tài khoản đang ở trạng thái lỗi tạo folder (`ProvisioningState = Failed`) hiện tại.

**Lỗi của 4 job worker (nhắc, leo thang, hết hạn quota tạm, thử lại tạo folder) KHÔNG có bảng đếm riêng
trong DB** — các worker này đã ghi log qua `ILogger` (`LogWarning`/`LogError`) khi gặp lỗi; theo dõi qua
hệ thống log tập trung / APM hiện có của hạ tầng (ví dụ lọc theo tên worker:
`QuotaRequestReminderWorker`, `QuotaRequestEscalationWorker`, `QuotaGrantExpiryWorker`,
`FolderProvisioningRetryWorker`). Quyết định này theo đúng nguyên tắc KISS của dự án — không xây thêm hạ
tầng đếm lỗi trùng với logging/APM đã có.
