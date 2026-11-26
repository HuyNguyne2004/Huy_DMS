using System.Reflection;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.DependencyInjection;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.AllocateDepartmentSharedQuota;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.AllocateUserStorageQuota;
using CleanArchCqrs.Application.Features.Quota.Commands.DecideQuotaRequest;
using CleanArchCqrs.Application.Features.TenantAdmin.Commands.AllocateDepartmentStorageQuota;
using CleanArchCqrs.Infrastructure.DependencyInjection;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CleanArchCqrs.Tests.Quota.FolderProvisioning;

/// <summary>
/// Với đăng ký DI production, các handler cấp/duyệt quota phải được dựng bằng constructor có
/// IAccountFolderProvisioningService (tham số optional — nếu DI chọn nhầm constructor thì folder không được tạo).
/// </summary>
public class QuotaChangeFolderProvisioningRegistrationTests
{
    [Theory]
    [InlineData(typeof(AllocateDepartmentStorageQuotaCommandHandler))]
    [InlineData(typeof(AllocateUserStorageQuotaCommandHandler))]
    [InlineData(typeof(AllocateDepartmentSharedQuotaCommandHandler))]
    [InlineData(typeof(DecideQuotaRequestCommandHandler))]
    public void ProductionRegistration_InjectsFolderProvisioning(Type handlerType)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = "Server=localhost;Database=unused;User ID=unused"
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddInfrastructureServices(configuration);
        services.AddApplicationServices();
        // Construction only: không kết nối DB thật.
        services.AddScoped<IApplicationDbContext>(_ => Mock.Of<IApplicationDbContext>());
        services.AddScoped<ICurrentUserService>(_ => Mock.Of<ICurrentUserService>());
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();

        var handlerInterface = handlerType.GetInterfaces()
            .Single(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(MediatR.IRequestHandler<,>));
        var handler = scope.ServiceProvider.GetRequiredService(handlerInterface);

        handler.Should().BeOfType(handlerType);
        handlerType.GetField("_folderProvisioning", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(handler).Should().NotBeNull();
    }
}
