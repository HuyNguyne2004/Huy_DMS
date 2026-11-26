using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.AllocateDepartmentSharedQuota;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.AllocateUserStorageQuota;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.CreateEmployee;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentQuotaBreakdown;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.DepartmentAdmin;

/// <summary>
/// Kiểm tra công thức quota phòng ban:
///   Seed: phòng 10GB, TP 2GB, Kho chung 5GB, nhân viên E1 2GB → trống 1GB.
/// </summary>
public sealed class DepartmentQuotaFormulaTests
{
    private const long GB = 1024L * 1024 * 1024;

    // ── Seed ─────────────────────────────────────────────────────────────────

    private sealed class ScenarioState
    {
        public AppDbContext Db        { get; init; } = null!;
        public Guid TenantId          { get; init; }
        public Guid DepartmentId      { get; init; }
        public Guid LeadId            { get; init; }
        public Guid E1Id              { get; init; }
        public Guid EmployeeRoleId    { get; init; }
    }

    /// <summary>
    /// Seed phòng 10 GB, TP 2 GB, Kho chung 5 GB, nhân viên E1 2 GB (còn trống 1 GB).
    /// </summary>
    private static async Task<ScenarioState> SeedAsync()
    {
        var db         = TestDbContextFactory.Create();
        var tenantId   = Guid.NewGuid();
        var deptId     = Guid.NewGuid();
        var leadId     = Guid.NewGuid();
        var e1Id       = Guid.NewGuid();
        var providerId = Guid.NewGuid();

        // Storage provider
        db.StorageProviders.Add(new StorageProvider
        {
            Id = providerId, Name = "Test", TotalCapacityBytes = 100 * GB,
            IsActive = true, ConfigEncrypted = string.Empty
        });

        // Tenant, Department
        db.Tenants.Add(new Tenant(tenantId, "Acme", "ACM", 0));
        db.Departments.Add(new Department(deptId, tenantId, "IT", "IT"));

        // Roles
        var deptAdminRole  = new Role(Guid.NewGuid(), "DepartmentAdmin", "Trưởng phòng");
        var employeeRole   = new Role(Guid.NewGuid(), "Employee", "Nhân viên");
        db.Roles.AddRange(deptAdminRole, employeeRole);

        // Users
        var lead = new User(tenantId, deptId, "lead@acme.test", "Lead", "A", null) { Id = leadId, IsActive = true };
        var e1   = new User(tenantId, deptId, "e1@acme.test", "E1", "B", null) { Id = e1Id,   IsActive = true };
        db.Users.AddRange(lead, e1);

        // UserRoles
        db.UserRoles.Add(new UserRole { Id = Guid.NewGuid(), UserId = leadId, RoleId = deptAdminRole.Id });
        db.UserRoles.Add(new UserRole { Id = Guid.NewGuid(), UserId = e1Id,   RoleId = employeeRole.Id });

        // Tenant-level QuotaAllocation (20 GB)
        var tenantAlloc = new QuotaAllocation
        {
            Id = Guid.NewGuid(), TenantId = tenantId,
            OwnerKind = QuotaOwnerKind.Tenant, OwnerId = tenantId,
            StorageProviderId = providerId, GrantedBytes = 20 * GB
        };
        tenantAlloc.RootAllocationId = tenantAlloc.Id;
        db.QuotaAllocations.Add(tenantAlloc);

        db.SaveChanges(); // đồng bộ — không ghi đè CreatedAt

        // QuotaAllocationService để cấp phát theo cây
        var svc = new QuotaAllocationService(db);

        // Dept: 10 GB từ Tenant
        await svc.SetTotalAsync(QuotaOwnerKind.Department, deptId, 10 * GB, CancellationToken.None);
        await db.SaveChangesAsync();

        // Lead: 2 GB từ Dept
        await svc.SetTotalAsync(QuotaOwnerKind.User, leadId, 2 * GB, CancellationToken.None);
        await db.SaveChangesAsync();

        // DepartmentShared: 5 GB từ Dept
        await svc.SetTotalAsync(QuotaOwnerKind.DepartmentShared, deptId, 5 * GB, CancellationToken.None);
        await db.SaveChangesAsync();

        // E1: 2 GB từ Dept
        await svc.SetTotalAsync(QuotaOwnerKind.User, e1Id, 2 * GB, CancellationToken.None);
        await db.SaveChangesAsync();

        return new ScenarioState
        {
            Db = db, TenantId = tenantId, DepartmentId = deptId,
            LeadId = leadId, E1Id = e1Id, EmployeeRoleId = employeeRole.Id
        };
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static CreateEmployeeCommandHandler CreateEmployeeHandler(
        AppDbContext db, ICurrentUserService currentUser)
    {
        var passwordHasher = new Mock<IPasswordHasher>();
        passwordHasher.Setup(p => p.HashPassword(It.IsAny<string>())).Returns("hashed");

        return new CreateEmployeeCommandHandler(
            db,
            Mock.Of<IEmailService>(),
            currentUser,
            Mock.Of<CleanArchCqrs.Application.Features.Quota.Services.IAccountFolderProvisioningService>(),
            new QuotaAllocationService(db),
            LeadAuthority(),
            NullLogger<CreateEmployeeCommandHandler>.Instance);
    }

    private static IDepartmentAuthority LeadAuthority() =>
        Mock.Of<IDepartmentAuthority>(a =>
            a.EnsureCanActAsLeadAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()) == Task.FromResult(DepartmentActingRole.Lead));

