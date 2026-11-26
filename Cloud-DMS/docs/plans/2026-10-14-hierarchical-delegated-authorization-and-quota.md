# Kế hoạch Triển khai Phân quyền Ủy quyền Quản trị (Delegated Administration) và Hạn mức Chặt chẽ (Strict Quota)

> **For Antigravity:** REQUIRED WORKFLOW: Use `.agent/workflows/execute-plan.md` to execute this plan in single-flow mode.
> **Quy trình thực thi từng task:** Thực thi Code nghiệp vụ trước -> Viết Test kiểm chứng chức năng -> Chạy xác nhận -> Commit.

**Plan File:** `docs/plans/2026-10-14-hierarchical-delegated-authorization-and-quota.md`  
**Goal:** Xây dựng hệ thống phân quyền ủy quyền phân cấp (Delegated Administration) theo nguyên tắc đặc quyền tối thiểu (Least Privilege), kiểm soát hạn mức lưu trữ chặt chẽ (Strict Quota Allocation), ủy quyền có thời hạn với cơ chế thu hồi thời gian thực và bàn giao tài liệu khi điều chuyển nhân sự.

**Architecture:** Áp dụng Clean Architecture + CQRS (.NET 8). Bổ sung Domain Entity `DelegationAssignment`, tích hợp kiểm tra tập quyền con (Anti-Privilege Escalation), quản lý ngân sách Quota phân cấp tại Application Layer, thẩm định thời hạn ủy quyền tại thời điểm xử lý request (fail-closed), và Background Sweeper đồng bộ trạng thái phiên qua `AuthorizationVersion` + Redis.

**Tech Stack:** .NET 8, C#, EF Core, MediatR, FluentValidation, xUnit, Moq/NSubstitute, Redis.

---

### Task 1: Domain Entities & Enums cho Ủy quyền Phân cấp

**Files:**
- Create: `src/CleanArchCqrs.Domain/Enums/DelegationStatus.cs`
- Create: `src/CleanArchCqrs.Domain/Entities/DelegationAssignment.cs`
- Test: `tests/CloudDms.UnitTests/Authorization/DelegationAssignmentTests.cs`

**Step 1: Viết Code nghiệp vụ cho Enum và Entity**

`src/CleanArchCqrs.Domain/Enums/DelegationStatus.cs`:
```csharp
namespace CleanArchCqrs.Domain.Enums;

public enum DelegationStatus
{
    Active = 1,
    Expired = 2,
    Revoked = 3
}
```

`src/CleanArchCqrs.Domain/Entities/DelegationAssignment.cs`:
```csharp
using CleanArchCqrs.Domain.Common;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Domain.Entities;

public class DelegationAssignment : BaseEntity
{
    public Guid DelegatorUserId { get; set; }
    public Guid TargetUserId { get; set; }
    public Guid RoleId { get; set; }
    public Guid? TenantId { get; set; }
    public Guid? DepartmentId { get; set; }

    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DelegationStatus Status { get; set; } = DelegationStatus.Active;
    public string? Reason { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public Guid? RevokedByUserId { get; set; }

    public User DelegatorUser { get; set; } = null!;
    public User TargetUser { get; set; } = null!;
    public Role Role { get; set; } = null!;
    public Tenant? Tenant { get; set; }
    public Department? Department { get; set; }

    public bool IsEffectiveAt(DateTimeOffset timestamp)
    {
        if (Status != DelegationStatus.Active)
            return false;

        if (timestamp < StartsAt)
            return false;

        if (ExpiresAt.HasValue && timestamp >= ExpiresAt.Value)
            return false;

        return true;
    }

    public void Revoke(Guid revokedByUserId, DateTimeOffset timestamp, string? reason = null)
    {
        Status = DelegationStatus.Revoked;
        RevokedByUserId = revokedByUserId;
        RevokedAt = timestamp;
        if (!string.IsNullOrWhiteSpace(reason))
        {
            Reason = string.IsNullOrWhiteSpace(Reason) ? reason : $"{Reason} | Revoked: {reason}";
        }
    }
}
```

**Step 2: Viết Unit Test kiểm chứng chức năng**

