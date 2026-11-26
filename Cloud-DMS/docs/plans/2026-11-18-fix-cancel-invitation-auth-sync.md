# Kế hoạch Thực thi: Đồng bộ Hủy Lời mời giữa DMS và Auth (Fix Cancel Invitation Auth Sync)

> **Mục tiêu:** Khắc phục triệt để lỗ hổng không đồng bộ khi hủy lời mời: DMS thực hiện Smart Cleanup xóa User nhưng Auth DB vẫn giữ nguyên `Identities` và `Invitations`. Điều này dẫn tới lỗi **409 Conflict** và làm lời mời tiếp theo cho cùng một email bị kẹt (trả về lỗi *"Liên kết không hợp lệ hoặc đã hết hạn"*).

---

## 1. Bối cảnh & Nguyên nhân gốc rễ (Root Cause)

### Hiện tượng
1. SystemAdmin / TenantAdmin phát hành lời mời cho một địa chỉ email (ví dụ: `user@example.com`).
2. Quản trị viên bấm **"Hủy lời mời" (Cancel Invitation)**.
3. Quản trị viên gửi lại lời mời mới hoặc tạo Tenant mới với đúng email đó.
4. Email kích hoạt gửi tới Gmail thành công, nhưng khi người dùng mở liên kết kích hoạt, trang web báo:
   > *"Liên kết không hợp lệ hoặc đã hết hạn. Mã kích hoạt không hợp lệ hoặc đã hết hạn."*

### Phân tích lỗi kỹ thuật
* **Phía DMS (`CleanArchCqrs`):**
  Trong `CancelInvitationCommandHandler.cs` và `CancelVacantTenantAdminInvitationCommandHandler.cs`, khi xác định là người ngoài gửi nhầm (`isAccidentalExternalUser == true`), handler thực hiện xóa cứng `_context.Users.Remove(user)` trong `cloud_dms`. Tuy nhiên, **hoàn toàn không có lệnh nào gửi sang Auth Service để thu hồi Token và giải phóng Identity**.
* **Phía Auth (`CloudDms.Auth`):**
  Bản ghi `cloud_dms_auth.Identities` vẫn giữ `NormalizedEmail = 'USER@EXAMPLE.COM'` gắn chặt với `UserId` cũ.
* **Xung đột khi mời lại:**
  Khi tạo mới lời mời cho email đó, DMS sinh ra một `UserId` mới. Khi `IdentityProvisioningWorker` gửi thông tin sang Auth qua `POST /internal/identities/provision`, Auth kiểm tra:
  ```csharp
  if (await db.Identities.AnyAsync(x => x.NormalizedEmail == request.NormalizedEmail && x.UserId != request.UserId, token))
      throw new IdentityProvisionConflictException(); // 409 Conflict
  ```
  Vì `UserId` mới $\neq$ `UserId` cũ, Auth từ chối (409 Conflict). Dẫn tới Token kích hoạt mới **không bao giờ được chèn vào bảng `Invitations` của Auth DB**. Khi người dùng nhấp link, Auth không tìm thấy Token trong DB và trả về `400 INVITATION_INVALID`.

---

## 2. Kiến trúc giải pháp (Architecture Design)

Tuân thủ nghiêm ngặt mô hình **Clean Architecture**, **Outbox Pattern**, và **Zero Secret / Fail-Closed Security**:

