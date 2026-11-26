# Hướng dẫn sử dụng: Yêu cầu tăng quota lưu trữ

Áp dụng cho Employee, DepartmentAdmin, TenantAdmin. Tất cả endpoint nằm dưới `/api/quota/requests`
(`QuotaRequestsController`), yêu cầu đã đăng nhập (`Authorize`).

> **Lưu ý:** tính năng này cần được SystemAdmin bật cho tổ chức (tenant) của bạn. Nếu gọi API mà nhận
> lỗi "Tính năng yêu cầu tăng quota chưa được bật cho tổ chức của bạn.", hãy liên hệ SystemAdmin.

## 1. Gửi yêu cầu tăng quota

`POST /api/quota/requests`

Body:
```json
{
  "requestedAdditionalBytes": 1073741824,
  "isTemporary": false,
  "expiresAt": null,
  "reason": "Cần thêm dung lượng để lưu báo cáo quý."
}
```

- `requestedAdditionalBytes`: số byte muốn tăng thêm, tối đa 500 GB (`536870912000` byte).
- `isTemporary`: `true` nếu chỉ cần tăng tạm thời (tối đa 90 ngày) — khi đó phải có `expiresAt`; `false`
  (vĩnh viễn) thì `expiresAt` phải để `null`.
- `reason`: lý do, bắt buộc.
- Người duyệt (approver) được hệ thống tự xác định = người đã tạo tài khoản của bạn — không cần chọn.
- Chỉ được có TỐI ĐA 1 yêu cầu đang **Chờ duyệt** cùng lúc; muốn tạo mới phải huỷ yêu cầu cũ trước (yêu
  cầu đã Huỷ/Duyệt/Từ chối thì không bị tính).
- SystemAdmin không gửi được yêu cầu (không có cấp trên để duyệt).

## 2. Huỷ yêu cầu đang chờ duyệt

`POST /api/quota/requests/{requestId}/cancel`

Chỉ huỷ được yêu cầu CỦA CHÍNH BẠN và đang ở trạng thái **Chờ duyệt**.

## 3. Xem kết quả / trạng thái yêu cầu

Không có endpoint riêng xem 1 yêu cầu theo Id — dùng mục 4 (Xem lịch sử) để theo dõi trạng thái
(Pending/Approved/PartiallyApproved/Rejected/Cancelled) và lý do từ chối (nếu có).

## 4. Xem lịch sử thay đổi quota

`GET /api/quota/requests/history`

Query params (tất cả tuỳ chọn):
- `accountId` — lọc theo tài khoản (chỉ có hiệu lực nếu nằm trong phạm vi bạn được xem).
- `quotaRequestId` — lọc theo 1 yêu cầu cụ thể.
- `fromDate`, `toDate` — khoảng thời gian.
- `page` (mặc định 1), `pageSize` (mặc định 20, tối đa 100).

Phạm vi xem được quyết định server-side theo vai trò của bạn, **không** thể dùng `accountId` để xem
ngoài phạm vi:
- Employee: chỉ lịch sử của chính mình.
- DepartmentAdmin: lịch sử của mình + phòng ban mình quản lý.
- TenantAdmin: lịch sử của mình + toàn tổ chức.

## Giới hạn cần biết

- Mức tăng tối đa mỗi yêu cầu: 500 GB.
- Thời hạn tối đa cho yêu cầu tạm thời: 90 ngày (tính theo ngày lịch, giờ Việt Nam).
- Yêu cầu tạm thời đã duyệt sẽ tự động thu hồi phần quota đã cấp khi hết hạn (có nhắc trước qua
  thông báo/email).
- Nếu yêu cầu bị "Chờ duyệt" quá lâu, hệ thống tự nhắc người duyệt, và sau 7 ngày sẽ tự chuyển cho người
  duyệt khác nếu người duyệt hiện tại không còn hiệu lực.
