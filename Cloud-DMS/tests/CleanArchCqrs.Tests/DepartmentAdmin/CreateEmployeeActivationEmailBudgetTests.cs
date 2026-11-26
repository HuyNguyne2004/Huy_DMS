using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.CreateEmployee;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.DepartmentAdmin;

/// <summary>
/// Email kích hoạt là bước cuối, sau cả I/O tới provider lưu trữ. Nếu nó dùng chung deadline 10s
/// của handler thì mọi chậm trễ phía trước làm token hết hạn trước khi gửi → MailKit ném ngay,
/// handler chỉ log warning → lời mời mất âm thầm trong khi admin được báo "đã gửi email".
/// Token đưa cho email service phải là ngân sách riêng, không phải deadline dùng chung.
/// </summary>
public class CreateEmployeeActivationEmailBudgetTests
{
    private static Department SeedDepartment(Infrastructure.Persistence.AppDbContext context)
    {
        var tenant = new Tenant(Guid.NewGuid(), "Acme Corp", "ACME", 20L * 1024 * 1024 * 1024);
        context.Tenants.Add(tenant);
        context.Roles.Add(new Role(Guid.NewGuid(), "Employee", "Nhân viên"));
        var department = new Department
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Name = "Kỹ thuật",
            Code = "TECH",
            QuotaBytes = 5L * 1024 * 1024 * 1024,
            IsActive = true
        };
        context.Departments.Add(department);
        context.SaveChanges();
        return department;
    }

    [Fact]
    public async Task Handle_ActivationEmail_GetsItsOwnBudgetNotTheSharedDeadline()
    {
        using var context = TestDbContextFactory.Create();
        var department = SeedDepartment(context);
        const long Quota = 1L * 1024 * 1024 * 1024;

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.Role).Returns("SystemAdmin");
        currentUser.Setup(x => x.UserId).Returns(Guid.NewGuid());

        CancellationToken emailToken = default;
        var emailCalled = false;
        var email = new Mock<IEmailService>();
        email.Setup(x => x.SendUserActivationEmailAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, string, CancellationToken>((_, _, _, token) =>
            {
                emailToken = token; emailCalled = true;
            })
            .Returns(Task.CompletedTask);

        CancellationToken quotaToken = default;
        var quota = new Mock<IQuotaAllocationService>();
        quota.Setup(x => x.SetTotalAsync(It.IsAny<QuotaOwnerKind>(), It.IsAny<Guid>(), It.IsAny<long>(),
                It.IsAny<CancellationToken>()))
            .Callback<QuotaOwnerKind, Guid, long, CancellationToken>((_, _, _, token) => quotaToken = token)
            .ReturnsAsync(new QuotaAllocationChange(0, Quota, Array.Empty<Guid>()));

        var handler = new CreateEmployeeCommandHandler(
            context,
            email.Object,
            currentUser.Object,
            Mock.Of<Application.Features.Quota.Services.IAccountFolderProvisioningService>(),
            quota.Object,
            Mock.Of<Application.Features.Departments.Services.IDepartmentAuthority>(),
            Mock.Of<Microsoft.Extensions.Logging.ILogger<CreateEmployeeCommandHandler>>());

        var result = await handler.Handle(new CreateEmployeeCommand
        {
            DepartmentId = department.Id,
            Email = "employee@acme.com",
            FirstName = "Emp",
            LastName = "One",
            StorageQuotaBytes = Quota
        }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        emailCalled.Should().BeTrue("phải cố gửi email kích hoạt");
        emailToken.Should().NotBe(quotaToken,
            "email phải nhận ngân sách riêng, không dùng chung deadline đã bị các bước trước làm cạn");
    }
}
