using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.AuditLogs.Queries.GetAuditLogs;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentAuditLogs;
using CleanArchCqrs.Application.Features.SystemAdmin.Queries.GetSystemAuditLogs;
using CleanArchCqrs.Application.Features.TenantAdmin.Queries.GetTenantAuditLogs;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace CleanArchCqrs.Tests.Security;

/// <summary>
/// Kiểm thử bảo mật phân quyền & chống IDOR/BOLA cho các Audit Logs Queries:
/// 1. GetDepartmentAuditLogsQuery: Cấm đọc log của phòng ban khác bằng cách tự truyền DepartmentId trong request/route.
/// 2. GetTenantAuditLogsQuery: Cấm đọc log của tenant khác bằng cách tự truyền TenantId trong request/route.
/// 3. GetSystemAuditLogsQuery: Chỉ SystemAdmin được truy cập; tự động loại trừ các thao tác file cá nhân vụn vặt nhưng giữ cảnh báo an ninh.
/// </summary>
public class AuditLogsIdorTests
{
    // =========================================================================================
    // 1. KIỂM THỬ CHO GetDepartmentAuditLogsQueryHandler (Department Scope & IDOR)
    // =========================================================================================

    [Fact]
    public async Task GetDepartmentAuditLogs_ManagerRequestsAnotherDepartmentId_DoesNotReturnThatDepartmentLogs()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();

        var tenant = new Tenant(Guid.NewGuid(), "Acme Corp", "ACME", 100L * 1024 * 1024 * 1024);
        context.Tenants.Add(tenant);

        var ownDept = new Department { Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "Phòng X", Code = "X", QuotaBytes = 1, IsActive = true };
        var otherDept = new Department { Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "Phòng Y", Code = "Y", QuotaBytes = 1, IsActive = true };
        context.Departments.AddRange(ownDept, otherDept);

        var managerUser = new User
        {
            Id = Guid.NewGuid(), Email = "manager@acme.com", FirstName = "M", LastName = "Gr",
            TenantId = tenant.Id, DepartmentId = ownDept.Id, IsActive = true
        };
        var otherDeptUser = new User
        {
            Id = Guid.NewGuid(), Email = "secret@acme.com", FirstName = "S", LastName = "Cr",
            TenantId = tenant.Id, DepartmentId = otherDept.Id, IsActive = true
        };
        context.Users.AddRange(managerUser, otherDeptUser);
        await context.SaveChangesAsync();

        // Audit log thuộc về nhân viên của Phòng Y (bí mật, Manager không thuộc phòng này)
        context.AuditLogs.Add(new AuditLog
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = otherDept.Id,
            UserId = otherDeptUser.Id,
            Action = "Login",
            EntityName = "User",
            EntityId = otherDeptUser.Id,
            Details = "Phòng Y bí mật",
            CreatedAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync();

        var currentUserServiceMock = new Mock<ICurrentUserService>();
        currentUserServiceMock.SetupGet(s => s.Role).Returns("Manager");
        currentUserServiceMock.SetupGet(s => s.TenantId).Returns(tenant.Id);
        currentUserServiceMock.SetupGet(s => s.DepartmentId).Returns(ownDept.Id);

        var handler = new GetDepartmentAuditLogsQueryHandler(context, currentUserServiceMock.Object);

        // Act: Manager của Phòng X cố tình truyền DepartmentId của Phòng Y
        var query = new GetDepartmentAuditLogsQuery { DepartmentId = otherDept.Id };
        var result = await handler.Handle(query, CancellationToken.None);

        // Assert: Không được lộ log của Phòng Y — handler từ chối rõ ràng thay vì im lặng trả rỗng
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Bạn không có quyền truy cập nhật ký hoạt động của phòng ban khác.");
    }

    [Fact]
    public async Task GetDepartmentAuditLogs_DepartmentAdminOwnDepartment_ReturnsLogsSuccessfully()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();

        var tenant = new Tenant(Guid.NewGuid(), "Acme Corp", "ACME", 100L * 1024 * 1024 * 1024);
        context.Tenants.Add(tenant);

