# Báo cáo Đánh giá Hiệu năng & Rà soát Tối ưu hóa Phân hệ Department Admin (PERFORMANCE_REVIEW.md)

- **Feature Slug:** `department-admin`
- **Phân hệ:** `Department Management & Employee Storage Administration`
- **Mã nguồn thẩm định:**
  - `src/CleanArchCqrs.API/Controllers/Department/`
  - `src/CleanArchCqrs.Application/Features/DepartmentAdmin/`
  - `src/CleanArchCqrs.Infrastructure/Persistence/Configurations/UserStorageQuotaConfiguration.cs`
  - `src/CleanArchCqrs.Infrastructure/Persistence/Configurations/DepartmentConfiguration.cs`
- **Framework & ORM Binding:** `.NET 8 / C# 12 / Entity Framework Core 8 / MySQL Pomelo Provider / CQRS MediatR`
- **Quy chuẩn kiểm định:** [efcore-performance-reviewer](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.agents/skills/efcore-performance-reviewer/SKILL.md), [sql-performance-tuner](file:///d:/Ky%209/DoAn_2/Cloud-DMS/.agents/skills/sql-performance-tuner/SKILL.md) & [CONSTITUTION.md](file:///d:/Ky%209/DoAn_2/Cloud-DMS/CONSTITUTION.md)
- **Trạng thái:** `PENDING HUMAN REVIEW`

---

## 1. Báo cáo Thẩm định Hiệu năng CSDL (PERSISTENCE PERFORMANCE AUDIT REPORT)

```text
========================================================================================
PERSISTENCE PERFORMANCE AUDIT REPORT
Feature: department-admin | Profile: v1.0.0 | Binding: MySQL 8.0 + EF Core 8 (Pomelo)
========================================================================================

LAYER VIOLATION:
  [ARCH-01] None — 100% các Controller phân hệ Department đều tuân thủ Clean Architecture,
  giao tiếp qua MediatR Command/Query, không có hành vi gọi DBContext trực tiếp tại Interface layer.

CRITICAL FINDINGS:
  [CRIT-01] [N+1 / UNINDEXED DEPENDENT SUBQUERY SCANS IN AUDIT LOG QUERY]
  Path: src/CleanArchCqrs.Application/Features/SystemAdmin/Queries/GetAuditLogs/GetAuditLogsQuery.cs:85-90
        (được kích hoạt bởi DepartmentLogsController:29-38)
  Evidence:
    Khi lọc Audit Log theo phòng ban (DepartmentId), câu truy vấn sinh ra biểu thức OR phức hợp:
      query = query.Where(a =>
          (a.User != null && a.User.DepartmentId == deptId) ||
          ((a.EntityName == "User" || a.EntityName == "UserStorageQuota") && _context.Users.Any(u => u.Id == a.EntityId && u.DepartmentId == deptId)) ||
          (a.EntityName == "Department" && a.EntityId == deptId) ||
          (a.EntityName == "FileEntry" && _context.FileEntries.Any(f => f.Id == a.EntityId && (f.DepartmentId == deptId || f.OwningDepartmentId == deptId))));
  Impact:
    MySQL không thể tối ưu hóa chỉ mục (Index) trên biểu thức OR chứa nhiều tương quan EXISTS.
    Khi bảng AuditLogs, Users và FileEntries đạt từ 50.000 bản ghi, câu truy vấn sẽ thực hiện
    Dependent Subquery Full Table Scan cho từng bản ghi log, gây nghẽn CPU CSDL và làm treo API GetDepartmentLogs.

  [CRIT-02] [DEADLOCK & SEVERE LOCK CONTENTION VIA ISOLATIONLEVEL.SERIALIZABLE]
  Path: src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/AllocateUserStorageQuota/AllocateUserStorageQuotaCommandHandler.cs:87-89
  Evidence:
    Khởi tạo Transaction với mức cô lập cao nhất:
      await using var transaction = await _context.Database.BeginTransactionAsync(
          IsolationLevel.Serializable, cancellationToken);
    Bên trong transaction đọc và ghi trên 4 bảng: Users, Departments, UserStorageQuotas, AuditLogs.
  Impact:
    Trong MySQL InnoDB, mức Serializable biến mọi câu lệnh SELECT thành SELECT ... FOR SHARE
    và áp đặt Next-Key Lock (khóa dải bản ghi). Khi 2 Trưởng phòng cùng lúc điều chỉnh Quota cho nhân viên
    trong cùng một Tenant, InnoDB sẽ xung đột khóa dải và dẫn đến Deadlock:
    "Deadlock found when trying to get lock; try restarting transaction", làm fail request của người dùng.

  [CRIT-03] [MISSING INDEX & UNPOPULATED FOREIGN KEY ON USERSTORAGEQUOTAS.DEPARTMENTID]
  Path: src/CleanArchCqrs.Infrastructure/Persistence/Configurations/UserStorageQuotaConfiguration.cs:40-42
        và Commands/AllocateUserStorageQuota/AllocateUserStorageQuotaCommandHandler.cs:145-152
        và Commands/CreateEmployee/CreateEmployeeCommandHandler.cs:145-152
  Evidence:
    1. Bảng UserStorageQuotas chỉ có chỉ mục kết hợp: (UserId, DepartmentId). KHÔNG CÓ chỉ mục riêng cho DepartmentId.
       Theo nguyên tắc tiền tố bên trái (Leftmost Prefix Rule) của B-Tree MySQL, các câu truy vấn lọc theo
       WHERE DepartmentId = @deptId hoàn toàn KHÔNG THỂ sử dụng chỉ mục này!
    2. Khi khởi tạo UserStorageQuota mới trong cả hai handler (AllocateQuota và CreateEmployee),
       trường `DepartmentId` hoàn toàn BỊ BỎ QUÊN (mang giá trị NULL).
    3. Hậu quả là code phải truy vấn gián tiếp qua bảng User:
         _context.UserStorageQuotas.Where(q => q.User.DepartmentId == department.Id).SumAsync(...)
       Buộc MySQL phải thực hiện LEFT OUTER JOIN UserStorageQuotas với Users và quét toàn bảng để tính tổng Quota.
  Impact:
    Tăng chi phí I/O và độ trễ tính toán Quota lên gấp 10-20 lần so với việc truy vấn trực tiếp trên cột có chỉ mục.

WARNING FINDINGS:
  [WARN-01] [EXCESSIVE DATABASE ROUNDTRIPS IN COMMAND HANDLERS]
  Path: AllocateUserStorageQuotaCommandHandler.cs (6-7 roundtrips/request)
        CreateEmployeeCommandHandler.cs (7 roundtrips/request)
  Evidence:
    - Trong AllocateUserStorageQuotaCommandHandler:
      1. Departments.FirstOrDefaultAsync (đọc kiểm tra phòng)
      2. Users.Select(u => u.TenantId) (lấy TenantId của caller)
      3. Users.Select(u => u.DepartmentId) (lấy DeptId của caller)
      4. Users.Include(u => u.Department).FirstOrDefaultAsync (lấy User cần cấp - đọc lại Department lần 2!)
      5. UserStorageQuotas.FirstOrDefaultAsync (lấy Quota cũ)
      6. UserStorageQuotas.Where(q => q.User.DepartmentId...).SumAsync (tính tổng Quota)
      7. SaveChangesAsync & Commit
    - Trong CreateEmployeeCommandHandler:
      Sau khi SaveChanges thành công, code chạy thêm 1 câu truy vấn thứ 7 ở dòng 201-207:
        var createdUser = await _context.Users.AsNoTracking()
            .Include(u => u.Tenant).Include(u => u.Department).Include(u => u.UserRoles).ThenInclude(ur => ur.Role)...
      để tạo UserDto, mặc dù toàn bộ thông tin này ĐÃ CÓ SẴN trong bộ nhớ (In-memory)!
  Impact:
    Gây lãng phí băng thông mạng nội bộ (Network Latency) và giữ kết nối DB connection pool quá lâu.

  [WARN-02] [DOUBLE FETCH & REDUNDANT 4-LEVEL INCLUDES IN GETUSERSWITHPAGINATION]
  Path: src/CleanArchCqrs.Application/Features/SystemAdmin/Queries/GetUsersWithPagination/GetUsersWithPaginationQueryHandler.cs:27-36, 129, 138
        (được kích hoạt bởi DepartmentEmployeesController:49-65)
  Evidence:
    - Câu query đính kèm 4 cấp Include (Tenant, Department, UserRoles -> Role -> RolePermissions -> Permission).
    - Dòng 129 gọi `await query.CountAsync(cancellationToken)` với toàn bộ cây Include cồng kềnh này.
    - Dòng 138 nạp toàn bộ thực thể User (bao gồm cột nhạy cảm như PasswordHash) vào RAM rồi mới map sang UserDto qua FromEntity.
  Impact:
    Tốn chi phí biên dịch Expression Tree, tiêu hao tài nguyên RAM máy chủ Web API và truyền tải dữ liệu thừa qua mạng.

  [WARN-03] [MISSING ASNOTRACKING ON READ-ONLY PRE-VALIDATIONS]
  Path: AllocateUserStorageQuotaCommandHandler.cs:38
        CreateEmployeeCommandHandler.cs:41
        GetDepartmentSetupInfoQueryHandler.cs:58
        GetDepartmentUsersStorageQuotaQueryHandler.cs:26
  Evidence:
    Các câu truy vấn đọc thông tin Department phục vụ kiểm tra điều kiện đều thiếu `.AsNoTracking()`.
  Impact:
    EF Core ChangeTracker phải nạp và theo dõi thực thể trong bộ nhớ, làm chậm quá trình xử lý Garbage Collection.

  [WARN-04] [UNESCAPED LIKE WILDCARDS IN AUDIT LOG SEARCH]
  Path: src/CleanArchCqrs.Application/Features/SystemAdmin/Queries/GetAuditLogs/GetAuditLogsQuery.cs:126
  Evidence:
    Câu query search dùng chuỗi nối trực tiếp: var searchPattern = $"%{request.SearchTerm.Trim()}%";
    hoàn toàn không escape các ký tự đặc biệt '%', '_', '\' như chuẩn trong GetTrashFilesQuery.cs.
  Impact:
    Người dùng nhập ký tự wildcard sẽ kích hoạt full table pattern scan không mong muốn trên bảng AuditLogs.

  [WARN-05] [MISSING BOUNDED EXECUTION DEADLINE TIMEOUTS]
  Path: Toàn bộ 5 Handler phân hệ Department
  Evidence:
    Không có handler nào khởi tạo CancellationTokenSource với deadline (ví dụ CancelAfter 10s) như chuẩn
    của GetTrashFilesQuery.cs.
  Impact:
    Khi CSDL bị nghẽn I/O hoặc lock contention, các request có thể bị treo giữ connection pool vô hạn định.

  [WARN-06] [SEQUENTIAL MULTI-TABLE LOOKUPS IN GETDEPARTMENTSETUPINFO]
  Path: GetDepartmentSetupInfoQueryHandler.cs:34-60
  Evidence:
    Nạp toàn bộ entity User kèm 2 cấp Include chỉ để lấy tên và tenant name, sau đó lại chạy thêm 1 câu
    Departments.FirstOrDefaultAsync thứ 2 nếu user đã có departmentId.
  Impact:
    Tốn 2 network roundtrips riêng biệt thay vì 1 câu Direct Projection duy nhất.

PASSED:
  - Phân trang đầy đủ: Endpoint `GetDepartmentEmployees` áp dụng phân trang và giới hạn PageSize tối đa 100 theo chuẩn chống DoS.
  - Xử lý Transaction có cấu trúc: `AllocateUserStorageQuotaCommandHandler` sử dụng `ExecutionStrategy` để hỗ trợ retry khi gặp lỗi tạm thời.

REMEDIATION:
  - Pattern 1 (Sửa CRIT-01): Chuẩn hóa cấu trúc AuditLog: Bổ sung trực tiếp cột `DepartmentId` (Guid?) vào bảng `AuditLogs`
    kèm Index `IX_AuditLogs_TenantId_DepartmentId_CreatedAt`. Loại bỏ toàn bộ biểu thức OR chứa Dependent Subqueries.
  - Pattern 2 (Sửa CRIT-02): Hạ mức cô lập từ `IsolationLevel.Serializable` xuống `IsolationLevel.ReadCommitted`
    hoặc dùng Pessimistic Row Lock (`FOR UPDATE`) / Atomic Compare-And-Swap (CAS) trên bảng `Departments`.
  - Pattern 3 (Sửa CRIT-03):
    1. Bổ sung Migration tạo Index riêng: `CREATE INDEX IX_UserStorageQuotas_DepartmentId ON UserStorageQuotas(DepartmentId);`.
    2. Khi thêm mới UserStorageQuota, bắt buộc gán `DepartmentId = department.Id`.
    3. Đổi câu tính tổng thành: `_context.UserStorageQuotas.Where(q => q.DepartmentId == department.Id).SumAsync(...)`.
  - Pattern 4 (Sửa WARN-01 & WARN-02):
    1. Loại bỏ query thứ 7 trong `CreateEmployeeCommandHandler`, tự khởi tạo `UserDto` trực tiếp từ các biến đã có trong RAM.
    2. Áp dụng `.AsNoTracking()` cho toàn bộ các truy vấn tiền kiểm tra.
    3. Dùng Custom Projection `.Select(u => new UserDto { ... })` cho `GetUsersWithPaginationQueryHandler`.
  - Pattern 5 (Chuẩn hóa theo GetTrashFilesQuery.cs):
    1. Bổ sung `deadline.CancelAfter(TimeSpan.FromSeconds(10))` cho toàn bộ các Handler.
    2. Escape ký tự wildcard `%`, `_`, `\` với `EF.Functions.Like(..., pattern, "\\")`.
    3. Gộp query User và Quota trong `GetDepartmentUsersStorageQuota` bằng LINQ Left Join.
========================================================================================
```

---

## 2. Bảng Đối chiếu Pattern Chuẩn (Theo `efcore-performance-reviewer`)

| Mã Rule | Tên Pattern Chuẩn | Hiện trạng trong Phân hệ Department | Đánh giá | Mức độ |
| :--- | :--- | :--- | :---: | :---: |
| **`[N+1]`** | Batch Query thay vì Dependent Subqueries | Audit log theo phòng ban dùng 2 câu `EXISTS` subquery lồng nhau trong mệnh đề OR | **VIOLATION** | 🔴 CRITICAL |
| **`[CAS]`** | Cập nhật nguyên tử thay vì Serializable Lock | Dùng `IsolationLevel.Serializable` gây nghẽn khóa và deadlock trên MySQL InnoDB | **VIOLATION** | 🔴 CRITICAL |
| **`[INDEX]`** | Chỉ mục bao phủ cho Foreign Key | Thiếu index đơn lẻ trên `UserStorageQuotas(DepartmentId)`; bỏ quên gán FK | **VIOLATION** | 🔴 CRITICAL |
| **`[ROUNDTRIP]`**| Giảm thiểu số lượt gọi CSDL lặp | 6-7 roundtrips cho mỗi command; nhiều query tuần tự không cần thiết | **WARNING** | 🟠 HIGH |
| **`[PROJ]`** | Direct Projection thay vì Entity Materialization | `GetUsersWithPagination` nạp full entity kèm 4 cấp Include rồi mới map DTO; `GetDepartmentSetupInfo` nạp 2 query | **WARNING** | 🟠 HIGH |
| **`[PAGE]`** | Bounded Pagination & Anti-DoS | Áp dụng `Math.Clamp(size, 1, 100)` nhưng thiếu escape LIKE wildcard và deadline timeout | **WARNING** | 🟡 MEDIUM |
| **`[TIMEOUT]`**| Bounded Execution Deadline | Chưa có handler nào áp dụng `deadline.CancelAfter(10s)` | **WARNING** | 🟡 MEDIUM |

---

## 3. Mã Nguồn Đề xuất Tối ưu Hóa (Code Remediations)

### Đề xuất 1: Loại bỏ Deadlock và Chuyển sang Atomic Check
Trong [AllocateUserStorageQuotaCommandHandler.cs](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/AllocateUserStorageQuota/AllocateUserStorageQuotaCommandHandler.cs):
```csharp
// Thay vì IsolationLevel.Serializable, dùng ReadCommitted kết hợp Optimistic Concurrency hoặc Row Lock
await using var transaction = await _context.Database.BeginTransactionAsync(
    IsolationLevel.ReadCommitted, cancellationToken);

// Bổ sung gán DepartmentId khi tạo mới Quota
if (userQuota == null)
{
    userQuota = new UserStorageQuota
    {
        Id = Guid.NewGuid(),
        UserId = user.Id,
        DepartmentId = department.Id, // <-- BẮT BUỘC GÁN
        QuotaBytes = request.QuotaBytes,
        UsedBytes = 0
    };
    await _context.UserStorageQuotas.AddAsync(userQuota, cancellationToken);
}
```

### Đề xuất 2: Loại bỏ Double Fetch (Query thừa thứ 7)
Trong [CreateEmployeeCommandHandler.cs](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/CreateEmployee/CreateEmployeeCommandHandler.cs):
```csharp
// XÓA BỎ đoạn query lại createdUser từ dòng 201-207.
// Khởi tạo trực tiếp DTO từ dữ liệu đã có sẵn trong bộ nhớ:
var dto = new UserDto
{
    Id = user.Id,
    Email = user.Email,
    FirstName = user.FirstName,
    LastName = user.LastName,
    PhoneNumber = user.PhoneNumber,
    TenantId = user.TenantId,
    TenantName = department.Tenant?.Name,
    DepartmentId = department.Id,
    DepartmentName = department.Name,
    IsActive = user.IsActive,
    Roles = [employeeRole.Name],
    CreatedAt = user.CreatedAt
};

return Result<UserDto>.Success(dto);
```

### Đề xuất 3: Tối ưu Chỉ mục CSDL (Database Indexing)
Trong [UserStorageQuotaConfiguration.cs](file:///d:/Ky%209/DoAn_2/Cloud-DMS/src/CleanArchCqrs.Infrastructure/Persistence/Configurations/UserStorageQuotaConfiguration.cs):
```csharp
// Bổ sung Index đơn cho DepartmentId để tăng tốc độ tính tổng SumAsync và Where
builder.HasIndex(q => q.DepartmentId)
    .HasDatabaseName("IX_UserStorageQuotas_DepartmentId");
```

---

## 4. AI Agent Recommendation & Human Review Gate

### AI Agent Recommendation
- **Đánh giá tổng thể:** `PERFORMANCE RISK` — Cần ưu tiên khắc phục lỗi Deadlock Serializable `[CRIT-02]` và bổ sung Index cho `UserStorageQuotas(DepartmentId)` `[CRIT-03]`.
- **Tác động Schema:** Cần 1 migration bổ sung index `IX_UserStorageQuotas_DepartmentId` và thêm cột `DepartmentId` vào bảng `AuditLogs`.
- **Trạng thái:** `PENDING HUMAN REVIEW`

### Human Final Review
```text
AI RECOMMENDATION: PENDING HUMAN REVIEW
HUMAN DECISION REQUIRED: Phê duyệt phương án tối ưu hóa hiệu năng EF Core (bỏ Serializable, thêm Index DepartmentId, xóa bỏ Double Fetch).
NEXT STEP: Authorized Human reviewer records APPROVED, REVISE, or REJECTED in this review block.
Reviewer: ___________________
Decision: PENDING
Timestamp: ___________________
Notes: ___________________
```