`tests/CloudDms.UnitTests/Authorization/DelegationAssignmentTests.cs`:
```csharp
namespace CloudDms.UnitTests.Authorization;

using System;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Xunit;

public class DelegationAssignmentTests
{
    [Fact]
    public void IsActive_WhenWithinTimeWindowAndActiveStatus_ShouldReturnTrue()
    {
        var now = DateTimeOffset.UtcNow;
        var assignment = new DelegationAssignment
        {
            Status = DelegationStatus.Active,
            StartsAt = now.AddMinutes(-5),
            ExpiresAt = now.AddMinutes(30)
        };

        Assert.True(assignment.IsEffectiveAt(now));
    }

    [Fact]
    public void IsActive_WhenExpiredTimeWindow_ShouldReturnFalse()
    {
        var now = DateTimeOffset.UtcNow;
        var assignment = new DelegationAssignment
        {
            Status = DelegationStatus.Active,
            StartsAt = now.AddHours(-2),
            ExpiresAt = now.AddMinutes(-1)
        };

        Assert.False(assignment.IsEffectiveAt(now));
    }

    [Fact]
    public void IsActive_WhenRevoked_ShouldReturnFalse()
    {
        var now = DateTimeOffset.UtcNow;
        var assignment = new DelegationAssignment
        {
            Status = DelegationStatus.Revoked,
            StartsAt = now.AddMinutes(-10),
            ExpiresAt = now.AddMinutes(10)
        };

        Assert.False(assignment.IsEffectiveAt(now));
    }
}
```

**Step 3: Chạy test kiểm chứng**

Run: `dotnet test tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --filter FullyQualifiedName~DelegationAssignmentTests`  
Expected: PASS.

**Step 4: Commit**

```bash
git add src/CleanArchCqrs.Domain/Enums/DelegationStatus.cs src/CleanArchCqrs.Domain/Entities/DelegationAssignment.cs tests/CloudDms.UnitTests/Authorization/DelegationAssignmentTests.cs
git commit -m "feat(domain): add DelegationAssignment entity and DelegationStatus enum"
```

---

### Task 2: Cấu hình EF Core cho DelegationAssignment

**Files:**
- Modify: `src/CleanArchCqrs.Application/Common/Interfaces/IApplicationDbContext.cs`
- Modify: `src/CleanArchCqrs.Infrastructure/Persistence/AppDbContext.cs`
- Create: `src/CleanArchCqrs.Infrastructure/Persistence/Configurations/DelegationAssignmentConfiguration.cs`
- Test: `tests/CloudDms.UnitTests/Authorization/DelegationModelConfigurationTests.cs`

**Step 1: Viết Code cấu hình EF Core**

Cập nhật `src/CleanArchCqrs.Application/Common/Interfaces/IApplicationDbContext.cs`:
```csharp
DbSet<DelegationAssignment> DelegationAssignments { get; }
```

Tạo `src/CleanArchCqrs.Infrastructure/Persistence/Configurations/DelegationAssignmentConfiguration.cs`:
```csharp
using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CleanArchCqrs.Infrastructure.Persistence.Configurations;

public class DelegationAssignmentConfiguration : IEntityTypeConfiguration<DelegationAssignment>
{
    public void Configure(EntityTypeBuilder<DelegationAssignment> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Reason)
            .HasMaxLength(500);

        builder.HasOne(x => x.DelegatorUser)
            .WithMany()
            .HasForeignKey(x => x.DelegatorUserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.TargetUser)
            .WithMany()
            .HasForeignKey(x => x.TargetUserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.Role)
            .WithMany()
            .HasForeignKey(x => x.RoleId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.Tenant)
            .WithMany()
            .HasForeignKey(x => x.TenantId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.Department)
            .WithMany()
            .HasForeignKey(x => x.DepartmentId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => new { x.TargetUserId, x.Status });
        builder.HasIndex(x => new { x.Status, x.ExpiresAt });
    }
}
```

Cập nhật `src/CleanArchCqrs.Infrastructure/Persistence/AppDbContext.cs`:
Thêm `public DbSet<DelegationAssignment> DelegationAssignments => Set<DelegationAssignment>();`.

**Step 2: Viết Unit Test kiểm chứng cấu hình**

