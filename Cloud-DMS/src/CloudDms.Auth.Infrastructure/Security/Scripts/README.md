# Hợp đồng Redis của khóa mật khẩu

Đã triển khai: mỗi email chuẩn hóa dùng **một STRING key** `auth:login:{hmac}`. `hmac` là HMAC-SHA256 dạng hex thường, 64 ký tự; không chứa email thô. Task 9 chọn JSON nội bộ thay cho các key counter/lock riêng:

```json
{"failures":[1700000000000],"lockedUntil":0}
```

- `failures`: mảng thời điểm sai mật khẩu (Unix millisecond theo Redis TIME), tối đa 5 phần tử. Script lọc mốc cũ theo cửa sổ trượt 30 phút trước khi đếm lần sai mới; các mốc của state đang khóa được giữ nguyên.
- `lockedUntil`: 0 nếu chưa khóa; lần sai thứ năm đặt bằng thời điểm lần sai đó + 1.800.000 ms. State có khóa phải có 5 failure; state chưa khóa phải dưới 5.
- Mỗi lần sai được chấp nhận đặt TTL 30 phút. Đọc hoặc request đang bị khóa không ghi lại key/TTL. Thành công xóa key; hết khóa bắt đầu cửa sổ mới.

JSON này **không có trường `schemaVersion`** và chỉ do `complete-login.lua` đọc/ghi; không dùng schema identity/session hay khôi phục từ DB. Mọi thay đổi định dạng phải cập nhật writer/validator và kiểm thử cùng nhau. JSON sai định dạng bị từ chối theo cơ chế fail closed.

Kết quả script là hợp đồng riêng: `allowed` (bool), `failures` (số lượng), `lockedUntil` (Unix ms hoặc null), `retryAfterSeconds` (làm tròn lên từ Redis TIME). `RedisLoginAttemptStore` kiểm tra kết quả trước khi chuyển thành model Application. Phục hồi security chỉ sở hữu key identity/session, không diễn giải JSON khóa mật khẩu này.