```mermaid
sequenceDiagram
    autonumber
    actor Admin as Quản trị viên
    participant DMS as DMS API (CleanArchCqrs)
    participant DmsDB as DMS Database (cloud_dms)
    participant Worker as IdentityProvisioningWorker
    participant Auth as Auth API (CloudDms.Auth)
    participant AuthDB as Auth Database (cloud_dms_auth)

    Admin->>DMS: Bấm "Hủy lời mời" (Cancel Invitation)
    DMS->>DmsDB: Xóa UserRoles, UserStorageQuotas, Users (Smart Cleanup)
    DMS->>DmsDB: Ghi OutboxMessage: AggregateKey="identity:{userId}", Action="Deprovision"
    DMS-->>Admin: 200 OK (Đã hủy lời mời)

    Note over Worker,Auth: Bất đồng bộ qua Outbox (đảm bảo Eventual Consistency)
    Worker->>DmsDB: Đọc OutboxMessage (chưa publish)
    Worker->>Auth: POST /internal/identities/deprovision (mTLS + ServiceCert)
    Auth->>AuthDB: Xóa/Thu hồi Invitations của UserId
    Auth->>AuthDB: Xóa/Giải phóng Identity của UserId (nếu chưa Ready)
    Auth-->>Worker: 200 OK
    Worker->>DmsDB: Đánh dấu OutboxMessage.PublishedAt = UtcNow
```

---

## 3. Danh sách Công việc (Tasks Breakdown)

### Task 1: Bổ sung API Deprovision / Revoke tại Auth Service (`CloudDms.Auth`)
* **Mục tiêu:** Auth API tiếp nhận yêu cầu giải phóng Identity và thu hồi Invitations của một tài khoản bị hủy lời mời (chưa kích hoạt).
* **Các file cần thay đổi:**
  - `src/CloudDms.Auth.Application/Features/Identities/DeprovisionIdentityCommand.cs` *(Tạo mới)*: Định nghĩa command chứa `OperationId`, `UserId`, `NormalizedEmail`.
  - `src/CloudDms.Auth.Application/Features/Identities/DeprovisionIdentityCommandHandler.cs` *(Tạo mới)*:
    - Xóa các bản ghi `Invitations` đang chờ của `UserId`.
    - Xóa bản ghi `Identities` (hoặc giải phóng `NormalizedEmail`) nếu tài khoản chưa từng kích hoạt (`Ready == false`).
    - Ghi nhận `AuthOutboxMessage` với `Kind = "IdentityDeprovisioned"` để đồng bộ Redis.
  - `src/CloudDms.Auth.API/Controllers/InternalIdentitiesController.cs`:
    - Thêm endpoint `POST /internal/identities/deprovision` có bảo vệ bởi policy `ServiceCertificateAuthentication.ProvisioningPolicy`.
* **Verification:** Viết Unit test trong `AuthService.UnitTests` kiểm tra việc giải phóng email cho phép một `UserId` khác đăng ký lại email đó thành công.

---

### Task 2: Cập nhật Client & Outbox Payload tại DMS Service (`CleanArchCqrs`)
* **Mục tiêu:** DMS có phương tiện gửi lệnh Deprovision sang Auth qua Outbox.
* **Các file cần thay đổi:**
  - `src/CleanArchCqrs.Application/Common/Models/IdentityProvisioningPayload.cs`:
    - Bổ sung cờ `bool Deprovision = false;` vào payload.
  - `src/CleanArchCqrs.Application/Common/Services/IdentitySync.cs`:
    - Bổ sung phương thức `Task EnqueueDeprovisionAsync(Guid userId, string email, CancellationToken ct)` ghi OutboxMessage.
  - `src/CleanArchCqrs.Application/Common/Interfaces/IAuthIdentityClient.cs`:
    - Thêm `Task DeprovisionAsync(Guid operationId, Guid userId, string email, CancellationToken ct);`.
  - `src/CleanArchCqrs.Infrastructure/Services/AuthIdentityClient.cs`:
    - Triển khai gọi HTTP `POST /internal/identities/deprovision` qua mTLS internal channel.
  - `src/CleanArchCqrs.Infrastructure/Workers/IdentityProvisioningWorker.cs`:
    - Nhận biết payload có `Deprovision == true` thì gọi `client.DeprovisionAsync(...)`.
* **Verification:** Unit test kiểm tra Outbox worker gửi đúng payload khi có lệnh deprovision.

---