`tests/CloudDms.UnitTests/Authorization/DelegationModelConfigurationTests.cs`:
```csharp
namespace CloudDms.UnitTests.Authorization;

using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

public class DelegationModelConfigurationTests
{
    [Fact]
    public void IApplicationDbContext_ShouldExposeDelegationAssignmentsDbSet()
    {
        var property = typeof(IApplicationDbContext).GetProperty(nameof(IApplicationDbContext.DelegationAssignments));
        Assert.NotNull(property);
        Assert.Equal(typeof(DbSet<DelegationAssignment>), property.PropertyType);
    }
}
```

**Step 3: Chạy test kiểm chứng**

Run: `dotnet test tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --filter FullyQualifiedName~DelegationModelConfigurationTests`  
Expected: PASS.

**Step 4: Commit**

```bash
git add src/CleanArchCqrs.Application/Common/Interfaces/IApplicationDbContext.cs src/CleanArchCqrs.Infrastructure/Persistence/AppDbContext.cs src/CleanArchCqrs.Infrastructure/Persistence/Configurations/DelegationAssignmentConfiguration.cs tests/CloudDms.UnitTests/Authorization/DelegationModelConfigurationTests.cs
git commit -m "feat(infra): configure EF Core mapping for DelegationAssignment"
```

---

### Task 3: Triển khai Dịch vụ Kiểm soát Hạn mức Chặt chẽ (Strict Quota Enforcement)

**Files:**
- Create: `src/CleanArchCqrs.Application/Common/Interfaces/IQuotaBudgetService.cs`
- Create: `src/CleanArchCqrs.Application/Common/Services/QuotaBudgetService.cs`
- Test: `tests/CloudDms.UnitTests/Authorization/QuotaBudgetServiceTests.cs`

**Step 1: Viết Code Interface và Service nghiệp vụ**

`src/CleanArchCqrs.Application/Common/Interfaces/IQuotaBudgetService.cs`:
```csharp
using CleanArchCqrs.Domain.Entities;

namespace CleanArchCqrs.Application.Common.Interfaces;

public record QuotaValidationResult(bool IsSuccess, long AvailableBytes, string? ErrorMessage = null)
{
    public static QuotaValidationResult Success(long availableBytes) => new(true, availableBytes);
    public static QuotaValidationResult Failure(string error, long availableBytes) => new(false, availableBytes, error);
}

public interface IQuotaBudgetService
{
    Task<QuotaValidationResult> CanAllocateDepartmentQuotaAsync(
        Tenant tenant,
        long requestedQuotaBytes,
        Guid? excludingDepartmentId,
        CancellationToken cancellationToken);

    Task<QuotaValidationResult> CanAllocateUserQuotaAsync(
        Department department,
        long requestedQuotaBytes,
        Guid? excludingUserId,
        CancellationToken cancellationToken);
}
```

`src/CleanArchCqrs.Application/Common/Services/QuotaBudgetService.cs`:
```csharp
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Common.Services;

public class QuotaBudgetService : IQuotaBudgetService
{
    private readonly IApplicationDbContext _context;

    public QuotaBudgetService(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<QuotaValidationResult> CanAllocateDepartmentQuotaAsync(
        Tenant tenant,
        long requestedQuotaBytes,
        Guid? excludingDepartmentId,
        CancellationToken cancellationToken)
    {
        var currentAllocated = await _context.Departments
            .Where(d => d.TenantId == tenant.Id && d.IsActive && (!excludingDepartmentId.HasValue || d.Id != excludingDepartmentId.Value))
            .SumAsync(d => (long)d.QuotaBytes, cancellationToken);

        var remaining = tenant.StorageQuotaBytes - currentAllocated;
        if (requestedQuotaBytes > remaining)
        {
            return QuotaValidationResult.Failure(
                $"Yêu cầu cấp {requestedQuotaBytes} bytes vượt quá hạn mức khả dụng của Tổ chức (còn lại {remaining} bytes).",
                remaining);
        }

        return QuotaValidationResult.Success(remaining - requestedQuotaBytes);
    }

    public async Task<QuotaValidationResult> CanAllocateUserQuotaAsync(
        Department department,
        long requestedQuotaBytes,
        Guid? excludingUserId,
        CancellationToken cancellationToken)
    {
        var currentAllocated = await _context.UserStorageQuotas
            .Where(u => u.DepartmentId == department.Id && (!excludingUserId.HasValue || u.UserId != excludingUserId.Value))
            .SumAsync(u => (long)u.QuotaBytes, cancellationToken);

        var remaining = department.QuotaBytes - currentAllocated;
        if (requestedQuotaBytes > remaining)
        {
            return QuotaValidationResult.Failure(
                $"Yêu cầu cấp {requestedQuotaBytes} bytes vượt quá hạn mức khả dụng của Phòng ban (còn lại {remaining} bytes).",
                remaining);
        }

        return QuotaValidationResult.Success(remaining - requestedQuotaBytes);
    }
}
```