        var dept = new Department { Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "Phòng Kế Toán", Code = "KT", QuotaBytes = 1, IsActive = true };
        context.Departments.Add(dept);

        var adminUser = new User
        {
            Id = Guid.NewGuid(), Email = "lead@acme.com", FirstName = "Lead", LastName = "KT",
            TenantId = tenant.Id, DepartmentId = dept.Id, IsActive = true
        };
        context.Users.Add(adminUser);
        await context.SaveChangesAsync();

        context.AuditLogs.Add(new AuditLog
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            UserId = adminUser.Id,
            Action = "AllocateUserQuota",
            EntityName = "UserStorageQuota",
            Details = "Cấp 10GB cho nhân viên",
            CreatedAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync();

        var currentUserServiceMock = new Mock<ICurrentUserService>();
        currentUserServiceMock.SetupGet(s => s.Role).Returns("DepartmentAdmin");
        currentUserServiceMock.SetupGet(s => s.TenantId).Returns(tenant.Id);
        currentUserServiceMock.SetupGet(s => s.DepartmentId).Returns(dept.Id);

        var handler = new GetDepartmentAuditLogsQueryHandler(context, currentUserServiceMock.Object);

        // Act
        var query = new GetDepartmentAuditLogsQuery { DepartmentId = dept.Id };
        var result = await handler.Handle(query, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value!.Items.Should().HaveCount(1);
        result.Value.Items[0].Action.Should().Be("AllocateUserQuota");
        result.Value.Items[0].Actor.Should().Be("Lead KT");
    }

    // =========================================================================================
    // 2. KIỂM THỬ CHO GetTenantAuditLogsQueryHandler (Tenant Scope & IDOR)
    // =========================================================================================

    [Fact]
    public async Task GetTenantAuditLogs_TenantAdminRequestsAnotherTenantId_ReturnsForbiddenFailure()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();

        var tenantA = new Tenant(Guid.NewGuid(), "Tenant A", "TA", 100L * 1024 * 1024 * 1024);
        var tenantB = new Tenant(Guid.NewGuid(), "Tenant B", "TB", 100L * 1024 * 1024 * 1024);
        context.Tenants.AddRange(tenantA, tenantB);
        await context.SaveChangesAsync();

        var currentUserServiceMock = new Mock<ICurrentUserService>();
        currentUserServiceMock.SetupGet(s => s.Role).Returns("TenantAdmin");
        currentUserServiceMock.SetupGet(s => s.TenantId).Returns(tenantA.Id);

        var handler = new GetTenantAuditLogsQueryHandler(context, currentUserServiceMock.Object);

        // Act: TenantAdmin của Tenant A cố tình truyền TenantId của Tenant B
        var query = new GetTenantAuditLogsQuery { TenantId = tenantB.Id };
        var result = await handler.Handle(query, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Bạn không có quyền truy cập nhật ký của tổ chức khác.");
    }

    [Fact]
    public async Task GetTenantAuditLogs_ExcludeFileUploads_FiltersOutUploadActions()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();

        var tenant = new Tenant(Guid.NewGuid(), "Acme Corp", "ACME", 100L * 1024 * 1024 * 1024);
        context.Tenants.Add(tenant);

        var dept = new Department { Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "Phòng IT", Code = "IT", QuotaBytes = 1, IsActive = true };
        context.Departments.Add(dept);

        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = "admin@acme.com",
            FirstName = "Admin",
            LastName = "Tenant",
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            IsActive = true
        };
        context.Users.Add(user);
        await context.SaveChangesAsync();

