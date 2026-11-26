using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.AllocateDepartmentSharedQuota;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.AllocateUserStorageQuota;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentQuotaBreakdown;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentUsersStorageQuota;
using CleanArchCqrs.Application.Features.Departments;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Departments;

/// <summary>
/// Task 3: Tenant Admin tạm quản lý phòng khuyết — nhân viên và quota.
/// </summary>
public class InterimEmployeeAndQuotaTests
{
    // ── Seed helpers ───────────────────────────────────────────────────────────

    private record SeedResult(
        Tenant Tenant,
        Department VacantDept,
        Department NotVacantDept,
        User TenantAdmin,
        User EmployeeInVacant,
        Role TenantAdminRole,
        Role DeptAdminRole);

    private static async Task<SeedResult> SeedAsync(Infrastructure.Persistence.AppDbContext ctx)
    {
        var tenantAdminRole = new Role(Guid.NewGuid(), "TenantAdmin", "Quản trị viên tổ chức");
        var deptAdminRole   = new Role(Guid.NewGuid(), "DepartmentAdmin", "Trưởng phòng");
        var employeeRole    = new Role(Guid.NewGuid(), "Employee", "Nhân viên");
        ctx.Roles.AddRange(tenantAdminRole, deptAdminRole, employeeRole);

        var tenant = new Tenant(Guid.NewGuid(), "Acme Corp", "ACME", 200L << 30);
        ctx.Tenants.Add(tenant);

        var vacantDept = new Department(Guid.NewGuid(), tenant.Id, "Phòng Khuyết", "VACANT");
        vacantDept.StorageQuotaBytes = 10L << 30;
        var notVacantDept = new Department(Guid.NewGuid(), tenant.Id, "Phòng Có TP", "HASLEAD");
        notVacantDept.StorageQuotaBytes = 10L << 30;
        ctx.Departments.AddRange(vacantDept, notVacantDept);

        // TenantAdmin
        var tenantAdmin = new User(tenant.Id, null, "admin@acme.com", "Admin", "User", null);
        tenantAdmin.IsActive = true;
        ctx.Users.Add(tenantAdmin);
        ctx.UserRoles.Add(new UserRole { Id = Guid.NewGuid(), UserId = tenantAdmin.Id, RoleId = tenantAdminRole.Id });

        // Active DepartmentAdmin for notVacantDept (makes it NOT vacant)
        var leadUser = new User(tenant.Id, notVacantDept.Id, "lead@acme.com", "Lead", "User", null);
        leadUser.IsActive = true;
        ctx.Users.Add(leadUser);
        ctx.UserRoles.Add(new UserRole { Id = Guid.NewGuid(), UserId = leadUser.Id, RoleId = deptAdminRole.Id });

        // Employee in vacantDept
        var employee = new User(tenant.Id, vacantDept.Id, "emp@acme.com", "Emp", "User", null);
        employee.IsActive = true;
        ctx.Users.Add(employee);
        ctx.UserRoles.Add(new UserRole { Id = Guid.NewGuid(), UserId = employee.Id, RoleId = employeeRole.Id });

        await ctx.SaveChangesAsync();

        // Seed UserStorageQuota for employee so AllocateUserQuota re-fetch doesn't null-ref
        ctx.UserStorageQuotas.Add(new UserStorageQuota
        {
            Id = Guid.NewGuid(),
            UserId = employee.Id,
            DepartmentId = vacantDept.Id,
            QuotaBytes = 0,
            UsedBytes = 0
        });
        await ctx.SaveChangesAsync();
        return new SeedResult(tenant, vacantDept, notVacantDept, tenantAdmin, employee, tenantAdminRole, deptAdminRole);
    }

    private static DepartmentAuthority CreateAuthority(
        Infrastructure.Persistence.AppDbContext ctx,
        Guid tenantAdminUserId,
        Guid tenantId)
    {
        var svc = new Mock<ICurrentUserService>();
        svc.Setup(s => s.UserId).Returns(tenantAdminUserId);
        svc.Setup(s => s.TenantId).Returns(tenantId);
        svc.Setup(s => s.Role).Returns("TenantAdmin");
        svc.Setup(s => s.IsAuthenticated).Returns(true);
        return new DepartmentAuthority(ctx, svc.Object);
    }