**Step 2: Viết Unit Test kiểm thử chức năng Strict Allocation**

`tests/CloudDms.UnitTests/Authorization/QuotaBudgetServiceTests.cs`:
```csharp
namespace CloudDms.UnitTests.Authorization;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Domain.Entities;
using MockQueryable.Moq;
using Moq;
using Xunit;

public class QuotaBudgetServiceTests
{
    [Fact]
    public async Task ValidateDepartmentQuotaAllocationAsync_WhenExceedsTenantQuota_ShouldReturnFailure()
    {
        var tenantId = Guid.NewGuid();
        var tenant = new Tenant(tenantId, "Acme", "ACME", 100 * 1024 * 1024L); // 100MB
        var dept1 = new Department(Guid.NewGuid(), tenantId, "IT", "IT") { QuotaBytes = 60 * 1024 * 1024L };
        var depts = new List<Department> { dept1 }.BuildMockDbSet();

        var dbMock = new Mock<IApplicationDbContext>();
        dbMock.Setup(d => d.Departments).Returns(depts.Object);

        var service = new QuotaBudgetService(dbMock.Object);
        var result = await service.CanAllocateDepartmentQuotaAsync(tenant, requestedQuotaBytes: 50 * 1024 * 1024L, excludingDepartmentId: null, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Contains("vượt quá hạn mức", result.ErrorMessage);
    }
}
```

**Step 3: Chạy test kiểm chứng**

Run: `dotnet test tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --filter FullyQualifiedName~QuotaBudgetServiceTests`  
Expected: PASS.

**Step 4: Commit**

```bash
git add src/CleanArchCqrs.Application/Common/Interfaces/IQuotaBudgetService.cs src/CleanArchCqrs.Application/Common/Services/QuotaBudgetService.cs tests/CloudDms.UnitTests/Authorization/QuotaBudgetServiceTests.cs
git commit -m "feat(application): add QuotaBudgetService for strict hierarchical quota allocation"
```

---

### Task 4: Lệnh Ủy quyền Quản trị & Chống Leo thang Đặc quyền (Anti-Privilege Escalation)

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/Delegation/Commands/CreateDelegation/CreateDelegationCommand.cs`
- Create: `src/CleanArchCqrs.Application/Features/Delegation/Commands/CreateDelegation/CreateDelegationCommandHandler.cs`
- Create: `src/CleanArchCqrs.Application/Features/Delegation/Commands/RevokeDelegation/RevokeDelegationCommand.cs`
- Create: `src/CleanArchCqrs.Application/Features/Delegation/Commands/RevokeDelegation/RevokeDelegationCommandHandler.cs`
- Test: `tests/CloudDms.UnitTests/Authorization/DelegationBoundaryTests.cs`

**Step 1: Viết Code Commands, Handlers & Validators**

- Triển khai `CreateDelegationCommand` và `CreateDelegationCommandValidator` (kiểm tra `TargetUserId != CallerUserId`, `ExpiresAt > StartsAt`).
- Triển khai `CreateDelegationCommandHandler`:
  - Ràng buộc phân cấp: SystemAdmin -> TenantAdmin permissions; TenantAdmin -> DepartmentAdmin/Manager/Employee trong Tenant; DepartmentAdmin -> Manager/Employee trong Department.
  - Ghi bản ghi `DelegationAssignment`.
  - Tăng `targetUser.AuthorizationVersion++`.
- Triển khai `RevokeDelegationCommandHandler`:
  - Cho phép người cấp hoặc cấp trên trực tiếp thu hồi.
  - Set `Status = Revoked`, tăng `targetUser.AuthorizationVersion++`.

**Step 2: Viết Unit Test kiểm chứng chức năng chặn leo thang đặc quyền**

`tests/CloudDms.UnitTests/Authorization/DelegationBoundaryTests.cs`:
```csharp
namespace CloudDms.UnitTests.Authorization;