    private static AllocateUserStorageQuotaCommandHandler AllocUserHandler(
        AppDbContext db, ICurrentUserService currentUser) =>
        new(db, currentUser, new QuotaAllocationService(db),
            LeadAuthority(),
            NullLogger<AllocateUserStorageQuotaCommandHandler>.Instance);

    private static AllocateDepartmentSharedQuotaCommandHandler AllocSharedHandler(
        AppDbContext db, ICurrentUserService currentUser) =>
        new(db, currentUser, new QuotaAllocationService(db),
            new CleanArchCqrs.Application.Features.Quota.Allocation.QuotaPlacementService(db),
            LeadAuthority());

    private static GetDepartmentQuotaBreakdownQueryHandler BreakdownHandler(
        AppDbContext db, ICurrentUserService currentUser) =>
        new(db, currentUser, LeadAuthority());

    private static ICurrentUserService AsDeptAdmin(Guid userId, Guid deptId) =>
        Mock.Of<ICurrentUserService>(c =>
            c.UserId         == (Guid?)userId &&
            c.Role           == "DepartmentAdmin" &&
            c.DepartmentId   == (Guid?)deptId &&
            c.IsAuthenticated == true);

    private static ICurrentUserService AsSysAdmin() =>
        Mock.Of<ICurrentUserService>(c =>
            c.UserId         == (Guid?)Guid.NewGuid() &&
            c.Role           == "SystemAdmin" &&
            c.IsAuthenticated == true);

    // ── Tests ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task CreateEmployee_ExceedsFreeIncludingShared_Fails()
    {
        var s = await SeedAsync();
        var handler = CreateEmployeeHandler(s.Db, AsSysAdmin());

        var result = await handler.Handle(new CreateEmployeeCommand
        {
            DepartmentId = s.DepartmentId,
            Email = "new@acme.test",
            FirstName = "New", LastName = "User",
            Password = "P@ssw0rd!",
            StorageQuotaBytes = 2 * GB   // free chỉ có 1 GB → fail
        }, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task CreateEmployee_WithinFree_CreatesUserAllocation()
    {
        var s = await SeedAsync();
        var handler = CreateEmployeeHandler(s.Db, AsSysAdmin());

        var result = await handler.Handle(new CreateEmployeeCommand
        {
            DepartmentId = s.DepartmentId,
            Email = "new2@acme.test",
            FirstName = "New", LastName = "Two",
            Password = "P@ssw0rd!",
            StorageQuotaBytes = 1 * GB   // đúng bằng free
        }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var newUserId = result.Value!.User.Id;
        var alloc = await s.Db.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == newUserId)
            .SumAsync(a => a.GrantedBytes);
        alloc.Should().Be(1 * GB);
    }

    [Fact]
    public async Task AllocateUserQuota_ExceedsFree_Fails()
    {
        var s = await SeedAsync();
        var handler = AllocUserHandler(s.Db, AsSysAdmin());

        // E1 hiện tại 2 GB, tăng lên 4 GB (+2 GB) nhưng free chỉ 1 GB
        var result = await handler.Handle(
            new AllocateUserStorageQuotaCommand(s.DepartmentId, s.E1Id, 4 * GB),
            CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task AllocateSharedQuota_ExceedsFree_Fails()
    {
        var s = await SeedAsync();
        var handler = AllocSharedHandler(s.Db, AsDeptAdmin(s.LeadId, s.DepartmentId));

        // Kho chung hiện tại 5 GB, tăng lên 7 GB (+2 GB) nhưng free chỉ 1 GB
        var result = await handler.Handle(
            new AllocateDepartmentSharedQuotaCommand(s.DepartmentId, 7 * GB),
            CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task Breakdown_ReturnsFourParts()
    {
        var s = await SeedAsync();
        var handler = BreakdownHandler(s.Db, AsDeptAdmin(s.LeadId, s.DepartmentId));

        var result = await handler.Handle(
            new GetDepartmentQuotaBreakdownQuery(s.DepartmentId),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var dto = result.Value!;
        dto.TotalBytes.Should().Be(10 * GB);
        dto.LeadBytes.Should().Be(2 * GB);
        dto.EmployeesBytes.Should().Be(2 * GB);
        dto.SharedBytes.Should().Be(5 * GB);
        dto.FreeBytes.Should().Be(1 * GB);
    }
}
