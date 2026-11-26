using System.Diagnostics;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.CreateEmployee;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.DepartmentAdmin;

/// <summary>
/// Tạo folder trên Drive là I/O ngoài, chạy sau khi transaction đã commit. Kong cắt request ở 10s,
/// nên bước này phải có ngân sách riêng ngắn hơn — hết ngân sách thì FolderProvisioningRetryWorker
/// làm nốt, chứ không được giữ response cho tới khi provider trả lời.
/// </summary>
public class CreateEmployeeFolderProvisioningBudgetTests
{
    private static readonly TimeSpan ProviderStall = TimeSpan.FromSeconds(5);

    private sealed class StallingFolderProvisioning : IAccountFolderProvisioningService
    {
        public bool WasCancelled { get; private set; }

        public async Task<FolderProvisioningOutcome> ProvisionAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            try
            {
                await Task.Delay(ProviderStall, cancellationToken);
                return FolderProvisioningOutcome.Ready;
            }
            catch (OperationCanceledException)
            {
                WasCancelled = true;
                return FolderProvisioningOutcome.Failed;
            }
        }

        public Task EnsureQuotaOwnerFoldersAsync(QuotaOwnerKind ownerKind, Guid ownerId, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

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
    public async Task Handle_StallingStorageProvider_StillRespondsAndLeavesFolderToRetryWorker()
    {
        using var context = TestDbContextFactory.Create();
        var department = SeedDepartment(context);

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.Role).Returns("SystemAdmin");
        currentUser.Setup(x => x.UserId).Returns(Guid.NewGuid());

        var provisioning = new StallingFolderProvisioning();
        var handler = new CreateEmployeeCommandHandler(
            context,
            Mock.Of<IEmailService>(),
            currentUser.Object,
            provisioning,
            Mock.Of<Application.Features.Quota.Allocation.IQuotaAllocationService>(),
            Mock.Of<Application.Features.Departments.Services.IDepartmentAuthority>(),
            Mock.Of<Microsoft.Extensions.Logging.ILogger<CreateEmployeeCommandHandler>>());

        var command = new CreateEmployeeCommand
        {
            DepartmentId = department.Id,
            Email = "employee@acme.com",
            FirstName = "Emp",
            LastName = "One",
            StorageQuotaBytes = 1L * 1024 * 1024 * 1024
        };

        var stopwatch = Stopwatch.StartNew();
        var result = await handler.Handle(command, CancellationToken.None);
        stopwatch.Stop();

        result.IsSuccess.Should().BeTrue();
        provisioning.WasCancelled.Should().BeTrue("bước tạo folder phải bị cắt khi hết ngân sách");
        stopwatch.Elapsed.Should().BeLessThan(ProviderStall,
            "response không được chờ provider trả lời, nếu không Kong sẽ trả 504");
    }
}