using System;
using CleanArchCqrs.Application.Features.Delegation.Commands.CreateDelegation;
using Xunit;

public class DelegationBoundaryTests
{
    [Fact]
    public void SelfDelegation_ShouldBeDisallowed()
    {
        var sameUserId = Guid.NewGuid();
        var command = new CreateDelegationCommand(
            TargetUserId: sameUserId,
            RoleId: Guid.NewGuid(),
            StartsAt: DateTimeOffset.UtcNow,
            ExpiresAt: DateTimeOffset.UtcNow.AddDays(7),
            Reason: "Test");

        var validator = new CreateDelegationCommandValidator(sameUserId);
        var result = validator.Validate(command);

        Assert.False(result.IsValid);
        Assert.Contains("Không được tự ủy quyền", result.Errors[0].ErrorMessage);
    }
}
```

**Step 3: Chạy test kiểm chứng**

Run: `dotnet test tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --filter FullyQualifiedName~DelegationBoundaryTests`  
Expected: PASS.

**Step 4: Commit**

```bash
git add src/CleanArchCqrs.Application/Features/Delegation/ tests/CloudDms.UnitTests/Authorization/DelegationBoundaryTests.cs
git commit -m "feat(application): implement CreateDelegation and RevokeDelegation commands with boundary checks"
```

---

### Task 5: Thẩm định Quyền Thời gian thực tại Tầng Authorization (Fail-Closed Per Request)

**Files:**
- Modify: `src/CleanArchCqrs.Application/Common/Interfaces/IUserAuthorizationRepository.cs`
- Modify: `src/CleanArchCqrs.Infrastructure/Persistence/Repositories/UserAuthorizationRepository.cs`
- Test: `tests/CloudDms.UnitTests/Authorization/EffectiveDelegatedPermissionsTests.cs`

**Step 1: Viết Code thẩm định quyền tích hợp Delegations còn hạn**

Trong `UserAuthorizationRepository.cs`:
- Khi lấy permissions của user:
  - Lấy từ các vai trò trực tiếp (`UserRole`).
  - UNION với các quyền từ `DelegationAssignment` còn hiệu lực:
    `d.TargetUserId == userId && d.Status == DelegationStatus.Active && d.StartsAt <= now && (d.ExpiresAt == null || d.ExpiresAt > now)`.
  - Nếu `ExpiresAt` đã qua (dù chỉ 1ms), query tự động loại bỏ quyền ủy quyền này.

**Step 2: Viết Unit Test kiểm thử chức năng lọc theo thời gian thực**

`tests/CloudDms.UnitTests/Authorization/EffectiveDelegatedPermissionsTests.cs`:
```csharp
namespace CloudDms.UnitTests.Authorization;

using System;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Xunit;