### Task 3: Tích hợp Deprovision vào các Handler Hủy Lời Mời
* **Mục tiêu:** Khi Admin bấm hủy lời mời, hệ thống tự động đẩy Outbox giải phóng tài khoản bên Auth.
* **Các file cần thay đổi:**
  - `src/CleanArchCqrs.Application/Features/Invitations/Commands/CancelInvitation/CancelInvitationCommandHandler.cs`:
    - Trong nhánh `if (isAccidentalExternalUser)`: Gọi `await _identitySync.EnqueueDeprovisionAsync(targetUser.Id, targetUser.Email, cancellationToken);` trước khi `SaveChangesAsync`.
  - `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/CancelVacantTenantAdminInvitation/CancelVacantTenantAdminInvitationCommandHandler.cs`:
    - Trong nhánh `if (isAccidentalExternalUser)`: Gọi `await _identitySync.EnqueueDeprovisionAsync(user.Id, user.Email, cancellationToken);` trước khi `SaveChangesAsync`.
* **Verification:** Kiểm tra luồng gọi handler ghi nhận OutboxMessage thành công.

---

### Task 4: Xử lý Tái kích hoạt cho Tài khoản Soft-Deleted (`CreateUserCommandHandler`)
* **Mục tiêu:** Ngăn chặn trường hợp tài khoản cũ bị Soft-Delete nhưng email vẫn kẹt trong Auth DB.
* **Các file cần thay đổi:**
  - `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/CreateUser/CreateUserCommandHandler.cs`:
    - Khi phát hiện `existingUser != null && !existingUser.IsActive`:
      - Khi rename email cũ sang dạng `${baseEmail}__deleted_...`, gọi `_identitySync.EnqueueProvisionAsync(existingUser, ...)` với email đã đổi để Auth DB giải phóng `NormalizedEmail` gốc.
      - Hoặc giải phóng Identity cũ nếu chưa từng kích hoạt.
* **Verification:** Tạo tài khoản $\rightarrow$ Soft Delete $\rightarrow$ Tạo lại tài khoản cùng email $\rightarrow$ Không bị lỗi 409.

---

### Task 5: Kiểm thử Toàn trình (End-to-End Test & Verification)
* **Kịch bản kiểm chứng:**
  1. Dùng System Admin tạo Tenant mới với email `test-cycle@example.com`.
  2. Bấm "Hủy lời mời" từ bảng quản lý lời mời của System Admin.
  3. Kiểm tra DB:
     - `cloud_dms.Users`: Đã xóa sạch bản ghi `test-cycle@example.com`.
     - `cloud_dms_auth.Identities`: Đã giải phóng email `TEST-CYCLE@EXAMPLE.COM`.
  4. Tạo lại Tenant mới với đúng email `test-cycle@example.com`.
  5. Mở liên kết kích hoạt trong email $\rightarrow$ **Kết quả mong đợi:** Trang hiển thị form đặt mật khẩu thành công (mã kích hoạt hợp lệ 100%).

---

## 4. Kế hoạch Triển khai (Execution Order)

| Thứ tự | Task | Phạm vi | Thời gian dự kiến | Trạng thái |
|:---:|:---|:---|:---:|:---:|
| 1 | Bổ sung API `Deprovision` tại `CloudDms.Auth` | Backend (Auth Service) | 45 phút | `Pending` |
| 2 | Cập nhật `IdentitySync` & Outbox Worker tại `CleanArchCqrs` | Backend (DMS Service) | 45 phút | `Pending` |
| 3 | Tích hợp vào `CancelInvitation` & `CancelVacantTenantAdminInvitation` | Backend (Application) | 30 phút | `Pending` |
| 4 | Cập nhật tái tạo User khi Soft-Delete trong `CreateUserCommandHandler` | Backend (Application) | 30 phút | `Pending` |
| 5 | Chạy kiểm thử End-to-End xác nhận luồng Hủy -> Mời lại thành công | QA / Verification | 30 phút | `Pending` |
