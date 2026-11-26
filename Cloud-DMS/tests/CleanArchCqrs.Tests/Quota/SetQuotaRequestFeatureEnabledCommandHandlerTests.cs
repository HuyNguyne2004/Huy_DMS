using CleanArchCqrs.Application.Features.Quota.Commands.SetQuotaRequestFeatureEnabled;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Tests.Common;

namespace CleanArchCqrs.Tests.Quota;

/// <summary>T-45: SystemAdmin bật/tắt feature flag cho một tenant (uỷ quyền chặn ở Controller).</summary>
public class SetQuotaRequestFeatureEnabledCommandHandlerTests
{
    [Fact]
    public async Task Handle_EnablesFlag_ForExistingTenant()
    {
        using var context = TestDbContextFactory.Create();
        var tenant = new Tenant(Guid.NewGuid(), "Acme", "ACME", 10L * 1024 * 1024 * 1024)
        {
            QuotaRequestFeatureEnabled = false
        };
        context.Tenants.Add(tenant);
        await context.SaveChangesAsync();

        var handler = new SetQuotaRequestFeatureEnabledCommandHandler(context);
        var result = await handler.Handle(
            new SetQuotaRequestFeatureEnabledCommand(tenant.Id, true), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var reloaded = await context.Tenants.FindAsync(tenant.Id);
        reloaded!.QuotaRequestFeatureEnabled.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_DisablesFlag_ForExistingTenant()
    {
        using var context = TestDbContextFactory.Create();
        var tenant = new Tenant(Guid.NewGuid(), "Acme", "ACME", 10L * 1024 * 1024 * 1024)
        {
            QuotaRequestFeatureEnabled = true
        };
        context.Tenants.Add(tenant);
        await context.SaveChangesAsync();

        var handler = new SetQuotaRequestFeatureEnabledCommandHandler(context);
        var result = await handler.Handle(
            new SetQuotaRequestFeatureEnabledCommand(tenant.Id, false), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var reloaded = await context.Tenants.FindAsync(tenant.Id);
        reloaded!.QuotaRequestFeatureEnabled.Should().BeFalse();
    }

    [Fact]
    public async Task Handle_TenantNotFound_ReturnsFailure()
    {
        using var context = TestDbContextFactory.Create();
        var handler = new SetQuotaRequestFeatureEnabledCommandHandler(context);

        var result = await handler.Handle(
            new SetQuotaRequestFeatureEnabledCommand(Guid.NewGuid(), true), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
    }
}