        // 3 log entries: 1 Upload, 1 Deactivate, 1 AllocateQuota
        context.AuditLogs.AddRange(
            new AuditLog
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.Id,
                DepartmentId = dept.Id,
                UserId = user.Id,
                Action = "Upload",
                EntityName = "FileEntry",
                Details = "Tải lên 'bug.txt' (367 B)",
                CreatedAt = DateTime.UtcNow.AddMinutes(-5)
            },
            new AuditLog
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.Id,
                DepartmentId = dept.Id,
                UserId = user.Id,
                Action = "DeactivateDepartmentEmployee",
                EntityName = "User",
                Details = "Vô hiệu hóa Trưởng phòng",
                CreatedAt = DateTime.UtcNow.AddMinutes(-10)
            },
            new AuditLog
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.Id,
                DepartmentId = dept.Id,
                UserId = user.Id,
                Action = "AllocateUserQuota",
                EntityName = "UserStorageQuota",
                Details = "Phân bổ Quota 10GB cho nhân viên",
                CreatedAt = DateTime.UtcNow.AddMinutes(-15)
            }
        );
        await context.SaveChangesAsync();

        var currentUserServiceMock = new Mock<ICurrentUserService>();
        currentUserServiceMock.SetupGet(s => s.Role).Returns("TenantAdmin");
        currentUserServiceMock.SetupGet(s => s.TenantId).Returns(tenant.Id);

        var handler = new GetTenantAuditLogsQueryHandler(context, currentUserServiceMock.Object);

        // Act 1: Truy vấn có ExcludeFileUploads = true
        var queryExcluded = new GetTenantAuditLogsQuery { TenantId = tenant.Id, ExcludeFileUploads = true, PageSize = 10 };
        var resultExcluded = await handler.Handle(queryExcluded, CancellationToken.None);

        // Assert 1: Không có sự kiện "Upload", chỉ có 2 sự kiện quản trị
        resultExcluded.IsSuccess.Should().BeTrue();
        resultExcluded.Value!.Items.Should().HaveCount(2);
        resultExcluded.Value.Items.Should().NotContain(x => x.Action == "Upload");
        resultExcluded.Value.Items.Select(x => x.Action).Should().Contain(new[] { "DeactivateDepartmentEmployee", "AllocateUserQuota" });

        // Act 2: Truy vấn có ExcludeFileUploads = false
        var queryAll = new GetTenantAuditLogsQuery { TenantId = tenant.Id, ExcludeFileUploads = false, PageSize = 10 };
        var resultAll = await handler.Handle(queryAll, CancellationToken.None);

        // Assert 2: Có đầy đủ 3 sự kiện
        resultAll.IsSuccess.Should().BeTrue();
        resultAll.Value!.Items.Should().HaveCount(3);
        resultAll.Value.Items.Should().Contain(x => x.Action == "Upload");
    }

    // =========================================================================================
    // 3. KIỂM THỬ CHO GetSystemAuditLogsQueryHandler (System Scope & Noise Reduction)
    // =========================================================================================

    [Fact]
    public async Task GetSystemAuditLogs_NonSystemAdmin_ReturnsForbiddenFailure()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();

        var currentUserServiceMock = new Mock<ICurrentUserService>();
        currentUserServiceMock.SetupGet(s => s.Role).Returns("TenantAdmin");

        var handler = new GetSystemAuditLogsQueryHandler(context, currentUserServiceMock.Object);

        // Act
        var query = new GetSystemAuditLogsQuery();
        var result = await handler.Handle(query, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Chỉ Quản trị viên hệ thống (SystemAdmin) mới có quyền truy cập nhật ký kiểm toán hệ thống.");
    }

    [Fact]
    public async Task GetSystemAuditLogs_SystemAdmin_ExcludesRoutineUploadsAndDepartmentAdminLogs_KeepsSecurityAndSystemActions()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();

        var tenant = new Tenant(Guid.NewGuid(), "Acme Corp", "ACME", 100L * 1024 * 1024 * 1024);
        context.Tenants.Add(tenant);

        // SystemAdmin user (TenantId == null)
        var sysAdmin = new User
        {
            Id = Guid.NewGuid(), Email = "sysadmin@cloud.com", FirstName = "System", LastName = "Admin",
            TenantId = null, IsActive = true
        };

        // TenantAdmin user (TenantId != null)
        var tenantAdmin = new User
        {
            Id = Guid.NewGuid(), Email = "tenantadmin@acme.com", FirstName = "Huy", LastName = "Nguyen",
            TenantId = tenant.Id, IsActive = true
        };

        context.Users.AddRange(sysAdmin, tenantAdmin);
        var tenantAdminRole = new Role(Guid.NewGuid(), "TenantAdmin", "Tenant Admin");
        context.Roles.Add(tenantAdminRole);
        context.UserRoles.Add(new UserRole(Guid.NewGuid(), tenantAdmin.Id, tenantAdminRole.Id) { User = tenantAdmin, Role = tenantAdminRole });
        await context.SaveChangesAsync();

        context.AuditLogs.AddRange(
            // 1. Routine Upload file (phải bị loại trừ)
            new AuditLog
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.Id,
                UserId = tenantAdmin.Id,
                Action = "Upload",
                EntityName = "FileEntry",
                Details = "Tải lên '12pdf.pdf' (2.04 MB)",
                CreatedAt = DateTime.UtcNow.AddMinutes(-1)
            },
            // 2. FileLifecycle thao tác file nội bộ (phải bị loại trừ)
            new AuditLog
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.Id,
                UserId = tenantAdmin.Id,
                Action = "FileLifecycle",
                EntityName = "FileEntry",
                Details = "Thay đổi trạng thái/quyền tài liệu.",
                CreatedAt = DateTime.UtcNow.AddMinutes(-2)
            },
            // 3. Vô hiệu hóa Trưởng phòng do TenantAdmin thực hiện (phải bị loại trừ khỏi SystemAdmin!)
            new AuditLog
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.Id,
                UserId = tenantAdmin.Id,
                Action = "OFFBOARD_DEPARTMENT_ADMIN",
                EntityName = "User",
                Details = "Vô hiệu hóa Trưởng phòng 'D1 Member'",
                CreatedAt = DateTime.UtcNow.AddMinutes(-3)
            },
            // 4. Mời Trưởng phòng do TenantAdmin thực hiện (phải bị loại trừ khỏi SystemAdmin!)
            new AuditLog
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.Id,
                UserId = tenantAdmin.Id,
                Action = "InviteDepartmentAdminWithQuota",
                EntityName = "User",
                Details = "Mời Trưởng phòng 'd3 Member'",
                CreatedAt = DateTime.UtcNow.AddMinutes(-4)
            },
            // 5. Hủy lời mời do TenantAdmin thực hiện cho nhân sự nội bộ (phải bị loại trừ khỏi SystemAdmin!)
            new AuditLog
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.Id,
                UserId = tenantAdmin.Id,
                Action = "CANCEL_INVITATION",
                EntityName = "Invitation",
                Details = "Hủy lời mời người dùng nội bộ",
                CreatedAt = DateTime.UtcNow.AddMinutes(-5)
            },
            // 6. Vô hiệu hóa Quản trị viên Doanh nghiệp do SystemAdmin thực hiện (phải hiển thị!)
            new AuditLog
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.Id,
                UserId = sysAdmin.Id,
                Action = "OFFBOARD_TENANT_ADMIN",
                EntityName = "User",
                Details = "Vô hiệu hóa Quản trị viên Doanh nghiệp",
                CreatedAt = DateTime.UtcNow.AddMinutes(-6)
            },
            // 7. Cảnh báo an ninh mã độc toàn hệ sinh thái (phải hiển thị!)
            new AuditLog
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.Id,
                UserId = tenantAdmin.Id,
                Action = "VirusScanFailed",
                EntityName = "FileEntry",
                Details = "CẢNH BÁO BẢO MẬT: Phát hiện mã độc trong tệp tin",
                CreatedAt = DateTime.UtcNow.AddMinutes(-7)
            },
            // 8. Gửi lại thư mời TenantAdmin do SystemAdmin thực hiện (phải hiển thị!)
            new AuditLog
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.Id,
                UserId = sysAdmin.Id,
                Action = "RESEND_INVITATION",
                EntityName = "Invitation",
                Details = "Gửi lại thư mời kích hoạt tài khoản Tenant Admin",
                CreatedAt = DateTime.UtcNow.AddMinutes(-8)
            }
        );
        await context.SaveChangesAsync();

        var currentUserServiceMock = new Mock<ICurrentUserService>();
        currentUserServiceMock.SetupGet(s => s.Role).Returns("SystemAdmin");

        var handler = new GetSystemAuditLogsQueryHandler(context, currentUserServiceMock.Object);

        // Act: SystemAdmin tra cứu nhật ký
        var query = new GetSystemAuditLogsQuery { PageNumber = 1, PageSize = 20 };
        var result = await handler.Handle(query, CancellationToken.None);

        // Assert: 
        // 1. Thành công
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        
        // 2. Chỉ có đúng 2 sự kiện hợp lệ cấp System do SystemAdmin thực hiện (OFFBOARD_TENANT_ADMIN, RESEND_INVITATION)
        result.Value!.Items.Should().HaveCount(2);
        result.Value.Items.Select(x => x.Action).Should().Contain(new[] { "OFFBOARD_TENANT_ADMIN", "RESEND_INVITATION" });

        // 3. Toàn bộ các log vi phạm (Upload, VirusScanFailed, FileLifecycle, OFFBOARD_DEPARTMENT_ADMIN, InviteDepartmentAdminWithQuota, CANCEL_INVITATION by TenantAdmin) đã bị loại bỏ dứt điểm
        result.Value.Items.Should().NotContain(x => x.Action == "Upload");
        result.Value.Items.Should().NotContain(x => x.Action == "VirusScanFailed");
        result.Value.Items.Should().NotContain(x => x.Action == "FileLifecycle");
        result.Value.Items.Should().NotContain(x => x.Action == "OFFBOARD_DEPARTMENT_ADMIN");
        result.Value.Items.Should().NotContain(x => x.Action == "InviteDepartmentAdminWithQuota");
        result.Value.Items.Should().NotContain(x => x.Action == "CANCEL_INVITATION");
    }

    // =========================================================================================
    // 4. KIỂM THỬ TƯƠNG THÍCH CHO GetAuditLogsQueryHandler CŨ (Legacy)
    // =========================================================================================

    [Fact]
    public async Task Legacy_GetAuditLogs_ManagerRequestsAnotherDepartmentId_DoesNotReturnThatDepartmentLogs()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();

        var tenant = new Tenant(Guid.NewGuid(), "Acme Corp", "ACME", 100L * 1024 * 1024 * 1024);
        context.Tenants.Add(tenant);

        var ownDept = new Department { Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "Phòng X", Code = "X", QuotaBytes = 1, IsActive = true };
        var otherDept = new Department { Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "Phòng Y", Code = "Y", QuotaBytes = 1, IsActive = true };
        context.Departments.AddRange(ownDept, otherDept);

        var managerUser = new User
        {
            Id = Guid.NewGuid(), Email = "manager@acme.com", FirstName = "M", LastName = "Gr",
            TenantId = tenant.Id, DepartmentId = ownDept.Id, IsActive = true
        };
        var otherDeptUser = new User
        {
            Id = Guid.NewGuid(), Email = "secret@acme.com", FirstName = "S", LastName = "Cr",
            TenantId = tenant.Id, DepartmentId = otherDept.Id, IsActive = true
        };
        context.Users.AddRange(managerUser, otherDeptUser);
        await context.SaveChangesAsync();

        context.AuditLogs.Add(new AuditLog
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            UserId = otherDeptUser.Id,
            Action = "Login",
            EntityName = "User",
            EntityId = otherDeptUser.Id,
            Details = "Phòng Y bí mật",
            CreatedAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync();

        var currentUserServiceMock = new Mock<ICurrentUserService>();
        currentUserServiceMock.SetupGet(s => s.Role).Returns("Manager");
        currentUserServiceMock.SetupGet(s => s.TenantId).Returns(tenant.Id);
        currentUserServiceMock.SetupGet(s => s.DepartmentId).Returns(ownDept.Id);

        var handler = new GetAuditLogsQueryHandler(context, currentUserServiceMock.Object);

        // Act
        var query = new GetAuditLogsQuery { DepartmentId = otherDept.Id };
        var result = await handler.Handle(query, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Bạn không có quyền truy cập nhật ký hoạt động của phòng ban khác.");
    }
}