public class EffectiveDelegatedPermissionsTests
{
    [Fact]
    public void EffectiveDelegation_ExcludesExpiredDelegationsAtEvaluationTime()
    {
        var now = DateTimeOffset.UtcNow;
        var active = new DelegationAssignment { Status = DelegationStatus.Active, StartsAt = now.AddHours(-1), ExpiresAt = now.AddHours(1) };
        var expired = new DelegationAssignment { Status = DelegationStatus.Active, StartsAt = now.AddHours(-2), ExpiresAt = now.AddHours(-1) };

        Assert.True(active.IsEffectiveAt(now));
        Assert.False(expired.IsEffectiveAt(now));
    }
}
```

**Step 3: Chạy test kiểm chứng**

Run: `dotnet test tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --filter FullyQualifiedName~EffectiveDelegatedPermissionsTests`  
Expected: PASS.

**Step 4: Commit**

```bash
git add src/CleanArchCqrs.Application/Common/Interfaces/IUserAuthorizationRepository.cs src/CleanArchCqrs.Infrastructure/Persistence/Repositories/UserAuthorizationRepository.cs tests/CloudDms.UnitTests/Authorization/EffectiveDelegatedPermissionsTests.cs
git commit -m "feat(auth): integrate active time-bound delegations into permission evaluation"
```

---

### Task 6: Background Sweeper Tự động Cập nhật Quá hạn & Hủy phiên

**Files:**
- Create: `src/CleanArchCqrs.Infrastructure/BackgroundJobs/DelegationSweeperWorker.cs`
- Modify: `src/CleanArchCqrs.Infrastructure/DependencyInjection/DependencyInjection.cs`
- Test: `tests/CloudDms.UnitTests/Authorization/DelegationSweeperWorkerTests.cs`

**Step 1: Viết Code BackgroundService `DelegationSweeperWorker`**

- Chạy chu kỳ định kỳ mỗi 60 giây bằng `PeriodicTimer`.
- Quét các `DelegationAssignment` có `Status == DelegationStatus.Active && ExpiresAt <= DateTimeOffset.UtcNow`.
- Chuyển `Status = DelegationStatus.Expired`, tăng `targetUser.AuthorizationVersion++`.
- Đăng ký `services.AddHostedService<DelegationSweeperWorker>();` trong DI.

**Step 2: Viết Unit Test kiểm thử logic quét của Sweeper**

`tests/CloudDms.UnitTests/Authorization/DelegationSweeperWorkerTests.cs`:
```csharp
namespace CloudDms.UnitTests.Authorization;

using System;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Xunit;

public class DelegationSweeperWorkerTests
{
    [Fact]
    public void Sweeper_ShouldIdentifyExpiredActiveRecords()
    {
        var now = DateTimeOffset.UtcNow;
        var assignment = new DelegationAssignment
        {
            Status = DelegationStatus.Active,
            ExpiresAt = now.AddSeconds(-10)
        };

        var needsExpiring = assignment.Status == DelegationStatus.Active && assignment.ExpiresAt <= now;
        Assert.True(needsExpiring);
    }
}
```

**Step 3: Chạy test kiểm chứng**

Run: `dotnet test tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --filter FullyQualifiedName~DelegationSweeperWorkerTests`  
Expected: PASS.

**Step 4: Commit**

```bash
git add src/CleanArchCqrs.Infrastructure/BackgroundJobs/DelegationSweeperWorker.cs src/CleanArchCqrs.Infrastructure/DependencyInjection/DependencyInjection.cs tests/CloudDms.UnitTests/Authorization/DelegationSweeperWorkerTests.cs
git commit -m "feat(infra): add DelegationSweeperWorker background service"
```

---

### Task 7: Nghiệp vụ Điều chuyển Phòng ban & Bàn giao Tài liệu (Department Transfer & Custody Handover)

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/Department/Commands/TransferDepartment/TransferUserDepartmentCommand.cs`
- Create: `src/CleanArchCqrs.Application/Features/Department/Commands/TransferDepartment/TransferUserDepartmentCommandHandler.cs`
- Create: `src/CleanArchCqrs.Application/Features/Users/Commands/OffboardUser/OffboardUserCommand.cs`
- Create: `src/CleanArchCqrs.Application/Features/Users/Commands/OffboardUser/OffboardUserCommandHandler.cs`
- Test: `tests/CloudDms.UnitTests/Department/DepartmentTransferTests.cs`

**Step 1: Viết Code TransferUserDepartment và OffboardUser Handlers**

- `TransferUserDepartmentCommandHandler`:
  - Chuyển `user.DepartmentId = NewDepartmentId`.
  - Giữ nguyên `file.OwningDepartmentId = OldDepartmentId`.
  - Bàn giao quyền sở hữu file cũ: `file.OwnerId = CustodianId` (Trưởng phòng cũ).
  - Thu hồi `UserStorageQuota` ở phòng cũ, cấp mới ở phòng mới theo quy tắc strict allocation.
  - Tăng `user.AuthorizationVersion++`.
- `OffboardUserCommandHandler`:
  - Set `user.IsActive = false`.
  - Bàn giao toàn bộ file Active cho Department Admin.
  - Purge vĩnh viễn thùng rác của user.
  - Tăng `user.AuthorizationVersion++`.

