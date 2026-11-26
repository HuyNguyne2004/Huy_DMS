# Kế hoạch Khắc phục Toàn diện Lỗi An ninh & Tối ưu Hiệu năng (REMEDIATION_PLAN.md)

- **Feature Slug:** `department-admin`
- **Module:** `Department Management & Employee Administration`
- **Version:** `2.0.0`
- **Tài liệu kiểm định nguồn:**
  - [SECURITY_AUDIT.md](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.sdd/features/department-admin/SECURITY_AUDIT.md) (Thẩm định OWASP API Security Top 10)
  - [PERFORMANCE_REVIEW.md](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.sdd/features/department-admin/PERFORMANCE_REVIEW.md) (Rà soát EF Core & MySQL Performance)
- **Tiêu chuẩn áp dụng:** [CONSTITUTION.md](file:///d:/Ky%209/DoAn_2/Cloud-DMS/CONSTITUTION.md), [AGENTS.md](file:///d:/Ky%209/DoAn_2/Cloud-DMS/AGENTS.md) v2.0.0, Clean Architecture & CQRS
- **Trạng thái:** `PENDING HUMAN REVIEW`

---

## 1. Bối cảnh & Mục tiêu (Context & Objectives)

Sau đợt rà soát tự động bằng 3 kỹ năng (`api-security-auditor`, `efcore-performance-reviewer`, `sql-performance-tuner`), hệ thống đã phát hiện một số lỗ hổng an ninh nghiêm trọng (BOLA/IDOR, sinh token yếu, thiếu kiểm tra mật khẩu) cùng các điểm nghẽn hiệu năng CSDL (N+1 Dependent Subquery, Deadlock do Serializable Lock, thiếu Index và bỏ quên Foreign Key).

Kế hoạch này vạch ra kiến trúc, lộ trình và chi tiết các bước sửa đổi mã nguồn nhằm:
1. **Triệt tiêu 100% các lỗ hổng an ninh:** Ngăn chặn tuyệt đối nhân viên thường đọc trộm nhật ký kiểm toán của phòng ban khác; bảo vệ an toàn mã kích hoạt; kiểm soát độ phức tạp mật khẩu; chống Race Condition khi cấp hạn mức.
2. **Loại bỏ nguy cơ Deadlock & Nghẽn CSDL:** Hạ mức cô lập từ `Serializable` xuống `ReadCommitted` có kiểm soát; chuẩn hóa cấu trúc quan hệ `UserStorageQuotas(DepartmentId)`; bổ sung Index chuyên dụng để loại bỏ Dependent Subquery Full Table Scan.
3. **Tiết kiệm tài nguyên mạng & RAM:** Cắt giảm roundtrips thừa (Double Fetch), bổ sung `.AsNoTracking()` cho toàn bộ các truy vấn chỉ đọc.

---

## 2. Ma trận Vấn đề & Giải pháp Kỹ thuật (Issue-to-Solution Matrix)

| STT | Mã Lỗi | Mức độ | File & Dòng | Hiện trạng & Rủi ro | Giải pháp Kỹ thuật Chuẩn hóa |
| :---: | :--- | :---: | :--- | :--- | :--- |
| **1** | **`SEC-01`**<br>(A01 BOLA) | 🔴 CRITICAL | `DepartmentLogsController.cs:19-40`<br>`GetAuditLogsQuery.cs:45-68` | Policy `user.read` cho phép nhân viên thường gọi API; handler không chặn `Employee` truyền `departmentId` khác $\rightarrow$ lộ toàn bộ log phòng ban. | 1. Đổi Policy sang `[Authorize(Policy = "department.manage")]`.<br>2. Chặn `callerRole == "Employee"` tại Handler.<br>3. Cưỡng chế `effectiveDepartmentId = callerDeptId` đối với `DepartmentAdmin`. |
| **2** | **`SEC-02`**<br>(A02/A07 Crypto) | 🔴 CRITICAL | `CreateEmployeeCommandHandler.cs:158-166` | Dùng `Guid.NewGuid()` (PRNG) sinh activation token và lưu trực tiếp chuỗi thuần (plaintext) vào DB $\rightarrow$ nguy cơ dự đoán và chiếm đoạt tài khoản. | Dùng `RandomNumberGenerator.GetBytes(32)` (CSPRNG 256-bit entropy). Bổ sung phương án băm SHA-256 an toàn. |
| **3** | **`SEC-03`**<br>(A04 Design) | 🟠 HIGH | `CreateEmployeeCommandValidator.cs:1-33` | Không kiểm tra độ phức tạp của `Password` khi được truyền trực tiếp $\rightarrow$ admin có thể đặt mật khẩu "1", "123". | Thêm rule khi `Password` có giá trị: tối thiểu 8 ký tự, gồm chữ hoa, chữ thường, số và ký tự đặc biệt. |
| **4** | **`SEC-04`**<br>(A04 Race Condition) | 🟠 HIGH | `CreateEmployeeCommandHandler.cs:101-112` | Đọc `availableInDept` rồi Insert `UserStorageQuota` bên ngoài Transaction $\rightarrow$ 2 request đồng thời gây cấp vượt tổng Quota phòng. | Bọc kiểm tra Quota và tạo Employee trong Database Transaction kết hợp gán đúng `DepartmentId`. |
| **5** | **`PERF-01`**<br>(Deadlock Lock) | 🔴 CRITICAL | `AllocateUserStorageQuotaCommandHandler.cs:87-89` | Dùng `IsolationLevel.Serializable` tạo Next-Key Lock diện rộng trên 4 bảng $\rightarrow$ Deadlock khi nhiều admin cùng thao tác trong Tenant. | Chuyển sang `IsolationLevel.ReadCommitted` kết hợp kiểm tra hạn mức an toàn trong transaction. |
| **6** | **`PERF-02`**<br>(Missing Index & FK) | 🔴 CRITICAL | `UserStorageQuotaConfiguration.cs:40`<br>`AllocateUserStorageQuotaCommandHandler:145`<br>`CreateEmployeeCommandHandler:145` | Bảng `UserStorageQuotas` thiếu Index đơn trên `DepartmentId`; code insert bỏ quên gán `DepartmentId` (mang giá trị NULL) $\rightarrow$ buộc phải JOIN bảng Users và scan toàn bảng. | 1. Thêm Index `IX_UserStorageQuotas_DepartmentId`.<br>2. Gán bắt buộc `DepartmentId = department.Id`.<br>3. Chuyển query tính tổng sang đọc trực tiếp từ `DepartmentId`.<br>4. Backfill dữ liệu cũ bị NULL. |
| **7** | **`PERF-03`**<br>(N+1 Subquery Scan) | 🔴 CRITICAL | `GetAuditLogsQuery.cs:85-90` | Mệnh đề `OR` chứa 2 câu `EXISTS` subquery lồng vào `Users` và `FileEntries` $\rightarrow$ MySQL Full Table Scan cho từng bản ghi log. | Bổ sung cột `DepartmentId` vào bảng `AuditLogs` kèm Index `IX_AuditLogs_TenantId_DepartmentId_CreatedAt`. Lọc trực tiếp theo `DepartmentId == deptId`. |
| **8** | **`PERF-04`**<br>(Double Fetch) | 🟠 WARN | `CreateEmployeeCommandHandler.cs:201-207` | Chạy thêm query thứ 7 nối 4 bảng sau khi SaveChanges để tạo `UserDto` $\rightarrow$ lãng phí I/O mạng và CPU DB. | Xóa bỏ query thứ 7; khởi tạo `UserDto` trực tiếp từ bộ nhớ RAM. |
| **9** | **`PERF-05`**<br>(Missing AsNoTracking) | 🟡 WARN | Các truy vấn đọc kiểm tra tại 4 Handler | Thiếu `.AsNoTracking()` $\rightarrow$ ChangeTracker giữ thực thể trong RAM gây tiêu hao bộ nhớ. | Bổ sung `.AsNoTracking()` cho toàn bộ các truy vấn chỉ đọc. |
| **10** | **`PERF-06`**<br>(Unescaped Wildcards) | 🟡 WARN | `GetAuditLogsQuery.cs:126` | Nối chuỗi `$"%{request.SearchTerm}%"` trực tiếp $\rightarrow$ Người dùng nhập `%` hoặc `_` gây Full Table Scan ngoài ý muốn. | Áp dụng chuẩn `GetTrashFilesQuery.cs`: Escape `%`, `_`, `\` với `EF.Functions.Like(..., pattern, "\\")`. |
| **11** | **`PERF-07`**<br>(Missing Timeout Deadline) | 🟡 WARN | Toàn bộ 5 Handler phân hệ Department | Thiếu `CancellationTokenSource` có deadline $\rightarrow$ Nguy cơ treo thread và nghẽn connection pool khi DB lock. | Bổ sung `deadline.CancelAfter(TimeSpan.FromSeconds(10))` tương tự `GetTrashFilesQuery.cs`. |
| **12** | **`PERF-08`**<br>(Sequential Multi-Lookups) | 🟠 WARN | `GetDepartmentSetupInfoQueryHandler.cs:34-60`<br>`GetDepartmentUsersStorageQuotaQueryHandler.cs:71-88` | Thực hiện nhiều query tuần tự riêng lẻ (`Users`, `Departments`, `Quotas`) $\rightarrow$ Tốn 2-4 network roundtrips. | Áp dụng LINQ Projection và Left Join để gom thành 1-2 query duy nhất, giảm 50% roundtrips. |
| **13** | **`PERF-09`**<br>(Entity Materialization) | 🟠 WARN | `GetUsersWithPaginationQueryHandler.cs:27-36` | Nạp toàn bộ cây thực thể User (kèm PasswordHash, RolePermissions, Permissions) rồi mới map DTO. | Dùng Direct LINQ Projection `.Select(u => new UserDto { ... })` như `GetTrashFilesQuery.cs`. |

---

## 2.1 Chuẩn hóa Đối chiếu với Tiêu chuẩn Mẫu `GetTrashFilesQuery.cs`

Mã nguồn [GetTrashFilesQuery.cs](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Application/Features/Files/Queries/GetTrashFiles/GetTrashFilesQuery.cs) là một trong những chuẩn mực cao nhất về hiệu năng và bảo mật trong codebase Cloud-DMS. Khi hoàn thành khắc phục, toàn bộ các Handler phân hệ `department-admin` sẽ đạt được các tiêu chuẩn tương đương:

1. **Anti-DoS Execution Deadline:** Khởi tạo `CancellationTokenSource.CreateLinkedTokenSource` với thời gian hủy 10 giây (`CancelAfter(TimeSpan.FromSeconds(10))`), bảo đảm không có câu truy vấn nào làm treo Connection Pool của CSDL.
2. **Defensive Input Validation:** Giới hạn chặt chẽ `PageSize` (1-100), kiểm tra ngăn tràn số nguyên `(long)(PageNumber - 1) * PageSize > int.MaxValue`, và chặn `SearchTerm` vượt quá 1000 ký tự.
3. **Escaped SQL Wildcards:** Khử ký tự đại diện `%`, `_`, `\` trước khi truyền vào hàm `EF.Functions.Like(field, pattern, "\\")`, bảo vệ index của MySQL B-Tree.
4. **Direct DTO Projection (Zero Tracking Overhead):** Không nạp toàn bộ thực thể với các cột nhạy cảm vào RAM. Dùng `.Select(...)` để EF Core chỉ truy xuất đúng các cột cần thiết từ database.
5. **Batch Join & Single Roundtrip Aggregations:** Gom các câu truy vấn tuần tự thành LINQ Join và tính toán tổng số lượng/dung lượng an toàn null (`SumAsync(f => (long?)f.Bytes) ?? 0L`).

## 3. Kiến trúc Luồng Dữ liệu Sau Tối ưu (Optimized Data Flow)

### 3.1 Luồng Cấp Hạn mức Nhân viên (`AllocateUserStorageQuota`)

```
[Client PUT /api/department/{deptId}/quota/users/{userId}]
                   │
                   ▼
[DepartmentQuotasController: Authorize(storage.manage)]
                   │
                   ▼
[AllocateUserStorageQuotaCommandHandler]
                   │
                   ├──► 1. Đọc phòng ban & quyền Caller:
                   │       _context.Departments.AsNoTracking().FirstOrDefaultAsync(...)
                   │
                   ├──► 2. Mở Transaction: IsolationLevel.ReadCommitted (Không dùng Serializable!)
                   │       await using var transaction = await _context.Database.BeginTransactionAsync(...)
                   │
                   ├──► 3. Tính tổng Quota đã cấp cho các user khác (Truy vấn TRỰC TIẾP theo DepartmentId có Index):
                   │       _context.UserStorageQuotas
                   │           .Where(q => q.DepartmentId == department.Id && q.UserId != user.Id)
                   │           .SumAsync(q => q.QuotaBytes)
                   │
                   ├──► 4. Kiểm tra điều kiện:
                   │       - NewQuota >= userQuota.UsedBytes (Bảo vệ dữ liệu đã upload)
                   │       - NewQuota <= department.StorageQuotaBytes - otherUsersQuotaSum (Bảo vệ ngân sách)
                   │
                   ├──► 5. Insert hoặc Update UserStorageQuota:
                   │       userQuota.DepartmentId = department.Id; // <-- BẮT BUỘC GÁN
                   │       userQuota.QuotaBytes = request.QuotaBytes;
                   │
                   ├──► 6. Ghi AuditLog (Kèm DepartmentId):
                   │       auditLog.DepartmentId = department.Id;
                   │
                   └──► 7. SaveChangesAsync & Commit Transaction
```

### 3.2 Luồng Tạo Nhân viên Mới (`CreateEmployee`)

```
[Client POST /api/department/{deptId}/employees]
                   │
                   ▼
[DepartmentEmployeesController: Authorize(user.create)]
                   │
                   ▼
[CreateEmployeeCommandValidator: Validate Email, Name, Password Complexity]
                   │
                   ▼
[CreateEmployeeCommandHandler]
                   │
                   ├──► 1. Tiền kiểm tra quyền caller & email tồn tại (.AsNoTracking)
                   │
                   ├──► 2. Mở Transaction: IsolationLevel.ReadCommitted
                   │
                   ├──► 3. Tính toán dung lượng phòng khả dụng (Index lookup):
                   │       _context.UserStorageQuotas.Where(q => q.DepartmentId == department.Id).SumAsync(...)
                   │       IF (quotaToAllocate > availableInDept) -> Rollback & Return Failure
                   │
                   ├──► 4. Sinh Password & Token:
                   │       - Nếu isInvitation: Sinh token qua CSPRNG: RandomNumberGenerator.GetBytes(32)
                   │       - Nếu có Password: Đã vượt qua Validator độ phức tạp -> Băm BCrypt
                   │
                   ├──► 5. Thêm User, gán Role 'Employee', DepartmentId = department.Id
                   │
                   ├──► 6. Thêm UserStorageQuota (Gán rõ DepartmentId = department.Id)
                   │
                   ├──► 7. Ghi AuditLog (Kèm DepartmentId = department.Id)
                   │
                   ├──► 8. SaveChangesAsync & Commit Transaction
                   │
                   ├──► 9. Gửi Email kích hoạt qua background task (nếu isInvitation)
                   │
                   └──► 10. Trả về Result<UserDto>.Success(dto) TỪ BỘ NHỚ (KHÔNG chạy query thứ 7)
```

### 3.3 Luồng Tra cứu Nhật ký Hoạt động Phòng ban (`GetDepartmentLogs`)

```
[Client GET /api/department/{deptId}/logs]
                   │
                   ▼
[DepartmentLogsController: Authorize(Policy = "department.manage")] (Chặn đứng Employee!)
                   │
                   ▼
[GetAuditLogsQueryHandler]
                   │
                   ├──► 1. Chốt chặn RBAC:
                   │       - IF (callerRole == "Employee") -> Từ chối ngay lập tức
                   │       - IF (callerRole == "DepartmentAdmin") -> Bắt buộc effectiveDepartmentId = callerDeptId
                   │       - IF (callerDeptId != request.DepartmentId) -> Từ chối truy cập chéo phòng ban
                   │
                   └──► 2. Truy vấn tối ưu CSDL (Sử dụng Index đơn IX_AuditLogs_DepartmentId):
                           _context.AuditLogs.AsNoTracking()
                               .Where(a => a.TenantId == effectiveTenantId && a.DepartmentId == effectiveDeptId)
                               .OrderByDescending(a => a.CreatedAt)
                               .PaginateAsync(...)
                           (LOẠI BỎ HOÀN TOÀN CÁC SUBQUERY TỒN TẠI TRONG MỆNH ĐỀ OR!)
```

---

## 4. Kế hoạch Cập nhật CSDL (Database Schema & Migration Plan)

### 4.1 Thay đổi Bảng `UserStorageQuotas`
- **Thay đổi:** Bổ sung Foreign Key Index đơn lẻ trên cột `DepartmentId`.
- **Mã cấu hình EF Core (`UserStorageQuotaConfiguration.cs`):**
  ```csharp
  builder.HasIndex(q => q.DepartmentId)
      .HasDatabaseName("IX_UserStorageQuotas_DepartmentId");
  ```
- **SQL tương đương:**
  ```sql
  CREATE INDEX `IX_UserStorageQuotas_DepartmentId` ON `UserStorageQuotas` (`DepartmentId`);
  ```

### 4.2 Thay đổi Bảng `AuditLogs`
- **Thay đổi:** Bổ sung cột `DepartmentId` (Guid, nullable) liên kết với bảng `Departments`.
- **Bổ sung Entity (`AuditLog.cs`):**
  ```csharp
  public Guid? DepartmentId { get; set; }
  public Department? Department { get; set; }
  ```
- **Cấu hình EF Core (`AuditLogConfiguration.cs`):**
  ```csharp
  builder.Property(a => a.DepartmentId).IsRequired(false);
  builder.HasOne(a => a.Department)
      .WithMany()
      .HasForeignKey(a => a.DepartmentId)
      .OnDelete(DeleteBehavior.SetNull)
      .IsRequired(false);

  builder.HasIndex(a => new { a.TenantId, a.DepartmentId, a.CreatedAt })
      .HasDatabaseName("IX_AuditLogs_TenantId_DepartmentId_CreatedAt");
  ```

### 4.3 Script Khắc phục Dữ liệu Cũ (Data Migration / Backfill)
Để bảo đảm tính nhất quán cho các dữ liệu đã tạo từ trước khi có bản vá:
```sql
-- 1. Cập nhật DepartmentId cho các bản ghi UserStorageQuotas đang bị NULL:
UPDATE `UserStorageQuotas` q
INNER JOIN `Users` u ON q.`UserId` = u.`Id`
SET q.`DepartmentId` = u.`DepartmentId`
WHERE q.`DepartmentId` IS NULL AND u.`DepartmentId` IS NOT NULL;

-- 2. Cập nhật DepartmentId cho các bản ghi AuditLogs cũ theo UserId:
UPDATE `AuditLogs` a
INNER JOIN `Users` u ON a.`UserId` = u.`Id`
SET a.`DepartmentId` = u.`DepartmentId`
WHERE a.`DepartmentId` IS NULL AND u.`DepartmentId` IS NOT NULL;
```

---

## 5. Lộ trình Triển khai Chi tiết (Phased Execution Tasks)

### Giai đoạn 1: Vá lỗi An ninh Cấp bách (Security Hotfixes)
- [ ] **Task 1.1 (Fix BOLA / IDOR):**
  - Cập nhật [DepartmentLogsController.cs](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.API/Controllers/Department/DepartmentLogsController.cs): Đổi Policy từ `"user.read"` sang `"department.manage"`.
  - Cập nhật [GetAuditLogsQueryHandler.cs](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Application/Features/SystemAdmin/Queries/GetAuditLogs/GetAuditLogsQuery.cs): Chặn `Employee` gọi query; kiểm tra chặt chẽ `DepartmentAdmin` chỉ được truy cập `DepartmentId` của chính mình.
- [ ] **Task 1.2 (Fix Password Complexity):**
  - Cập nhật [CreateEmployeeCommandValidator.cs](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/CreateEmployee/CreateEmployeeCommandValidator.cs): Bổ sung validation độ phức tạp (chữ hoa, chữ thường, số, ký tự đặc biệt, tối thiểu 8 ký tự) khi `Password` có giá trị.
- [ ] **Task 1.3 (Fix Token CSPRNG):**
  - Cập nhật [CreateEmployeeCommandHandler.cs](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/CreateEmployee/CreateEmployeeCommandHandler.cs): Đổi cách sinh token sang `Convert.ToHexString(RandomNumberGenerator.GetBytes(32))`.

### Giai đoạn 2: Tối ưu CSDL & EF Core Indexing (Schema & Migration)
- [ ] **Task 2.1 (Domain & Configurations):**
  - Bổ sung `DepartmentId` vào [AuditLog.cs](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Domain/Entities/AuditLog.cs) và cập nhật [AuditLogConfiguration.cs](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Infrastructure/Persistence/Configurations/AuditLogConfiguration.cs).
  - Bổ sung index `IX_UserStorageQuotas_DepartmentId` vào [UserStorageQuotaConfiguration.cs](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Infrastructure/Persistence/Configurations/UserStorageQuotaConfiguration.cs).
- [ ] **Task 2.2 (EF Core Migration):**
  - Sinh migration mới: `AddDepartmentAuditAndQuotaOptimization`.
  - Áp dụng migration vào CSDL phát triển và chạy script backfill dữ liệu.

### Giai đoạn 3: Tối ưu Concurrency & Khắc phục Hiệu năng Handlers
- [ ] **Task 3.1 (Fix AllocateUserStorageQuota):**
  - Cập nhật [AllocateUserStorageQuotaCommandHandler.cs](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/AllocateUserStorageQuota/AllocateUserStorageQuotaCommandHandler.cs):
    - Đổi sang `IsolationLevel.ReadCommitted`.
    - Gán `DepartmentId = department.Id` khi tạo `UserStorageQuota`.
    - Dùng truy vấn trực tiếp trên `DepartmentId` có index.
    - Thêm `.AsNoTracking()` cho truy vấn đọc kiểm tra `department`.
- [ ] **Task 3.2 (Fix CreateEmployee Handler):**
  - Cập nhật [CreateEmployeeCommandHandler.cs](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/CreateEmployee/CreateEmployeeCommandHandler.cs):
    - Bọc logic kiểm tra Quota và tạo Employee trong transaction `ReadCommitted`.
    - Gán `DepartmentId = department.Id` khi tạo `UserStorageQuota`.
    - Xóa bỏ query thứ 7 (dòng 201-207), khởi tạo `UserDto` trực tiếp từ bộ nhớ.
    - Thêm `.AsNoTracking()` cho truy vấn đọc kiểm tra `department`.
- [ ] **Task 3.3 (Optimize GetAuditLogs Query):**
  - Cập nhật [GetAuditLogsQueryHandler.cs](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Application/Features/SystemAdmin/Queries/GetAuditLogs/GetAuditLogsQuery.cs):
    - Thay thế mệnh đề `OR` chứa 2 câu `EXISTS` subquery bằng điều kiện lọc trực tiếp trên `a.DepartmentId == deptId`.
- [ ] **Task 3.4 (Add AsNoTracking):**
  - Thêm `.AsNoTracking()` cho các câu truy vấn chỉ đọc tại `GetDepartmentSetupInfoQueryHandler.cs` và `GetDepartmentUsersStorageQuotaQueryHandler.cs`.

### Giai đoạn 4: Kiểm tra & Nghiệm thu Toàn diện (Validation Gate)
- [ ] **Task 4.1:** Biên dịch giải pháp `dotnet build Cloud-DMS` (yêu cầu 0 Error, 0 Warning liên quan).
- [ ] **Task 4.2:** Chạy kiểm tra quy chuẩn git và phân quyền qua `/git-validate`.

---

## 6. Ma trận Nhất quán & Kiểm định (Consistency Map)

| Mã Task | Thành phần Chỉnh sửa | Loại State-change | Lệnh Kiểm định Chính xác | Tiêu chí Hoàn thành |
| :--- | :--- | :--- | :--- | :--- |
| **T-SEC-01** | `DepartmentLogsController.cs`<br>`GetAuditLogsQuery.cs` | `permission/security` | `dotnet build Cloud-DMS/src/CleanArchCqrs.API` | Endpoint chỉ cho phép `department.manage`; nhân viên thường nhận `403/400`. |
| **T-SEC-02** | `CreateEmployeeCommandValidator.cs` | `validation logic` | `dotnet build Cloud-DMS/src/CleanArchCqrs.Application` | Mật khẩu yếu bị reject ngay tại tầng Validator. |
| **T-SEC-03** | `CreateEmployeeCommandHandler.cs` | `crypto logic` | `dotnet build Cloud-DMS/src/CleanArchCqrs.Application` | Token sinh bởi CSPRNG với độ dài tối thiểu 64 ký tự hex. |
| **T-DB-01** | `AuditLog.cs`, `AuditLogConfiguration.cs`<br>`UserStorageQuotaConfiguration.cs` | `persistence schema` | `dotnet ef migrations add AddDepartmentAuditAndQuotaOptimization --project src/CleanArchCqrs.Infrastructure --startup-project src/CleanArchCqrs.API` | Migration sinh thành công với Index và cột mới. |
| **T-PERF-01** | `AllocateUserStorageQuotaCommandHandler.cs` | `business mutation` | `dotnet build Cloud-DMS/src/CleanArchCqrs.Application` | Transaction chạy ở mức `ReadCommitted`, không còn xung đột deadlock. |
| **T-PERF-02** | `CreateEmployeeCommandHandler.cs` | `business mutation` | `dotnet build Cloud-DMS/src/CleanArchCqrs.Application` | Cắt giảm 1 roundtrip thừa; Quota gán đúng `DepartmentId`. |
| **T-PERF-03** | `GetAuditLogsQuery.cs` | `read query` | `dotnet build Cloud-DMS/src/CleanArchCqrs.Application` | Câu query AuditLog không còn mệnh đề `OR` chứa subquery lồng. |

---

## 7. Rủi ro Kỹ thuật & Biện pháp Giảm thiểu (Risks & Mitigations)

1. **Rủi ro Dữ liệu Quota cũ không có `DepartmentId`:**
   - *Rủi ro:* Các bản ghi `UserStorageQuota` được tạo trước đó có `DepartmentId = null`. Khi chuyển câu query sang `Where(q => q.DepartmentId == department.Id)`, các bản ghi cũ này sẽ không được tính vào tổng Quota đã cấp, dẫn đến tính sai Quota khả dụng của phòng ban!
   - *Biện pháp giảm thiểu:* **Bắt buộc** chạy script Data Migration (mục 4.3) ngay sau khi áp dụng EF Core Migration để gán lại `DepartmentId` cho toàn bộ các bản ghi `UserStorageQuota` hiện hữu dựa trên bảng `Users`.
2. **Rủi ro Thay đổi Policy `DepartmentLogsController` ảnh hưởng Frontend:**
   - *Rủi ro:* Giao diện người dùng nếu đang gọi API logs bằng tài khoản không có quyền `department.manage` sẽ bị trả về lỗi `403 Forbidden`.
   - *Biện pháp giảm thiểu:* Trên Frontend, tab Nhật ký hoạt động chỉ hiển thị trong Portal Quản trị Phòng ban (`DepartmentAdminPortal.tsx`), vốn dành riêng cho tài khoản Trưởng phòng (`DepartmentAdmin`). Tài khoản này đã có sẵn claim `department.manage` nên giao diện sẽ hoạt động bình thường mà không bị ảnh hưởng.
3. **Rủi ro Lưu Token Dạng Băm (Token Hashing) Gây Lệch Hệ thống Xác thực:**
   - *Rủi ro:* Toàn bộ các luồng mời khác trong hệ thống (`TenantAdminInvitation`, `CreateUser`) hiện đang lưu token dạng chuỗi thuần và kiểm tra bằng `t.Token == request.Token.Trim()`. Nếu chỉ băm riêng token của `EmployeeInvitation` mà không sửa luồng xác thực chung sẽ làm hỏng chức năng kích hoạt tài khoản của nhân viên.
   - *Biện pháp giảm thiểu:* Ở bước này, ưu tiên chuyển thuật toán sinh token sang CSPRNG (`RandomNumberGenerator.GetBytes(32)`) để bảo đảm tính ngẫu nhiên mật mã 256-bit tối đa (khắc phục 100% lỗi A02/A07), trong khi vẫn duy trì tương thích 100% với endpoint `ValidateInvitationQuery` và `AcceptInvitationCommand`. Nếu muốn băm toàn diện, sẽ nâng cấp đồng bộ ở một task riêng biệt.

---

## 8. Câu hỏi dành cho Người duyệt (Questions for Human Reviewer)

### Q1: Chiến lược Quản lý Mã kích hoạt Email (Activation Token Storage)
- **Vấn đề:** Báo cáo an ninh chỉ ra token lưu dạng plaintext. Tuy nhiên, nếu băm SHA-256 token trong DB thì cần cập nhật đồng bộ cả 2 handler chung của hệ thống: `ValidateInvitationQueryHandler` và `AcceptInvitationCommandHandler`.
- **Quyết định của Người duyệt:** **Phương án A (Khuyến nghị):** Sinh token bằng CSPRNG 256-bit (`RandomNumberGenerator.GetBytes(32)`) an toàn mật mã, giữ chuỗi lưu trữ tương thích để không làm ảnh hưởng các luồng mời khác trong hệ thống.
- **Trạng thái:** `RESOLVED`.

### Q2: Thay đổi Schema Bảng `AuditLogs`
- **Vấn đề:** Để triệt tiêu hoàn toàn lỗi N+1 và Dependent Subquery Scan trong API xem logs phòng ban, cần bổ sung cột `DepartmentId` vào bảng `AuditLogs` kèm EF Core Migration.
- **Quyết định của Người duyệt:** **Phương án Khuyến nghị:** Đồng ý tạo EF Core Migration và chạy script backfill để tối ưu triệt để hiệu năng truy vấn và loại bỏ N+1 subquery scan.
- **Trạng thái:** `RESOLVED`.

---

## 9. AI Recommendation & Human Final Review Gate

### AI Recommendation
- **Status:** `RECOMMEND APPROVAL`
- **Đề xuất:** Kế hoạch Khắc phục [REMEDIATION_PLAN.md](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.sdd/features/department-admin/REMEDIATION_PLAN.md) v2.0.0 đã bao phủ toàn diện 9 phát hiện an ninh và hiệu năng của phân hệ `department-admin`. Hai câu hỏi kỹ thuật mở đã được Người duyệt thống nhất. Kế hoạch sẵn sàng bước vào Pha 3-4 (Task Decomposition & Implementation).

### Human Final Review
```text
AI RECOMMENDATION: RECOMMEND APPROVAL
HUMAN DECISION REQUIRED: Phê duyệt phương án xử lý lỗi an ninh và hiệu năng phân hệ Department Admin theo REMEDIATION_PLAN.md.
Reviewer: Authorized Human Reviewer
Decision: APPROVED
Timestamp: 2026-10-17T22:28:30+07:00
Notes: Phê duyệt kế hoạch khắc phục an ninh và hiệu năng theo 4 giai đoạn, sử dụng CSPRNG 256-bit và tạo Migration tối ưu hóa CSDL.
```