    private static ICurrentUserService TenantAdminCurrentUser(Guid userId, Guid tenantId)
    {
        var svc = new Mock<ICurrentUserService>();
        svc.Setup(s => s.UserId).Returns(userId);
        svc.Setup(s => s.TenantId).Returns(tenantId);
        svc.Setup(s => s.Role).Returns("TenantAdmin");
        svc.Setup(s => s.IsAuthenticated).Returns(true);
        return svc.Object;
    }

    // ── Interim (phòng khuyết) — allowed ──────────────────────────────────────

    [Fact]
    public async Task Interim_GetUsersQuota_Allowed()
    {
        using var ctx = TestDbContextFactory.Create();
        var seed = await SeedAsync(ctx);

        var authority = CreateAuthority(ctx, seed.TenantAdmin.Id, seed.Tenant.Id);
        var currentUser = TenantAdminCurrentUser(seed.TenantAdmin.Id, seed.Tenant.Id);

        var handler = new GetDepartmentUsersStorageQuotaQueryHandler(ctx, currentUser, authority);

        var result = await handler.Handle(
            new GetDepartmentUsersStorageQuotaQuery(seed.VacantDept.Id),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue($"TenantAdmin phải xem được quota phòng khuyết. Lỗi: {result.Error}");
    }

    [Fact]
    public async Task Interim_AllocateUserQuota_Allowed_WritesPrefixedAudit()
    {
        using var ctx = TestDbContextFactory.Create();
        var seed = await SeedAsync(ctx);

        var authority = CreateAuthority(ctx, seed.TenantAdmin.Id, seed.Tenant.Id);
        var currentUser = TenantAdminCurrentUser(seed.TenantAdmin.Id, seed.Tenant.Id);

        // Mock quota service — không cần kiểm tra quota thực tế
        var quotaSvcMock = new Mock<IQuotaAllocationService>();
        quotaSvcMock
            .Setup(q => q.SetTotalAsync(It.IsAny<QuotaOwnerKind>(), It.IsAny<Guid>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QuotaAllocationChange(0, 1024, new List<Guid>()));

        var handler = new AllocateUserStorageQuotaCommandHandler(
            ctx,
            currentUser,
            quotaSvcMock.Object,
            authority,
            NullLogger<AllocateUserStorageQuotaCommandHandler>.Instance);

        var result = await handler.Handle(
            new AllocateUserStorageQuotaCommand(seed.VacantDept.Id, seed.EmployeeInVacant.Id, 1024),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue($"TenantAdmin phải cấp được quota phòng khuyết. Lỗi: {result.Error}");

        var prefixedAudit = await ctx.AuditLogs
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.Details != null && a.Details.StartsWith("[Tạm quản lý]"));

        prefixedAudit.Should().NotBeNull("Phải có audit log với prefix [Tạm quản lý] khi TenantAdmin tạm quản lý");
    }

    [Fact]
    public async Task Interim_AllocateSharedQuota_Allowed()
    {
        using var ctx = TestDbContextFactory.Create();
        var seed = await SeedAsync(ctx);

        var authority = CreateAuthority(ctx, seed.TenantAdmin.Id, seed.Tenant.Id);
        var currentUser = TenantAdminCurrentUser(seed.TenantAdmin.Id, seed.Tenant.Id);

        var quotaSvcMock = new Mock<IQuotaAllocationService>();
        quotaSvcMock
            .Setup(q => q.SetTotalAsync(It.IsAny<QuotaOwnerKind>(), It.IsAny<Guid>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QuotaAllocationChange(0, 1024, new List<Guid>()));

        var placementMock = new Mock<IQuotaPlacementService>();
        placementMock
            .Setup(p => p.IsUploadLockedAsync(It.IsAny<CleanArchCqrs.Application.Features.Drive.Services.DriveRef>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var handler = new AllocateDepartmentSharedQuotaCommandHandler(
            ctx,
            currentUser,
            quotaSvcMock.Object,
            placementMock.Object,
            authority);

        var result = await handler.Handle(
            new AllocateDepartmentSharedQuotaCommand(seed.VacantDept.Id, 1024L),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue($"TenantAdmin phải cấp được quota kho chung phòng khuyết. Lỗi: {result.Error}");
    }

    [Fact]
    public async Task Interim_Breakdown_Allowed()
    {
        using var ctx = TestDbContextFactory.Create();
        var seed = await SeedAsync(ctx);

        var authority = CreateAuthority(ctx, seed.TenantAdmin.Id, seed.Tenant.Id);
        var currentUser = TenantAdminCurrentUser(seed.TenantAdmin.Id, seed.Tenant.Id);

        var handler = new GetDepartmentQuotaBreakdownQueryHandler(ctx, currentUser, authority);

        var result = await handler.Handle(
            new GetDepartmentQuotaBreakdownQuery(seed.VacantDept.Id),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue($"TenantAdmin phải xem được phân rã quota phòng khuyết. Lỗi: {result.Error}");
    }

    // ── Phòng có TP — denied ───────────────────────────────────────────────────

    [Fact]
    public async Task NotVacant_TenantAdmin_GetUsersQuota_Denied()
    {
        using var ctx = TestDbContextFactory.Create();
        var seed = await SeedAsync(ctx);

        var authority = CreateAuthority(ctx, seed.TenantAdmin.Id, seed.Tenant.Id);
        var currentUser = TenantAdminCurrentUser(seed.TenantAdmin.Id, seed.Tenant.Id);

        var handler = new GetDepartmentUsersStorageQuotaQueryHandler(ctx, currentUser, authority);

        var result = await handler.Handle(
            new GetDepartmentUsersStorageQuotaQuery(seed.NotVacantDept.Id),
            CancellationToken.None);

        result.IsSuccess.Should().BeFalse("TenantAdmin không được phép khi phòng có TP hoạt động.");
        result.Error.Should().Contain(DepartmentAuthorityMessages.NotVacant);
    }

    [Fact]
    public async Task NotVacant_TenantAdmin_AllocateUserQuota_Denied()
    {
        using var ctx = TestDbContextFactory.Create();
        var seed = await SeedAsync(ctx);

        var authority = CreateAuthority(ctx, seed.TenantAdmin.Id, seed.Tenant.Id);
        var currentUser = TenantAdminCurrentUser(seed.TenantAdmin.Id, seed.Tenant.Id);

        var handler = new AllocateUserStorageQuotaCommandHandler(
            ctx,
            currentUser,
            Mock.Of<IQuotaAllocationService>(),
            authority,
            NullLogger<AllocateUserStorageQuotaCommandHandler>.Instance);

        var result = await handler.Handle(
            new AllocateUserStorageQuotaCommand(seed.NotVacantDept.Id, Guid.NewGuid(), 1024),
            CancellationToken.None);

        result.IsSuccess.Should().BeFalse("TenantAdmin không được phép khi phòng có TP hoạt động.");
        result.Error.Should().Contain(DepartmentAuthorityMessages.NotVacant);
    }

    [Fact]
    public async Task NotVacant_TenantAdmin_Breakdown_Denied()
    {
        using var ctx = TestDbContextFactory.Create();
        var seed = await SeedAsync(ctx);

        var authority = CreateAuthority(ctx, seed.TenantAdmin.Id, seed.Tenant.Id);
        var currentUser = TenantAdminCurrentUser(seed.TenantAdmin.Id, seed.Tenant.Id);

        var handler = new GetDepartmentQuotaBreakdownQueryHandler(ctx, currentUser, authority);

        var result = await handler.Handle(
            new GetDepartmentQuotaBreakdownQuery(seed.NotVacantDept.Id),
            CancellationToken.None);

        result.IsSuccess.Should().BeFalse("TenantAdmin không được phép khi phòng có TP hoạt động.");
        result.Error.Should().Contain(DepartmentAuthorityMessages.NotVacant);
    }
}
