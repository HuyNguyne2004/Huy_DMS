using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Commands.RetryFolderProvisioning;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Workers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace CleanArchCqrs.Tests.Quota.FolderProvisioning;

/// <summary>
/// T-35: worker retry đưa tài khoản Failed → Ready khi thử lại thành công; endpoint retry thủ công gọi cùng
/// service dùng chung và tự khoanh phạm vi người gọi.
/// </summary>
public class FolderProvisioningRetryTests : IDisposable
{
    private readonly FolderProvisioningTestFixture _f = new();

    public void Dispose() => _f.Dispose();

    private FolderProvisioningRetryWorker CreateWorker(IAccountFolderProvisioningService? service = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<AppDbContext>(_f.Context);
        services.AddSingleton<IApplicationDbContext>(_f.Context);
        services.AddSingleton(_f.StorageFactory.Object);
        services.AddSingleton<ILogger<AccountFolderProvisioningService>>(NullLogger<AccountFolderProvisioningService>.Instance);
        services.AddSingleton<IExternalFolderService>(_f.CreateExternalFolderService());
        if (service != null)
            services.AddSingleton(service);
        else
            services.AddScoped<IAccountFolderProvisioningService, AccountFolderProvisioningService>();

        var provider = services.BuildServiceProvider();
        return new FolderProvisioningRetryWorker(provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<FolderProvisioningRetryWorker>.Instance);
    }

    private async Task<ExternalFolder?> FindExternalFolder(ExternalFolderNodeKind kind, Guid nodeId) =>
        await _f.Context.ExternalFolders.AsNoTracking()
            .FirstOrDefaultAsync(r => r.NodeKind == kind && r.NodeId == nodeId);

