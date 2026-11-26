using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Commands.CreateQuotaRequest;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Tests.Common;

namespace CleanArchCqrs.Tests.Quota;

/// <summary>
/// T-45: feature flag theo tenant (Tenant.QuotaRequestFeatureEnabled). Kiểm tra trực tiếp
/// QuotaFeatureGate và hành vi chặn/không chặn qua CreateQuotaRequestCommandHandler (đại diện cho 6
/// handler dùng cùng gate).
/// </summary>
public class QuotaFeatureGateTests
{
    private readonly Mock<ICurrentUserService> _currentUserServiceMock = new();

    [Fact]
    public async Task IsEnabledAsync_TenantIdNull_ReturnsTrue_SystemAdminNotBlocked()
    {
        using var context = TestDbContextFactory.Create();
        var gate = new QuotaFeatureGate(context, _currentUserServiceMock.Object);

        var enabled = await gate.IsEnabledAsync(null, CancellationToken.None);

        enabled.Should().BeTrue();
    }

    [Fact]
    public async Task IsEnabledAsync_TenantFlagFalse_ReturnsFalse()
    {
        using var context = TestDbContextFactory.Create();
        var tenant = new Tenant(Guid.NewGuid(), "Acme", "ACME", 10L * 1024 * 1024 * 1024)
        {
            QuotaRequestFeatureEnabled = false
        };
        context.Tenants.Add(tenant);
        await context.SaveChangesAsync();

        var gate = new QuotaFeatureGate(context, _currentUserServiceMock.Object);
        var enabled = await gate.IsEnabledAsync(tenant.Id, CancellationToken.None);

        enabled.Should().BeFalse();
    }

    [Fact]
    public async Task IsEnabledAsync_TenantFlagTrue_ReturnsTrue()
    {
        using var context = TestDbContextFactory.Create();
        var tenant = new Tenant(Guid.NewGuid(), "Acme", "ACME", 10L * 1024 * 1024 * 1024)
        {
            QuotaRequestFeatureEnabled = true
        };
        context.Tenants.Add(tenant);
        await context.SaveChangesAsync();

        var gate = new QuotaFeatureGate(context, _currentUserServiceMock.Object);
        var enabled = await gate.IsEnabledAsync(tenant.Id, CancellationToken.None);

        enabled.Should().BeTrue();
    }

    [Fact]
    public async Task IsEnabledForCurrentUserAsync_SystemAdminRole_AlwaysTrue_EvenIfNoTenant()
    {
        using var context = TestDbContextFactory.Create();
        _currentUserServiceMock.Setup(x => x.Role).Returns("SystemAdmin");

        var gate = new QuotaFeatureGate(context, _currentUserServiceMock.Object);
        var enabled = await gate.IsEnabledForCurrentUserAsync(CancellationToken.None);

        enabled.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_CreateQuotaRequest_BlockedWhenTenantFeatureDisabled_T45()
    {
        using var context = TestDbContextFactory.Create();
        var tenant = new Tenant(Guid.NewGuid(), "Acme", "ACME", 10L * 1024 * 1024 * 1024)
        {
            QuotaRequestFeatureEnabled = false
        };
        context.Tenants.Add(tenant);

        var approverId = Guid.NewGuid();
        var requester = new User
        {
            Id = Guid.NewGuid(),
            Email = "req@acme.com",
            FirstName = "Req",
            LastName = "Ester",
            TenantId = tenant.Id,
            IsActive = true,
            CreatedByUserId = approverId
        };
        context.Users.Add(requester);
        context.UserStorageQuotas.Add(new UserStorageQuota
        {
            Id = Guid.NewGuid(),
            UserId = requester.Id,
            QuotaBytes = 1L * 1024 * 1024 * 1024
        });
        await context.SaveChangesAsync();

        _currentUserServiceMock.Setup(x => x.UserId).Returns(requester.Id);

        var notificationMock = new Mock<IQuotaNotificationService>();
        var handler = new CreateQuotaRequestCommandHandler(
            context, _currentUserServiceMock.Object, notificationMock.Object,
            new QuotaFeatureGate(context, _currentUserServiceMock.Object),
            new QuotaApproverRouting(context), new QuotaSourceResolver(context),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<CreateQuotaRequestCommandHandler>.Instance);

        var command = new CreateQuotaRequestCommand(
            RequestedAdditionalBytes: 1024,
            IsTemporary: false,
            ExpiresAt: null,
            Reason: "Cần thêm dung lượng");

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("chưa được bật");

        // Không tạo QuotaRequest nào khi bị chặn.
        context.QuotaRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_CreateQuotaRequest_AllowedWhenTenantFeatureEnabled_T45()
    {
        using var context = TestDbContextFactory.Create();
        var seed = new QuotaApprovalTestSeed(); // tenant bật sẵn QuotaRequestFeatureEnabled
        QuotaApprovalTestSeed.Seed(context, seed);

        _currentUserServiceMock.Setup(x => x.UserId).Returns(seed.EmployeeId);

        var notificationMock = new Mock<IQuotaNotificationService>();
        var handler = new CreateQuotaRequestCommandHandler(
            context, _currentUserServiceMock.Object, notificationMock.Object,
            new QuotaFeatureGate(context, _currentUserServiceMock.Object),
            new QuotaApproverRouting(context), new QuotaSourceResolver(context),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<CreateQuotaRequestCommandHandler>.Instance);

        var command = new CreateQuotaRequestCommand(
            RequestedAdditionalBytes: 1024,
            IsTemporary: false,
            ExpiresAt: null,
            Reason: "Cần thêm dung lượng");

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
    }
}
