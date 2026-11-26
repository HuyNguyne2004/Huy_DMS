# Bỏ Bước Nhập Mật Khẩu Khi Chấp Nhận Lời Mời (Accept Invitation) - Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Bỏ hoàn toàn yêu cầu người dùng phải nhập `NewPassword`/`ConfirmPassword` khi chấp nhận lời mời (accept-invitation) ở cả backend và frontend — tài khoản được kích hoạt ngay, người dùng dùng Google SSO hoặc đặt mật khẩu sau qua luồng khác (không thuộc phạm vi plan này).

**Architecture:** `AcceptInvitationCommand` đã có `NewPassword` ở dạng `string? = null` nhưng `AcceptInvitationCommandValidator` đang ép buộc `.NotEmpty()`, mâu thuẫn với comment "Passwordless/Google SSO First" trong chính file đó. Sửa: bỏ rule bắt buộc ở validator, sửa handler chỉ hash/set password khi người dùng *có* cung cấp (giữ nhánh passwordless nguyên trạng). Ở frontend, xoá toàn bộ form nhập password/confirmPassword trong `AcceptInvitationPage.tsx`, chỉ giữ lại 2 nút kích hoạt sẵn có (Google / Kích hoạt nhanh) vốn đã gọi API không kèm `newPassword`.

**Tech Stack:** Backend: .NET (CQRS/MediatR, FluentValidation, xUnit + FluentAssertions). Frontend: React + TypeScript (không có test runner hiện có trong `Cloud-DMS-FE` — xác minh bằng `tsc --noEmit` và chạy thủ công qua `npm run dev`, không thêm framework test mới vì ngoài phạm vi yêu cầu).

**Spec:** Không có file spec riêng; yêu cầu nghiệp vụ là tóm tắt hội thoại ở trên — "bỏ chức năng yêu cầu nhập mật khẩu và xác nhận mật khẩu khi người dùng xác nhận tài khoản qua email, ở cả backend và frontend".

## Global Constraints

- Giữ nguyên Clean Architecture / luồng CQRS qua MediatR (theo `CLAUDE.md`).
- Không thêm microservice, Gateway, Redis hay framework test mới ngoài yêu cầu.
- Chỉ sửa phần liên quan trực tiếp đến việc bỏ password ở bước accept-invitation; không đụng tới luồng đổi mật khẩu ở Profile hay luồng login thường.
- Giữ nguyên hành vi: token hết hạn 48h, token đã dùng, token/email không khớp vẫn báo lỗi như cũ.
- Tài liệu/báo cáo bằng tiếng Việt, ngắn gọn.

## Review Focus

- NewPassword rỗng/`null`: trước đây bị chặn 400, giờ phải cho qua và account vẫn active bình thường (không có lỗi nào bị nuốt) — test ở Task 1.
- NewPassword có giá trị hợp lệ: hành vi hash + lưu password vẫn phải hoạt động như cũ, không bị quét sạch do sửa nhánh "optional" — test ở Task 1.
- NewPassword là chuỗi toàn khoảng trắng (`"   "`): cần coi như không có password (tương đương `null`), không được hash chuỗi trắng thành password — test ở Task 1.
- 2 nút FE "Kích hoạt & Đăng nhập ngay với Google" và "Kích hoạt tài khoản ngay" hiện gọi API không kèm `newPassword`; sau khi bỏ validator bắt buộc, cả hai phải không còn bị BE từ chối 400 — xác minh thủ công ở Task 2.
- Token không hợp lệ/hết hạn/đã dùng: không thuộc phạm vi sửa, nhưng phải xác nhận các nhánh lỗi này không bị ảnh hưởng bởi thay đổi validator/handler — test hồi quy ở Task 1 (giữ nguyên, không sửa).

---

## Task 1: Backend — Bỏ bắt buộc `NewPassword` trong AcceptInvitation

**Files:**
- Modify: `src/CleanArchCqrs.Application/Users/Commands/AcceptInvitation/AcceptInvitationCommand.cs:39-42` (validator), dòng 91-93 (handler)
- Modify: `tests/CleanArchCqrs.Tests/Auth/AcceptInvitationCommandTests.cs`

