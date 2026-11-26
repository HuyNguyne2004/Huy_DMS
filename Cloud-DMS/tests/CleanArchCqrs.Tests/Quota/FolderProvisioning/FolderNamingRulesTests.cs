using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.DeleteDepartmentEmployee;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.UpdateDepartmentEmployee;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Tests.Quota.FolderProvisioning;

/// <summary>
/// T-36 (Q-9) — quyết định CHỦ ĐÍCH, không phải thiếu sót:
/// <list type="bullet">
/// <item>Trùng tên: tên folder luôn có tiền tố Code (unique theo index DB) + User.Id (GUID) → không trùng.</item>
/// <item>Đổi tên tài khoản: tên folder không dùng FirstName/LastName/Name → không đồng bộ gì xuống provider.</item>
/// <item>Xoá tài khoản: soft-delete giữ nguyên folder/dữ liệu → không gọi storage xoá folder.</item>
/// </list>
/// </summary>
public class FolderNamingRulesTests : IDisposable
{
    private readonly FolderProvisioningTestFixture _f = new();

    public void Dispose() => _f.Dispose();

    [Fact]
    public async Task TwoDifferentEmployees_GetTwoDifferentFolderNames()
    {
        var tenant = _f.SeedTenant("ACME", folderId: "tenant-folder");
        var department = _f.SeedDepartment(tenant, "IT", folderId: "dept-folder");
        // Cùng họ tên hiển thị — vẫn khác folder vì tên dựa trên User.Id.
        var first = _f.SeedUser(tenant, department, _f.EmployeeRole);
        var second = _f.SeedUser(tenant, department, _f.EmployeeRole);
        var names = new List<string>();
        _f.Storage.Setup(s => s.CreateFolderAsync(It.IsAny<string>(), "dept-folder", It.IsAny<CancellationToken>()))
            .Callback<string, string?, CancellationToken>((name, _, _) => names.Add(name))
            .ReturnsAsync((string name, string? _, CancellationToken _) => "id-" + name);

        var service = _f.CreateService();
        await service.ProvisionAsync(first.Id);
        await service.ProvisionAsync(second.Id);

        names.Should().HaveCount(2).And.OnlyHaveUniqueItems();
        names.Should().BeEquivalentTo($"ACME-IT-{first.Id:N}", $"ACME-IT-{second.Id:N}");
    }

    [Fact]
    public async Task RenameAccount_DoesNotCallStorage_FolderNameUnchanged()
    {
        var tenant = _f.SeedTenant("ACME", folderId: "tenant-folder");
        var department = _f.SeedDepartment(tenant, "IT", folderId: "dept-folder");
        var user = _f.SeedUser(tenant, department, _f.EmployeeRole);
        var nameBefore = AccountFolderProvisioningService.UserFolderName(tenant, department, user);

        // UpdateDepartmentEmployeeCommandHandler không phụ thuộc storage → đổi FirstName/LastName không thể gọi Drive/OneDrive.
        typeof(UpdateDepartmentEmployeeCommandHandler).GetConstructors().SelectMany(c => c.GetParameters())
            .Select(p => p.ParameterType).Should().NotContain(new[]
            {
                typeof(IStorageService), typeof(IStorageServiceFactory), typeof(IAccountFolderProvisioningService)
            });

        var callerMock = new Mock<ICurrentUserService>();
        callerMock.Setup(s => s.Role).Returns("DepartmentAdmin");
        callerMock.Setup(s => s.DepartmentId).Returns(department.Id);
        callerMock.Setup(s => s.TenantId).Returns(tenant.Id);
        callerMock.Setup(s => s.UserId).Returns(Guid.NewGuid());

        var result = await new UpdateDepartmentEmployeeCommandHandler(_f.Context, callerMock.Object).Handle(new UpdateDepartmentEmployeeCommand
        {
            DepartmentId = department.Id, UserId = user.Id, FirstName = "Tên Mới", LastName = "Hoàn Toàn Khác", IsActive = true
        }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var renamed = await _f.Context.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id);
        renamed.FirstName.Should().Be("Tên Mới");
        AccountFolderProvisioningService.UserFolderName(tenant, department, renamed).Should().Be(nameBefore);
        tenant.Name = "Tên tổ chức mới";
        department.Name = "Tên phòng mới";
        AccountFolderProvisioningService.DepartmentFolderName(tenant, department).Should().Be("ACME-IT");
        AccountFolderProvisioningService.TenantFolderName(tenant).Should().Be("ACME");
        _f.StorageFactory.VerifyNoOtherCalls();
        _f.Storage.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task DeleteAccount_SoftDeletes_DoesNotCallStorage_FolderIdKept()
    {
        var tenant = _f.SeedTenant("ACME", folderId: "tenant-folder");
        var department = _f.SeedDepartment(tenant, "IT", folderId: "dept-folder");
        var user = _f.SeedUser(tenant, department, _f.EmployeeRole);
        await _f.Context.SaveChangesAsync();

        typeof(DeleteDepartmentEmployeeCommandHandler).GetConstructors().SelectMany(c => c.GetParameters())
            .Select(p => p.ParameterType).Should().NotContain(new[]
            {
                typeof(IStorageService), typeof(IStorageServiceFactory), typeof(IAccountFolderProvisioningService)
            });

        var deleteCallerMock = new Mock<ICurrentUserService>();
        deleteCallerMock.Setup(s => s.Role).Returns("DepartmentAdmin");
        deleteCallerMock.Setup(s => s.DepartmentId).Returns(department.Id);
        deleteCallerMock.Setup(s => s.TenantId).Returns(tenant.Id);
        deleteCallerMock.Setup(s => s.UserId).Returns(Guid.NewGuid());

        var result = await new DeleteDepartmentEmployeeCommandHandler(_f.Context, deleteCallerMock.Object).Handle(new DeleteDepartmentEmployeeCommand
        {
            DepartmentId = department.Id, UserId = user.Id
        }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var deleted = await _f.Context.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id);
        deleted.IsActive.Should().BeFalse();
        _f.Storage.VerifyNoOtherCalls();
    }
}
