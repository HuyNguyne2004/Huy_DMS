using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Infrastructure.Persistence;
using CloudDms.Auth.Infrastructure.Security;
using CloudDms.Auth.Infrastructure.Services;
using CloudDms.Auth.Infrastructure.Workers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using CloudDms.Auth.Infrastructure.Google;
namespace CloudDms.Auth.Infrastructure;
public static class DependencyInjection
{
    public static IServiceCollection AddAuthInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connection = configuration.GetConnectionString("Auth");
        if (string.IsNullOrWhiteSpace(connection)) throw new ArgumentException("Auth database configuration is required.");
        var redisConnection = configuration["SecurityRedis:ConnectionString"];
        if (string.IsNullOrWhiteSpace(redisConnection)) throw new ArgumentException("Auth security Redis configuration is required.");
        var redis = ConfigurationOptions.Parse(redisConnection);
        if (!redis.Ssl || string.IsNullOrWhiteSpace(redis.User) || string.IsNullOrWhiteSpace(redis.Password))
            throw new ArgumentException("Security Redis requires TLS and ACL credentials.");
        var workFactor = configuration.GetValue<int?>("Passwords:BCryptWorkFactor") ?? throw new ArgumentException("Password hashing configuration is required.");
        var hasher = new BCryptPasswordHasher(workFactor);
        services.AddDbContext<AuthDbContext>(options => options.UseMySql(connection, new MySqlServerVersion(new Version(8, 0, 36))));
        services.AddScoped<IAuthDbContext>(provider => provider.GetRequiredService<AuthDbContext>());
        services.AddSingleton<IPasswordHasher>(hasher);
        services.AddSingleton<ICredentialMutationKey>(_ => new CredentialMutationKey(configuration["Passwords:MutationKeySecret"]
            ?? throw new ArgumentException("Credential mutation HMAC configuration is required.")));
        services.AddSingleton(new CloudDms.Auth.Application.Common.Models.LoginPasswordPolicy(hasher.Hash(Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)))));
        services.AddSingleton<ILoginEmailKey>(new LoginEmailKey(configuration["Passwords:LoginKeySecret"] ?? throw new ArgumentException("Login key secret configuration is required.")));
        var redisOptions = new RedisOptions { Configuration = redis };
        AuthSessionScripts.Register(redisOptions);
        AuthIdentityScripts.Register(redisOptions);
        RedisProvisioningReadiness.Register(redisOptions);
        AuthRecoveryScripts.Register(redisOptions);
        AuthLoginScripts.Register(redisOptions);
        GoogleLinkScripts.Register(redisOptions);
        services.AddSingleton(redisOptions);
        services.AddSingleton<RedisSecurityClient>();
        services.AddSingleton<ISecurityRedis>(provider => provider.GetRequiredService<RedisSecurityClient>());
        services.AddSingleton<ISecurityRedisMaintenance>(provider => provider.GetRequiredService<RedisSecurityClient>());
        services.AddSingleton<ISecurityReadiness, RedisReadiness>();
        services.AddSingleton(TimeProvider.System);
        var tokenIssuer = new Rs256AccessTokenIssuer(new AccessTokenOptions(
            configuration["AccessTokens:Issuer"] ?? throw new ArgumentException("Access token issuer configuration is required."),
            configuration["AccessTokens:CredentialSelector"] ?? throw new ArgumentException("Access token credential selector configuration is required."),
            configuration["AccessTokens:PrivateKeyPem"] ?? throw new ArgumentException("Access token private key configuration is required.")));
        services.AddSingleton<IAccessTokenIssuer>(tokenIssuer);
        services.AddSingleton<IAccessTokenValidator>(tokenIssuer);
        services.AddScoped<ISessionStateStore, RedisSessionStateStore>();
        services.AddScoped<IAuthIdentityStateStore, RedisIdentityStateStore>();
        services.AddScoped<ILoginAttemptStore, RedisLoginAttemptStore>();
        if (!string.IsNullOrWhiteSpace(configuration["GoogleOidc:ClientId"]))
        {
            string Required(string key) => configuration[key] ?? throw new ArgumentException("Google authentication configuration is required.");
            var google = new GoogleOidcOptions(Required("GoogleOidc:ClientId"), Required("GoogleOidc:ClientSecret"), Required("GoogleOidc:RedirectUri"), Required("GoogleOidc:FrontendCallback"));
            google.Validate(); services.AddSingleton(google);
            services.AddSingleton<IGoogleOidcClient>(provider => new GoogleOidcClient(new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(10) }, google,
                provider.GetRequiredService<TimeProvider>(),
                provider.GetRequiredService<ILogger<GoogleOidcClient>>()));
            services.AddScoped<IGoogleLinkStore, RedisGoogleLinkStore>();
            var allowedDomains = configuration.GetSection("Google:AllowedDomains").Get<string[]>() ?? [];
            services.AddSingleton(new CloudDms.Auth.Application.Common.Models.GooglePolicyOptions { AllowedDomains = allowedDomains });
        }
        else
        {
            services.AddSingleton<IGoogleOidcClient, Google.DisabledGoogleOidcClient>();
            services.AddScoped<IGoogleLinkStore, RedisGoogleLinkStore>();
            services.AddSingleton(new CloudDms.Auth.Application.Common.Models.GooglePolicyOptions { AllowedDomains = [] });
        }
        services.AddSingleton<AuthSecurityRecoveryService>();
        services.AddSingleton<IAuthSecurityRecoveryService>(provider => provider.GetRequiredService<AuthSecurityRecoveryService>());
        services.AddScoped<IAuthSessionService, AuthSessionService>();
        services.AddScoped<IIdentityPublication, IdentityPublication>();
        services.AddScoped<IProvisioningReadiness, RedisProvisioningReadiness>();
        services.AddHostedService<AuthOutboxWorker>();
        services.AddHostedService<AuthSecurityRecoveryWorker>();
        return services;
    }
}