**Interfaces:**
- Consumes: không có (độc lập).
- Produces: `AcceptInvitationCommand(Token, Email, NewPassword = null)` — hành vi mới: `NewPassword` thực sự optional ở cả validator và handler. Task 2 (frontend) không gọi trực tiếp vào đây nhưng phụ thuộc vào hành vi API không còn trả 400 khi thiếu `newPassword`.

- [ ] **Step 1: Sửa 2 test cũ đang giả định password bắt buộc, thêm test cho hành vi mới**

Trong `AcceptInvitationCommandTests.cs`:
- Đổi tên/nội dung `Validate_MissingNewPassword_ShouldHaveValidationError` (dòng 18-29) thành:
```csharp
[Fact]
public void Validate_MissingNewPassword_ShouldNotHaveValidationError()
{
    var command = new AcceptInvitationCommand(
        Token: "token-123",
        Email: "lead@acme.com",
        NewPassword: null);

    var result = _validator.TestValidate(command);

    result.ShouldNotHaveValidationErrorFor(x => x.NewPassword);
}
```
- Đổi tên/nội dung `Validate_EmptyNewPassword_ShouldHaveValidationError` (dòng 31-42) thành `Validate_EmptyNewPassword_ShouldNotHaveValidationError`, dùng `ShouldNotHaveValidationErrorFor`.
- Thêm test mới `Validate_WhitespaceNewPassword_ShouldNotHaveValidationError` với `NewPassword: "   "`, assert `ShouldNotHaveValidationErrorFor(x => x.NewPassword)`.
- Giữ nguyên `Validate_ValidNewPassword_ShouldNotHaveValidationError` (dòng 44-55).
- Cập nhật comment đầu file (dòng 8-13) phản ánh đúng hành vi mới: NewPassword là tùy chọn thật, không còn bắt buộc.

- [ ] **Step 2: Chạy test để xác nhận fail đúng lý do**

Run: `dotnet test --filter "FullyQualifiedName~AcceptInvitationCommandTests"`
Expected: `Validate_MissingNewPassword_ShouldNotHaveValidationError`, `Validate_EmptyNewPassword_ShouldNotHaveValidationError`, `Validate_WhitespaceNewPassword_ShouldNotHaveValidationError` FAIL vì validator hiện tại (`.NotEmpty()`) vẫn báo lỗi cho các giá trị này.

- [ ] **Step 3: Sửa validator — bỏ `.NotEmpty()`, chỉ giữ ràng buộc độ dài khi có giá trị**

Trong `AcceptInvitationCommand.cs`, thay khối `RuleFor(x => x.NewPassword)` (dòng 39-42) bằng:
```csharp
RuleFor(x => x.NewPassword)
    .MinimumLength(6).WithMessage("Mật khẩu phải có độ dài tối thiểu 6 ký tự.")
    .MaximumLength(100).WithMessage("Mật khẩu không được vượt quá 100 ký tự.")
    .When(x => !string.IsNullOrWhiteSpace(x.NewPassword));
```

- [ ] **Step 4: Sửa handler — chỉ đổi password khi có giá trị thật**

Trong `AcceptInvitationCommandHandler.Handle` (thay dòng 91-93):
```csharp
// 1. Activate account; only set password if the user actually provided one (passwordless/Google SSO otherwise)
if (!string.IsNullOrWhiteSpace(request.NewPassword))
{
    user.ChangePassword(_passwordHasher.Hash(request.NewPassword.Trim()));
}
user.Active();
user.EmailConfirmed = true;
```

- [ ] **Step 5: Chạy lại toàn bộ test Auth để xác nhận pass và không phá vỡ test khác**

Run: `dotnet test --filter "FullyQualifiedName~AcceptInvitationCommandTests"`
Expected: PASS toàn bộ.

Run: `dotnet test` (toàn bộ solution)
Expected: PASS toàn bộ, không có test nào khác liên quan đến `AcceptInvitation` bị đỏ.

- [ ] **Step 6: Commit**