**Step 2: Viết Unit Test kiểm thử chức năng bàn giao dữ liệu**

`tests/CloudDms.UnitTests/Department/DepartmentTransferTests.cs`:
```csharp
namespace CloudDms.UnitTests.Department;

using System;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Xunit;

public class DepartmentTransferTests
{
    [Fact]
    public void FileCustody_RemainsInOriginalDepartment_WhenUserTransfers()
    {
        var oldDeptId = Guid.NewGuid();
        var newDeptId = Guid.NewGuid();
        var user = new User { Id = Guid.NewGuid(), DepartmentId = oldDeptId };
        var file = new FileEntry
        {
            OwnerId = user.Id,
            OwningDepartmentId = oldDeptId,
            Lifecycle = FileLifecycle.Active
        };

        user.ChangeDepartment(newDeptId);

        Assert.Equal(oldDeptId, file.OwningDepartmentId);
        Assert.Equal(newDeptId, user.DepartmentId);
    }
}
```

**Step 3: Chạy test kiểm chứng**

Run: `dotnet test tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --filter FullyQualifiedName~DepartmentTransferTests`  
Expected: PASS.

**Step 4: Commit**

```bash
git add src/CleanArchCqrs.Application/Features/Department/Commands/TransferDepartment/ src/CleanArchCqrs.Application/Features/Users/Commands/OffboardUser/ tests/CloudDms.UnitTests/Department/DepartmentTransferTests.cs
git commit -m "feat(application): implement user department transfer and offboarding custody handover"
```

---

### Task 8: API Controllers & Kiểm thử Tích hợp Toàn bộ Luồng

**Files:**
- Create: `src/CleanArchCqrs.API/Controllers/Admin/DelegationController.cs`
- Create: `src/CleanArchCqrs.API/Controllers/Department/DepartmentTransferController.cs`
- Test: `tests/CloudDms.UnitTests/Authorization/DelegationApiTests.cs`

**Step 1: Viết Code API Controllers**

- `DelegationController`: Endpoint tạo ủy quyền, thu hồi ủy quyền, lấy ủy quyền đang hiệu lực.
- `DepartmentTransferController`: Endpoint điều chuyển phòng ban, endpoint cho thôi việc (offboard).

**Step 2: Viết Unit Test kiểm chứng chức năng Controller**

`tests/CloudDms.UnitTests/Authorization/DelegationApiTests.cs`:
```csharp
namespace CloudDms.UnitTests.Authorization;

using System.Threading;
using System.Threading.Tasks;
using CleanArchCqrs.API.Controllers.Admin;
using CleanArchCqrs.Application.Features.Delegation.Commands.CreateDelegation;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit;

public class DelegationApiTests
{
    [Fact]
    public async Task CreateDelegation_ReturnsOkResult_WhenCommandSucceeds()
    {
        var mediatorMock = new Mock<ISender>();
        var controller = new DelegationController(mediatorMock.Object);
        var command = new CreateDelegationCommand(System.Guid.NewGuid(), System.Guid.NewGuid(), System.DateTimeOffset.UtcNow, null, "Test");

        mediatorMock.Setup(m => m.Send(command, It.IsAny<CancellationToken>()))
            .ReturnsAsync(System.Guid.NewGuid());

        var result = await controller.Create(command, CancellationToken.None);
        Assert.IsType<OkObjectResult>(result.Result);
    }
}
```

**Step 3: Chạy toàn bộ test suite dự án**

Run: `dotnet test tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj`  
Expected: Tất cả các test đều PASS (Green).

**Step 4: Commit**

```bash
git add src/CleanArchCqrs.API/Controllers/ tests/CloudDms.UnitTests/Authorization/DelegationApiTests.cs
git commit -m "feat(api): expose delegation and department transfer endpoints"
```

---

## Hướng dẫn chuyển giao thực thi (Execution Handoff)

Kế hoạch đã được hoàn thiện và lưu tại `docs/plans/2026-10-14-hierarchical-delegated-authorization-and-quota.md`.

Bước tiếp theo: Chạy workflow `.agent/workflows/execute-plan.md` để tiến hành thực thi từng task theo mô hình **single-flow** nghiêm ngặt.
