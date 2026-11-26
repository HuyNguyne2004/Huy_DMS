using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.CreateTenantAdmin;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.SystemAdmin;

/// <summary>
/// T-31: kiểm tra CreateTenantAdminCommandHandler không khởi tạo UserStorageQuota và QuotaHistory cho TenantAdmin,
/// vì TenantAdmin là vai trò quản trị tổ chức (Governance), không thao tác với file cá nhân.
/// </summary>
public class CreateTenantAdminCommandHandlerQuotaHistoryTests
{
    private readonly Mock<IPasswordHasher> _passwordHasherMock = new();
    private readonly Mock<IEmailService> _emailServiceMock = new();
    private readonly Mock<ICurrentUserService> _currentUserServiceMock = new();

    public CreateTenantAdminCommandHandlerQuotaHistoryTests()
    {
        _passwordHasherMock.Setup(p => p.HashPassword(It.IsAny<string>())).Returns("hashed");
    }

    private CreateTenantAdminCommandHandler CreateHandler(Infrastructure.Persistence.AppDbContext context)
        => new(context, _emailServiceMock.Object, _currentUserServiceMock.Object,
            Mock.Of<CleanArchCqrs.Application.Features.Quota.Services.IAccountFolderProvisioningService>(),
            new QuotaAllocationService(context));

    [Fact]
    public async Task Handle_CreateNewTenantAdmin_DoesNotCreatePersonalUserStorageQuota()
    {
        using var context = TestDbContextFactory.Create();
        _currentUserServiceMock.Setup(x => x.UserId).Returns(Guid.NewGuid());
        var handler = CreateHandler(context);

        var command = new CreateTenantAdminCommand
        {
            Email = "tenant-admin@acme.com",
            Password = "P@ssw0rd123",
            FirstName = "Tenant",
            LastName = "Admin",
            TenantName = "Acme Corp"
        };

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var userId = result.Value!.Id;

        // TenantAdmin là vai trò quản trị tổ chức (Governance), không tác nghiệp file cá nhân,
        // do đó không khởi tạo UserStorageQuota (giữ database sạch sẽ).
        var quota = await context.UserStorageQuotas.FirstOrDefaultAsync(q => q.UserId == userId);
        quota.Should().BeNull();

        var histories = await context.QuotaHistories.Where(h => h.AccountId == userId).ToListAsync();
        histories.Should().BeEmpty();
    }
}
