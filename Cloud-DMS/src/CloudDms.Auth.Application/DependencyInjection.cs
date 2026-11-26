using Microsoft.Extensions.DependencyInjection;
namespace CloudDms.Auth.Application;
public static class DependencyInjection
{
    public static IServiceCollection AddAuthApplication(this IServiceCollection services) => services.AddMediatR(options => options.RegisterServicesFromAssembly(typeof(DependencyInjection).Assembly));
}