    [Fact]
    public async Task Worker_FailedEmployee_RetrySucceeds_BecomesReady_WithExternalFolderRow()
    {
        var tenant = _f.SeedTenant("ACME", folderId: "tenant-folder");
        var department = _f.SeedDepartment(tenant, "IT", folderId: "dept-folder");
        var user = _f.SeedUser(tenant, department, _f.EmployeeRole, UserProvisioningState.Failed);
        _f.Storage.Setup(s => s.CreateFolderAsync(It.Is<string>(n => n.StartsWith("ACME-IT-")), "dept-folder", It.IsAny<CancellationToken>()))
            .ReturnsAsync("user-root-folder");

        await CreateWorker().ProcessFailedAccountsAsync(CancellationToken.None);

        var reloaded = await _f.Context.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id);
        reloaded.ProvisioningState.Should().Be(UserProvisioningState.Ready);
        var row = await FindExternalFolder(ExternalFolderNodeKind.UserRoot, user.Id);
        row.Should().NotBeNull();
        row!.ExternalFolderId.Should().Be("user-root-folder");
    }

    [Fact]
    public async Task Worker_RetryFailsAgain_StaysFailed_NoException()
    {
        var tenant = _f.SeedTenant("ACME", folderId: "tenant-folder");
        var department = _f.SeedDepartment(tenant, "IT", folderId: "dept-folder");
        var user = _f.SeedUser(tenant, department, _f.EmployeeRole, UserProvisioningState.Failed);
        _f.Storage.Setup(s => s.CreateFolderAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("still down"));

        var act = () => CreateWorker().ProcessFailedAccountsAsync(CancellationToken.None);

        await act.Should().NotThrowAsync();
        var reloaded = await _f.Context.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id);
        reloaded.ProvisioningState.Should().Be(UserProvisioningState.Failed);
        reloaded.UpdatedAt.Should().NotBeNull("lần thử lỗi đẩy tài khoản xuống cuối hàng đợi");
    }

    [Fact]
    public async Task Worker_OnlyProcessesFailedAccounts_AtMost20PerRound()
    {
        var tenant = _f.SeedTenant("ACME", folderId: "tenant-folder");
        var department = _f.SeedDepartment(tenant, "IT", folderId: "dept-folder");
        for (var i = 0; i < 25; i++) _f.SeedUser(tenant, department, _f.EmployeeRole, UserProvisioningState.Failed);
        var readyUser = _f.SeedUser(tenant, department, _f.EmployeeRole, UserProvisioningState.Ready);
        var service = new Mock<IAccountFolderProvisioningService>();

        await CreateWorker(service.Object).ProcessFailedAccountsAsync(CancellationToken.None);

        service.Verify(s => s.ProvisionAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Exactly(20));
        service.Verify(s => s.ProvisionAsync(readyUser.Id, It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---------------- Endpoint retry thủ công (RetryFolderProvisioningCommandHandler) ----------------

    private RetryFolderProvisioningCommandHandler CreateRetryHandler(Mock<ICurrentUserService> currentUser) =>
        new(_f.Context, currentUser.Object, _f.CreateService());

    private static Mock<ICurrentUserService> Caller(string role, Guid? tenantId = null, Guid? departmentId = null)
    {
        var mock = new Mock<ICurrentUserService>();
        mock.Setup(c => c.Role).Returns(role);
        mock.Setup(c => c.UserId).Returns(Guid.NewGuid());
        mock.Setup(c => c.TenantId).Returns(tenantId);
        mock.Setup(c => c.DepartmentId).Returns(departmentId);
        return mock;
    }

    [Fact]
    public async Task ManualRetry_TenantAdminOfSameTenant_FailedUserBecomesReady()
    {
        var tenant = _f.SeedTenant("ACME", folderId: "tenant-folder");
        var department = _f.SeedDepartment(tenant, "IT", folderId: "dept-folder");
        var user = _f.SeedUser(tenant, department, _f.EmployeeRole, UserProvisioningState.Failed);
        _f.Storage.Setup(s => s.CreateFolderAsync(It.IsAny<string>(), "dept-folder", It.IsAny<CancellationToken>()))
            .ReturnsAsync("user-root-folder");

        var result = await CreateRetryHandler(Caller("TenantAdmin", tenant.Id))
            .Handle(new RetryFolderProvisioningCommand(user.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Outcome.Should().Be("Ready");
        result.Value.ProvisioningState.Should().Be("Ready");
        var row = await FindExternalFolder(ExternalFolderNodeKind.UserRoot, user.Id);
        row.Should().NotBeNull();
        row!.ExternalFolderId.Should().Be("user-root-folder");
    }

    [Fact]
    public async Task ManualRetry_StorageStillFails_ReturnsFailure_StaysFailed()
    {
        var tenant = _f.SeedTenant("ACME", folderId: "tenant-folder");
        var department = _f.SeedDepartment(tenant, "IT", folderId: "dept-folder");
        var user = _f.SeedUser(tenant, department, _f.EmployeeRole, UserProvisioningState.Failed);
        _f.Storage.Setup(s => s.CreateFolderAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("down"));

        var result = await CreateRetryHandler(Caller("SystemAdmin"))
            .Handle(new RetryFolderProvisioningCommand(user.Id), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        (await _f.Context.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id))
            .ProvisioningState.Should().Be(UserProvisioningState.Failed);
    }

    [Fact]
    public async Task ManualRetry_TenantAdminOfOtherTenant_NotFound_StorageNotCalled()
    {
        var tenant = _f.SeedTenant("ACME", folderId: "tenant-folder");
        var department = _f.SeedDepartment(tenant, "IT", folderId: "dept-folder");
        var user = _f.SeedUser(tenant, department, _f.EmployeeRole, UserProvisioningState.Failed);

        var result = await CreateRetryHandler(Caller("TenantAdmin", Guid.NewGuid()))
            .Handle(new RetryFolderProvisioningCommand(user.Id), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        _f.StorageFactory.Verify(f => f.CreateService(It.IsAny<CleanArchCqrs.Domain.Entities.StorageProvider>()), Times.Never);
    }

    [Fact]
    public async Task ManualRetry_DepartmentAdminOfOtherDepartment_NotFound()
    {
        var tenant = _f.SeedTenant("ACME", folderId: "tenant-folder");
        var it = _f.SeedDepartment(tenant, "IT", folderId: "dept-folder");
        var hr = _f.SeedDepartment(tenant, "HR", folderId: "hr-folder");
        var user = _f.SeedUser(tenant, it, _f.EmployeeRole, UserProvisioningState.Failed);

        var result = await CreateRetryHandler(Caller("DepartmentAdmin", tenant.Id, hr.Id))
            .Handle(new RetryFolderProvisioningCommand(user.Id), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        _f.StorageFactory.Verify(f => f.CreateService(It.IsAny<CleanArchCqrs.Domain.Entities.StorageProvider>()), Times.Never);
    }
}
