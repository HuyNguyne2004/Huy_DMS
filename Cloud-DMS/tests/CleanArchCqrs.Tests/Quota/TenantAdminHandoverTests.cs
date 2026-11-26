using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.CreateTenantAdmin;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace CleanArchCqrs.Tests.Quota;

/// <summary>Thay Tenant admin không làm đổi quota đã cấp hay folder vật lý của tenant.</summary>
public class TenantAdminHandoverTests
{
    [Fact]
    public async Task Creating_tenant_admin_for_existing_tenant_keeps_allocations_and_external_folders()
    {
        var ctx = TestDbContextFactory.Create();
        var s = new QuotaApprovalTestSeed();
        QuotaApprovalTestSeed.Seed(ctx, s);
        ctx.ExternalFolders.Add(new ExternalFolder
        {
            Id = Guid.NewGuid(),
            TenantId = s.TenantId,
            StorageProviderId = s.StorageProviderId,
            NodeKind = ExternalFolderNodeKind.Folder,
            NodeId = Guid.NewGuid(),
            ExternalFolderId = "ext-1"
        });
        ctx.SaveChanges();
        var tenantAdminRoleId = ctx.Roles.Single(r => r.Name == QuotaAccountRoles.TenantAdmin).Id;

        var allocationsBefore = await ctx.QuotaAllocations.CountAsync(a => a.TenantId == s.TenantId);
        var foldersBefore = await ctx.ExternalFolders.CountAsync(f => f.TenantId == s.TenantId);
        var tenantsBefore = await ctx.Tenants.CountAsync();

        var handler = new CreateTenantAdminCommandHandler(
            ctx,
            Mock.Of<IEmailService>(),
            Mock.Of<ICurrentUserService>(),
            Mock.Of<IAccountFolderProvisioningService>(),
            new QuotaAllocationService(ctx));

        var result = await handler.Handle(new CreateTenantAdminCommand
        {
            Email = "new-ta@example.test",
            Password = "P@ss1234",
            FirstName = "New",
            LastName = "Admin",
            TenantId = s.TenantId,
            RoleIds = new List<Guid> { tenantAdminRoleId }
        }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.Error);
        (await ctx.QuotaAllocations.CountAsync(a => a.TenantId == s.TenantId)).Should().Be(allocationsBefore);
        (await ctx.ExternalFolders.CountAsync(f => f.TenantId == s.TenantId)).Should().Be(foldersBefore);
        (await ctx.Tenants.CountAsync()).Should().Be(tenantsBefore);
    }

    [Fact]
    public async Task New_tenant_admin_sees_pending_department_admin_requests()
    {
        var ctx = TestDbContextFactory.Create();
        var s = new QuotaApprovalTestSeed();
        QuotaApprovalTestSeed.Seed(ctx, s);
        var request = QuotaApprovalTestSeed.AddPendingRequest(ctx, s.DepartmentAdminId, s.TenantAdminId, 1024);
        var newTenantAdmin = QuotaApprovalTestSeed.AddAccount(ctx, s.TenantId, null, QuotaAccountRoles.TenantAdmin);
        ctx.Users.Single(u => u.Id == s.TenantAdminId).IsActive = false;
        ctx.SaveChanges();

        var routing = new QuotaApproverRouting(ctx);
        var scope = await routing.GetScopeAsync(newTenantAdmin, CancellationToken.None);

        scope.Should().NotBeNull();
        var visible = await routing.ApplyActionableFilter(ctx.QuotaRequests, scope!).Select(r => r.Id).ToListAsync();
        visible.Should().Contain(request.Id);
    }
}
