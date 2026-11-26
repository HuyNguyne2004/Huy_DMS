using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.TenantAdmin.Commands.SetUnscannedDownloadPolicy;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.TenantAdmin;

public class UnscannedDownloadPolicyTests
{
    private readonly Mock<ICurrentUserService> _currentUserMock = new();

    private SetUnscannedDownloadPolicyCommandHandler CreateHandler(
        CleanArchCqrs.Infrastructure.Persistence.AppDbContext context)
        => new(context, _currentUserMock.Object);

    private static Tenant SeedTenant(CleanArchCqrs.Infrastructure.Persistence.AppDbContext ctx,
        bool allowUnscanned = true)
    {
        var tenant = new Tenant(Guid.NewGuid(), "Test Org", "TST" + Guid.NewGuid().ToString("N")[..3],
            10L * 1024 * 1024 * 1024)
        {
            AllowUnscannedLargeFileDownload = allowUnscanned
        };
        ctx.Tenants.Add(tenant);
        ctx.SaveChanges();
        return tenant;
    }

    [Fact]
    public async Task TenantAdmin_CanToggle_AndAuditIsWritten()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var tenant = SeedTenant(context, allowUnscanned: true);
        var adminId = Guid.NewGuid();

        _currentUserMock.Setup(x => x.TenantId).Returns(tenant.Id);
        _currentUserMock.Setup(x => x.UserId).Returns(adminId);
        _currentUserMock.Setup(x => x.Role).Returns("TenantAdmin");

        var handler = CreateHandler(context);

        // Act - toggle to false
        var result = await handler.Handle(new SetUnscannedDownloadPolicyCommand(false), CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();

        var updatedTenant = await context.Tenants.FindAsync(tenant.Id);
        updatedTenant!.AllowUnscannedLargeFileDownload.Should().BeFalse();

        var auditLog = await context.AuditLogs
            .FirstOrDefaultAsync(a => a.TenantId == tenant.Id
                && a.Action == "TenantUnscannedDownloadPolicyChanged");
        auditLog.Should().NotBeNull();
        auditLog!.Details.Should().Contain("Old=True");
        auditLog.Details.Should().Contain("New=False");
        auditLog.UserId.Should().Be(adminId);
    }

    [Fact]
    public async Task Toggle_SameValue_NoAuditWritten()
    {
        // Arrange
        using var context = TestDbContextFactory.Create();
        var tenant = SeedTenant(context, allowUnscanned: true);

        _currentUserMock.Setup(x => x.TenantId).Returns(tenant.Id);
        _currentUserMock.Setup(x => x.UserId).Returns(Guid.NewGuid());

        var handler = CreateHandler(context);

        // Act - same value
        var result = await handler.Handle(new SetUnscannedDownloadPolicyCommand(true), CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var auditCount = await context.AuditLogs
            .CountAsync(a => a.TenantId == tenant.Id && a.Action == "TenantUnscannedDownloadPolicyChanged");
        auditCount.Should().Be(0);
    }

    [Fact]
    public async Task OtherTenantAdmin_Forbidden()
    {
        // IDOR check: caller's TenantId (from auth) differs from the target tenant.
        // The handler uses ICurrentUserService.TenantId — a TenantAdmin of tenant B
        // must NOT be able to change tenant A's policy.
        using var context = TestDbContextFactory.Create();
        var targetTenant = SeedTenant(context);           // tenant A
        var callerTenantId = Guid.NewGuid();              // tenant B — different, valid GUID

        _currentUserMock.Setup(x => x.TenantId).Returns(callerTenantId);  // caller is in tenant B
        _currentUserMock.Setup(x => x.UserId).Returns(Guid.NewGuid());
        _currentUserMock.Setup(x => x.Role).Returns("TenantAdmin");

        var handler = CreateHandler(context);
        // The handler acts on callerTenantId (B), which has no row in DB → Failure
        var result = await handler.Handle(new SetUnscannedDownloadPolicyCommand(false), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("Không tìm thấy tổ chức");
        // Crucially, tenant A's setting must be unchanged
        var tenantA = await context.Tenants.FindAsync(targetTenant.Id);
        tenantA!.AllowUnscannedLargeFileDownload.Should().BeTrue();
    }

    [Fact]
    public async Task Employee_Forbidden()
    {
        // Employees are blocked at the controller by [Authorize(Roles = "TenantAdmin")].
        // If the handler is reached directly (e.g., unit test bypass), a missing TenantId
        // also causes failure — double-safety.
        using var context = TestDbContextFactory.Create();
        SeedTenant(context);

        _currentUserMock.Setup(x => x.TenantId).Returns((Guid?)null);
        _currentUserMock.Setup(x => x.UserId).Returns(Guid.NewGuid());
        _currentUserMock.Setup(x => x.Role).Returns("Employee");

        var handler = CreateHandler(context);
        var result = await handler.Handle(new SetUnscannedDownloadPolicyCommand(false), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
    }
}
