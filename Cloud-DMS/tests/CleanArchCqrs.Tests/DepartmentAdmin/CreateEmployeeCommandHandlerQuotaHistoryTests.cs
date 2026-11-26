using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.CreateEmployee;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.DepartmentAdmin;

/// <summary>
/// T-31: kiểm tra CreateEmployeeCommandHandler ghi QuotaHistory (InitialGrant) khi cấp quota ban đầu > 0,
/// và KHÔNG ghi khi cấp 0.
/// </summary>
public class CreateEmployeeCommandHandlerQuotaHistoryTests
{
    private readonly Mock<IPasswordHasher> _passwordHasherMock = new();
    private readonly Mock<IEmailService> _emailServiceMock = new();
    private readonly Mock<ICurrentUserService> _currentUserServiceMock = new();

    public CreateEmployeeCommandHandlerQuotaHistoryTests()
    {
        _passwordHasherMock.Setup(p => p.HashPassword(It.IsAny<string>())).Returns("hashed");
    }

    private CreateEmployeeCommandHandler CreateHandler(Infrastructure.Persistence.AppDbContext context)
        => new(context, _emailServiceMock.Object, _currentUserServiceMock.Object,
            Mock.Of<CleanArchCqrs.Application.Features.Quota.Services.IAccountFolderProvisioningService>(),
            Mock.Of<CleanArchCqrs.Application.Features.Quota.Allocation.IQuotaAllocationService>(),
            Mock.Of<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>(),
            Mock.Of<Microsoft.Extensions.Logging.ILogger<CreateEmployeeCommandHandler>>());

    private static Department SeedDepartment(Infrastructure.Persistence.AppDbContext context, long quotaBytes)
    {
        var tenant = new Tenant(Guid.NewGuid(), "Acme Corp", "ACME", 20L * 1024 * 1024 * 1024);
        context.Tenants.Add(tenant);

        var role = new Role(Guid.NewGuid(), "Employee", "Nhân viên");
        context.Roles.Add(role);

        var department = new Department
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Name = "Kỹ thuật",
            Code = "TECH",
            QuotaBytes = quotaBytes,
            IsActive = true
        };
        context.Departments.Add(department);

        context.SaveChanges();
        return department;
    }

    [Fact]
    public async Task Handle_PositiveQuota_WritesInitialGrantQuotaHistory()
    {
        using var context = TestDbContextFactory.Create();
        var department = SeedDepartment(context, 5L * 1024 * 1024 * 1024);
        _currentUserServiceMock.Setup(x => x.Role).Returns("SystemAdmin");
        _currentUserServiceMock.Setup(x => x.UserId).Returns(Guid.NewGuid());

        var handler = CreateHandler(context);
        var command = new CreateEmployeeCommand
        {
            DepartmentId = department.Id,
            Email = "employee1@acme.com",
            FirstName = "Emp",
            LastName = "One",
            Password = "P@ssw0rd123",
            StorageQuotaBytes = 1L * 1024 * 1024 * 1024
        };

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var userId = result.Value!.User.Id;

        var histories = await context.QuotaHistories.Where(h => h.AccountId == userId).ToListAsync();
        histories.Should().ContainSingle();
        histories[0].QuotaRequestId.Should().BeNull();
        histories[0].EventType.Should().Be(QuotaHistoryEventType.InitialGrant);
        histories[0].OldQuotaBytes.Should().Be(0);
        histories[0].NewQuotaBytes.Should().Be(1L * 1024 * 1024 * 1024);
    }

    [Fact]
    public async Task Handle_ZeroQuota_DoesNotWriteQuotaHistory()
    {
        using var context = TestDbContextFactory.Create();
        var department = SeedDepartment(context, 5L * 1024 * 1024 * 1024);
        _currentUserServiceMock.Setup(x => x.Role).Returns("SystemAdmin");
        _currentUserServiceMock.Setup(x => x.UserId).Returns(Guid.NewGuid());

        var handler = CreateHandler(context);
        var command = new CreateEmployeeCommand
        {
            DepartmentId = department.Id,
            Email = "employee2@acme.com",
            FirstName = "Emp",
            LastName = "Two",
            Password = "P@ssw0rd123",
            StorageQuotaBytes = null
        };

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var userId = result.Value!.User.Id;

        var histories = await context.QuotaHistories.Where(h => h.AccountId == userId).ToListAsync();
        histories.Should().BeEmpty();
    }
}