```bash
git add src/CleanArchCqrs.Application/Users/Commands/AcceptInvitation/AcceptInvitationCommand.cs tests/CleanArchCqrs.Tests/Auth/AcceptInvitationCommandTests.cs
git commit -m "fix: bo bat buoc NewPassword khi accept-invitation"
```

---

## Task 2: Frontend — Bỏ form nhập password/confirmPassword khi kích hoạt

**Files:**
- Modify: `Cloud-DMS-FE/src/features/auth/pages/AcceptInvitationPage.tsx`
- Modify: `Cloud-DMS-FE/src/features/auth/api/authApi.ts:15-19`

**Interfaces:**
- Consumes: `acceptInvitationApi(payload: { token, email })` từ Task 1 (BE không còn yêu cầu `newPassword`).
- Produces: không có task nào phụ thuộc theo sau.

- [ ] **Step 1: Xác định hành vi mong đợi (không có test runner trong repo FE)**

`Cloud-DMS-FE/package.json` không có Jest/Vitest/Testing Library. Theo `CLAUDE.md` của backend (không thêm thứ ngoài yêu cầu) và nguyên tắc YAGNI, **không** cài thêm framework test chỉ cho 1 trang này. Thay test tự động bằng kiểm chứng thủ công ở Step 4 + biên dịch kiểu ở Step 3. (Nếu sau này muốn test tự động cho FE, cần một plan riêng để thiết lập Vitest + Testing Library.)

- [ ] **Step 2: Xoá state, hàm `handleSubmit`, và toàn bộ UI liên quan password/confirmPassword**

Trong `AcceptInvitationPage.tsx`:
- Xoá dòng 32-35 (`newPassword`, `confirmPassword`, `showPassword`, `showConfirmPassword`).
- Xoá hàm `handleSubmit` (dòng 140-179) hoàn toàn.
- Xoá import `Lock`, `Eye`, `EyeOff` nếu không còn dùng ở đâu khác trong file (kiểm tra lại sau khi xoá UI).
- Trong block "STATE 4: READY / SUBMITTING FORM" (dòng 269-454):
  - Đổi thẻ `<form onSubmit={handleSubmit} ...>` (dòng 270) thành `<div className="space-y-5">` (không còn form submit bằng password), giữ nguyên nội dung banner + error + 2 nút kích hoạt (dòng 271-353).
  - Xoá dải phân cách "Hoặc đặt mật khẩu riêng nếu muốn" (dòng 355-362).
  - Xoá toàn bộ "Password Input" (dòng 364-390), "Confirm Password Input" (dòng 392-418), "Password requirements hint" (dòng 420-433).
  - Xoá nút submit cuối (dòng 436-452) vì không còn form riêng cho password — 2 nút kích hoạt ở trên (dòng 317-352) đã đủ để hoàn tất kích hoạt.
  - Đóng thẻ `</div>` thay cho `</form>` ở cuối block.

- [ ] **Step 3: Bỏ `newPassword` khỏi kiểu `AcceptInvitationPayload`**

Trong `authApi.ts:15-19`, sửa thành:
```typescript
export interface AcceptInvitationPayload {
  token: string;
  email: string;
}
```

- [ ] **Step 4: Kiểm chứng bằng type-check và chạy thủ công**

Run: `npm run lint` (tương đương `tsc --noEmit`) trong `Cloud-DMS-FE`
Expected: Không còn lỗi kiểu liên quan đến `newPassword`/`confirmPassword`/các import đã xoá.

Chạy thủ công: `npm run dev`, mở link `accept-invitation?token=...&email=...` hợp lệ (dùng token thật từ BE đã chạy Task 1), xác nhận:
- Trang hiển thị đúng 2 nút kích hoạt (Google / Kích hoạt nhanh), không còn ô nhập mật khẩu.
- Bấm "Kích hoạt tài khoản ngay" → tài khoản active, tự đăng nhập, không bị lỗi 400 từ BE.

- [ ] **Step 5: Commit**

```bash
git add Cloud-DMS-FE/src/features/auth/pages/AcceptInvitationPage.tsx Cloud-DMS-FE/src/features/auth/api/authApi.ts
git commit -m "fix: bo form nhap mat khau khi kich hoat tai khoan qua email"
```
