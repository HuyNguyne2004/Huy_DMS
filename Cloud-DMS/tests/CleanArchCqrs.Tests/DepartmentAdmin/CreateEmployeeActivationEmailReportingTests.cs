using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.CreateEmployee;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.DepartmentAdmin;

/// <summary>
/// Gửi email kích hoạt là best-effort nên không được làm thất bại việc tạo tài khoản, nhưng
/// kết quả phải nói rõ email có đi hay không: token lời mời chỉ nằm trong email đó, nên nếu
/// báo "đã gửi" trong khi thực tế không gửi được thì admin không biết phải gửi lại.
/// </summary>
public class CreateEmployeeActivationEmailReportingTests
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

    private static CreateEmployeeCommandHandler Build(
        Infrastructure.Persistence.AppDbContext context, IEmailService email)
    {
        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.Role).Returns("SystemAdmin");
        currentUser.Setup(x => x.UserId).Returns(Guid.NewGuid());
        return new CreateEmployeeCommandHandler(
            context,
            email,
            currentUser.Object,
            Mock.Of<Application.Features.Quota.Services.IAccountFolderProvisioningService>(),
            Mock.Of<Application.Features.Quota.Allocation.IQuotaAllocationService>(),
            Mock.Of<Application.Features.Departments.Services.IDepartmentAuthority>(),
            Mock.Of<Microsoft.Extensions.Logging.ILogger<CreateEmployeeCommandHandler>>());
    }

    private static CreateEmployeeCommand Command(Guid departmentId, string mail) => new()
    {
        DepartmentId = departmentId,
        Email = mail,
        FirstName = "Emp",
        LastName = "One"
    };

    [Fact]
    public async Task Handle_EmailDelivered_ReportsActivationEmailSent()
    {
        using var context = TestDbContextFactory.Create();
        var department = SeedDepartment(context);

        var result = await Build(context, Mock.Of<IEmailService>())
            .Handle(Command(department.Id, "ok@acme.com"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.ActivationEmailSent.Should().BeTrue();
        result.Value!.User.Email.Should().Be("ok@acme.com");
    }

    [Fact]
    public async Task Handle_EmailFails_StillCreatesAccountButReportsNotSent()
    {
        using var context = TestDbContextFactory.Create();
        var department = SeedDepartment(context);

        var email = new Mock<IEmailService>();
        email.Setup(x => x.SendUserActivationEmailAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("SMTP down"));

        var result = await Build(context, email.Object)
            .Handle(Command(department.Id, "failed@acme.com"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue("tài khoản đã commit, không được báo thất bại");
        result.Value!.ActivationEmailSent.Should().BeFalse("admin cần biết để gửi lại lời mời");
    }
}
