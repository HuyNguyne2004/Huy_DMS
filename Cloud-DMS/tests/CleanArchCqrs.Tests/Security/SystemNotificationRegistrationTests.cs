using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.DependencyInjection;
using CleanArchCqrs.Application.Features.Quota.Locking;
using CleanArchCqrs.Application.Features.SystemAdmin.Services;
using CleanArchCqrs.Infrastructure.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CleanArchCqrs.Tests.Security;

public class SystemNotificationRegistrationTests
{
    [Fact]
    public void QuotaAndStorageAlertConsumersCanBeConstructedUsingProductionRegistrations()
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
        // Construction only: never connect to a live database or send notifications.
        services.AddScoped<IApplicationDbContext>(_ => Mock.Of<IApplicationDbContext>());
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IQuotaLockMonitor>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IStorageProviderAlertMonitor>());
    }
}
