# API Security Audit Report: Phân hệ Quản trị Phòng ban (Department Admin)

- **Feature Slug:** `department-admin`
- **Module:** `Department Management & Employee Administration`
- **Mã nguồn thẩm định:**
  - `src/CleanArchCqrs.API/Controllers/Department/`
  - `src/CleanArchCqrs.Application/Features/DepartmentAdmin/`
- **Framework & Auth Binding:** `.NET 8 / ASP.NET Core Web API / JWT Bearer RBAC / Clean Architecture`
- **Tiêu chuẩn kiểm định:** [api-security-auditor](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.agents/skills/api-security-auditor/SKILL.md), [CONSTITUTION.md](file:///d:/Ky%209/DoAn_2/Cloud-DMS/CONSTITUTION.md) & OWASP Top 10 API Security
- **Trạng thái:** `PENDING HUMAN REVIEW`

---

## 1. Báo cáo Thẩm định An ninh API (API SECURITY AUDIT REPORT)

```text
========================================================================================
API SECURITY AUDIT REPORT
Feature: department-admin | Profile: v1.0.0 | Standard: OWASP API Security Top 10
========================================================================================

CRITICAL:
  [A01:2023 Broken Object Level Authorization (BOLA / IDOR)]
  Path: src/CleanArchCqrs.API/Controllers/Department/DepartmentLogsController.cs:20-40
        và Features/SystemAdmin/Queries/GetAuditLogs/GetAuditLogsQuery.cs:45-67
  Evidence:
    - DepartmentLogsController yêu cầu policy [Authorize(Policy = "user.read")]. Policy này được
      cấp mặc định cho toàn bộ nhân viên thông thường (Employee) trong hệ thống.
    - Trong GetAuditLogsQueryHandler.cs:
        if (callerRole == "DepartmentAdmin") { ... }
        else if (callerRole == "TenantAdmin") { ... }
        else if (callerRole != "SystemAdmin" && _currentUserService.TenantId.HasValue) {
            effectiveTenantId = _currentUserService.TenantId.Value;
        }
      Khi một nhân viên thông thường (Role = "Employee") gọi API này với {departmentId} bất kỳ
      trong cùng Tenant, code không kiểm tra caller có thuộc phòng ban đó hay không, cho phép
      nhân viên đọc toàn bộ lịch sử Audit Log của các phòng ban khác (BOLA/IDOR).
  Impact:
    Rò rỉ thông tin hoạt động nội bộ, nhật ký truy cập và biến động hạn mức của các phòng ban khác.

  [A02:2023 Cryptographic Failures & A07 Identification/Authentication Failures]
  Path: src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/CreateEmployee/CreateEmployeeCommandHandler.cs:158-166
  Evidence:
    - Khi mời nhân viên mới, mã kích hoạt (activation token) được sinh bằng:
        tokenString = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
      Lớp System.Guid sử dụng thuật toán giả ngẫu nhiên (Pseudo-Random), không bảo đảm tính ngẫu nhiên
      mật mã (Cryptographically Secure Pseudo-Random Number Generator - CSPRNG), có thể bị dự đoán.
    - Chuỗi tokenString được lưu trực tiếp dưới dạng văn bản thuần (Plaintext) vào bảng EmailVerificationTokens
      thay vì lưu mã băm (Cryptographic Hash như SHA-256).
  Impact:
    Nếu CSDL bị truy cập trái phép hoặc rò rỉ bản sao lưu, kẻ tấn công có thể lấy toàn bộ token kích hoạt
    để chiếm đoạt tài khoản nhân viên trước khi người dùng thực tế kích hoạt.

HIGH:
  [A04:2023 Insecure Design - Missing Password Complexity Policy]
  Path: src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/CreateEmployee/CreateEmployeeCommandValidator.cs:1-33
  Evidence:
    Trong CreateEmployeeCommandValidator, hoàn toàn KHÔNG có quy tắc kiểm tra độ phức tạp của Password.
    Nếu Trưởng phòng tự chỉ định mật khẩu khởi tạo (không qua luồng email invitation), mật khẩu có thể
    là "1", "123" hoặc chuỗi cực yếu mà hệ thống vẫn chấp nhận và băm lưu vào CSDL.
  Impact:
    Tạo ra tài khoản nhân viên với mật khẩu yếu, dễ bị tấn công Brute-force hoặc Password Spraying.

  [A01:2023 Broken Access Control - Fragile Role Identification]
  Path: src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/AllocateUserStorageQuota/AllocateUserStorageQuotaCommandHandler.cs:46-47
        và Commands/CreateEmployee/CreateEmployeeCommandHandler.cs:37, 55
  Evidence:
    Handlers kiểm tra quyền bằng so sánh chuỗi đơn lẻ:
      var isSystemAdmin = _currentUserService.Role == "SystemAdmin";
      var isTenantAdmin = _currentUserService.Role == "TenantAdmin";
      if (callerRole == "DepartmentAdmin") { ... }
    Nếu người dùng sở hữu nhiều vai trò (ví dụ: vừa là Manager vừa là DepartmentAdmin, hoặc UserRoles có nhiều Role),
    thuộc tính Role dạng chuỗi đơn lẻ không phản ánh chính xác tập quyền, dễ dẫn đến từ chối nhầm hoặc leo thang đặc quyền.
  Impact:
    Phân quyền không đồng nhất với cấu trúc quan hệ nhiều-nhiều (UserRoles) trong Domain Model.

  [A04:2023 Insecure Design - Race Condition on Storage Quota Allocation]
  Path: src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/CreateEmployee/CreateEmployeeCommandHandler.cs:101-112
  Evidence:
    Kiểm tra hạn mức khả dụng của phòng ban trước khi cấp cho nhân viên mới:
      var totalAllocatedInDept = await _context.UserStorageQuotas.Where(...).SumAsync(...);
      var availableInDept = Math.Max(0, department.StorageQuotaBytes - totalAllocatedInDept);
      if (quotaToAllocate > availableInDept) return Failure;
    Đoạn kiểm tra này KHÔNG nằm trong Transaction hoặc Atomic Compare-And-Swap (CAS). Hai request tạo nhân viên
    đồng thời đều đọc được availableInDept đủ điều kiện và cùng thực thi Insert, dẫn đến tổng dung lượng cấp vượt quá
    Quota tối đa của phòng ban.
  Impact:
    Vi phạm toàn vẹn dữ liệu kinh doanh (Data Invariant Violation - DATA-01).

CONFIGURATION GAP:
  - Chưa cấu hình Rate Limiting riêng (ví dụ chính sách 'employee-create' giới hạn 10 req/min) cho endpoint
    POST /api/department/{id}/employees, tiềm ẩn nguy cơ spam tạo tài khoản hoặc gửi thư rác kích hoạt hàng loạt.

PASSED:
  - [SEC-02] Cô lập Tenant chặt chẽ: Các Command và Query đều kiểm tra `department.TenantId == callerTenantId.Value`,
    ngăn chặn triệt để tấn công chéo tổ chức (Cross-Tenant Access).
  - [A03] Phòng chống SQL Injection: 100% các truy vấn đều dùng Entity Framework Core LINQ với Parameterized Query.
  - Chuẩn hóa dữ liệu đầu vào: Email được chuẩn hóa với `.Trim().ToLowerInvariant()`, Department Code với `.Trim().ToUpperInvariant()`.

REMEDIATION:
  - Binding: Cập nhật Policy Authorization và Service xác thực mật mã chuẩn .NET 8.
  - Action 1 (Fix BOLA): Thay đổi Policy trên DepartmentLogsController thành `[Authorize(Policy = "department.manage")]`
    hoặc bổ sung kiểm tra bắt buộc: Caller phải là DepartmentAdmin của đúng departmentId đó hoặc TenantAdmin của Tenant đó.
  - Action 2 (Fix Token Crypto): Dùng `RandomNumberGenerator.GetBytes(32)` để tạo chuỗi ngẫu nhiên mật mã an toàn,
    và lưu giá trị băm `SHA256(token)` vào bảng `EmailVerificationTokens`.
  - Action 3 (Fix Password Validation): Bổ sung Rule kiểm tra mật khẩu trong `CreateEmployeeCommandValidator`:
    Tối thiểu 8 ký tự, gồm chữ hoa, chữ thường, số và ký tự đặc biệt khi `request.Password` có giá trị.
  - Action 4 (Fix Atomic Quota): Bọc kiểm tra Quota và Insert nhân viên trong Transaction có khóa hoặc sử dụng
    cơ chế đặt trước (Quota Reservation) tương tự `UploadQuota.ReserveAsync`.
========================================================================================
```

---

## 2. Đánh giá Mức độ Tuân thủ CONSTITUTION & OWASP

| Mục kiểm tra | Chuẩn đối chiếu | Kết quả | Ghi chú |
| :--- | :--- | :---: | :--- |
| **SEC-01: Zero Secrets & PII** | CONSTITUTION Layer 1 | **PASSED** | Không hardcode bí mật trong các controller/handler của Department. |
| **SEC-02: Policy-based Access Control** | CONSTITUTION Layer 1 | **WARNING** | Gặp lỗi BOLA tại `DepartmentLogsController` (dùng `user.read` thay vì `department.manage`). |
| **DATA-01: Data Protection & Invariants** | CONSTITUTION Layer 1 | **WARNING** | Nguy cơ vượt hạn mức lưu trữ phòng ban khi tạo nhân viên đồng thời (Race Condition). |
| **A01: Broken Access Control** | OWASP API #1 | **CRITICAL** | IDOR/BOLA trên endpoint tra cứu audit logs phòng ban. |
| **A02: Cryptographic Failures** | OWASP API #2 | **HIGH** | Sinh token kích hoạt bằng `Guid.NewGuid()` và lưu plaintext trong DB. |
| **A03: Injection** | OWASP API #3 | **PASSED** | 100% truy vấn được tham số hóa an toàn qua EF Core LINQ. |
| **A04: Insecure Design** | OWASP API #4 | **HIGH** | Thiếu validation mật khẩu khởi tạo; thiếu atomic lock khi phân bổ dung lượng. |

---

## 3. Khuyến nghị Kỹ thuật Chi tiết (Code Remediations)

### Đề xuất 1: Sửa lỗi BOLA trên `DepartmentLogsController`
Trong [DepartmentLogsController.cs](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.API/Controllers/Department/DepartmentLogsController.cs):
```csharp
// Thay đổi Policy từ "user.read" sang "department.read" hoặc "department.manage"
[Authorize(Policy = "department.read")]
[HttpGet]
public async Task<ActionResult> GetDepartmentLogs(...)
```
Và trong [GetAuditLogsQueryHandler.cs](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Application/Features/SystemAdmin/Queries/GetAuditLogs/GetAuditLogsQuery.cs):
```csharp
// Bổ sung chặn triệt để nhân viên thường đọc log của phòng khác:
if (callerRole == "Employee")
{
    return Result<PaginatedList<AuditLogDto>>.Failure("Nhân viên không có quyền truy cập nhật ký hoạt động phòng ban.");
}
```

### Đề xuất 2: Sinh Token An toàn bằng CSPRNG và Băm trước khi Lưu
Trong [CreateEmployeeCommandHandler.cs](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/CreateEmployee/CreateEmployeeCommandHandler.cs):
```csharp
// Thay thế Guid.NewGuid() bằng RandomNumberGenerator
using System.Security.Cryptography;

var tokenBytes = RandomNumberGenerator.GetBytes(32);
var rawToken = Convert.ToHexString(tokenBytes).ToLowerInvariant();
var hashedToken = Convert.ToHexString(SHA256.HashData(tokenBytes)).ToLowerInvariant();

var invitationToken = new EmailVerificationToken(
    id: Guid.NewGuid(),
    userId: user.Id,
    token: hashedToken, // Lưu mã băm vào CSDL
    tokenType: "EmployeeInvitation",
    expirationHours: 48);
```

### Đề xuất 3: Bổ sung Quy tắc Kiểm tra Mật khẩu Khởi tạo
Trong [CreateEmployeeCommandValidator.cs](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/CreateEmployee/CreateEmployeeCommandValidator.cs):
```csharp
RuleFor(v => v.Password)
    .MinimumLength(8).WithMessage("Mật khẩu phải có ít nhất 8 ký tự.")
    .Matches(@"[A-Z]").WithMessage("Mật khẩu phải chứa ít nhất một chữ hoa.")
    .Matches(@"[a-z]").WithMessage("Mật khẩu phải chứa ít nhất một chữ thường.")
    .Matches(@"[0-9]").WithMessage("Mật khẩu phải chứa ít nhất một chữ số.")
    .Matches(@"[\!\?\*\.\@\#\$\%\^\&\+\=]").WithMessage("Mật khẩu phải chứa ít nhất một ký tự đặc biệt.")
    .When(v => !string.IsNullOrEmpty(v.Password));
```

---

## 4. AI Agent Recommendation & Human Review Gate

### AI Agent Recommendation
- **Đánh giá tổng thể:** `HIGH RISK` — Cần khắc phục 2 lỗi Critical (BOLA tại DepartmentLogs và Token không an toàn tại CreateEmployee) trước khi triển khai môi trường Production.
- **Tác động Spec:** Cần cập nhật nhẹ trong [SPEC.md](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.sdd/features/department-admin/SPEC.md) để chuẩn hóa quyền xem log của phòng ban (`department.read`) và chính sách băm token mời.
- **Trạng thái:** `PENDING HUMAN REVIEW`

### Human Final Review
```text
AI RECOMMENDATION: PENDING HUMAN REVIEW
HUMAN DECISION REQUIRED: Phê duyệt kế hoạch khắc phục 2 lỗi an ninh Critical và 3 cảnh báo High trong phân hệ DepartmentAdmin.
NEXT STEP: Authorized Human reviewer records APPROVED, REVISE, or REJECTED in this review block.
Reviewer: ___________________
Decision: PENDING
Timestamp: ___________________
Notes: ___________________
```
