using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
namespace CloudDms.Auth.API.Authentication;
public sealed class ServiceCertificateAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,
 ILoggerFactory logger, UrlEncoder encoder, ServiceCertificateValidator validator) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "ServiceCertificate";
    public const string PolicyName = "InternalService";
    public const string ProvisioningPolicy = "InternalProvisioning";
    public const string RecoveryPolicy = "InternalRecovery";
    public const string FingerprintClaim = "certificate_fingerprint";
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.IsHttps) return AuthenticateResult.Fail("Service certificate authentication requires HTTPS.");
        var certificate = await Context.Connection.GetClientCertificateAsync(Context.RequestAborted);
        var service = validator.Validate(certificate);
        if (service is null) return AuthenticateResult.Fail("Service certificate authentication failed.");
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, service), new Claim(ClaimTypes.Name, service),
            new Claim(FingerprintClaim, certificate!.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256))], SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }
}
public static class ServiceCertificateAuthenticationExtensions
{
    public static IServiceCollection AddServiceCertificateAuthentication(this IServiceCollection services)
    {
        services.AddSingleton<ServiceCertificateValidator>();
        services.AddAuthentication(ServiceCertificateAuthentication.SchemeName)
         .AddScheme<AuthenticationSchemeOptions, ServiceCertificateAuthentication>(ServiceCertificateAuthentication.SchemeName, _ => { });
        services.AddAuthorization(options =>
        {
            options.AddPolicy(ServiceCertificateAuthentication.PolicyName, policy => policy.AddAuthenticationSchemes(ServiceCertificateAuthentication.SchemeName).RequireAuthenticatedUser());
            options.AddPolicy(ServiceCertificateAuthentication.ProvisioningPolicy, policy => policy.AddAuthenticationSchemes(ServiceCertificateAuthentication.SchemeName)
                .RequireAuthenticatedUser().RequireAssertion(context => Allowed(context, false)));
            options.AddPolicy(ServiceCertificateAuthentication.RecoveryPolicy, policy => policy.AddAuthenticationSchemes(ServiceCertificateAuthentication.SchemeName)
                .RequireAuthenticatedUser().RequireAssertion(context => Allowed(context, true)));
        });
        return services;
    }
    private static bool Allowed(Microsoft.AspNetCore.Authorization.AuthorizationHandlerContext context, bool recovery)
    {
        if (context.Resource is not HttpContext http) return false;
        var settings = http.RequestServices.GetRequiredService<IOptions<ServiceCertificateOptions>>().Value;
        var service = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        return service is not null && (recovery ? settings.RecoveryServices : settings.ProvisioningServices).Contains(service, StringComparer.Ordinal);
    }
}
