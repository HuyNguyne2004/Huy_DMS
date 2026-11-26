using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
namespace CloudDms.Auth.API.Security;
public sealed class CsrfFilter(IAntiforgery antiforgery, BrowserOriginPolicy origins) : IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var origin = context.HttpContext.Request.Headers.Origin;
        if (origin.Count != 1 || !origins.Allows(origin[0])) { Reject(context); return; }
        try { await antiforgery.ValidateRequestAsync(context.HttpContext); }
        catch (AntiforgeryValidationException) { Reject(context); }
    }
    private static void Reject(AuthorizationFilterContext context) => context.Result = new ObjectResult(new { error = "request_rejected" }) { StatusCode = StatusCodes.Status403Forbidden };
}
public sealed class BrowserOriginPolicy
{
    private readonly HashSet<string> _origins;
    public BrowserOriginPolicy(IEnumerable<string> allowed)
    {
        _origins = new(StringComparer.OrdinalIgnoreCase);
        foreach (var origin in allowed)
        {
            if (!TryOrigin(origin, out var normalized)) throw new ArgumentException("Browser origins must be explicit HTTP(S) origins.");
            _origins.Add(normalized);
        }
        if (_origins.Count == 0) throw new ArgumentException("Browser origin configuration is required.");
    }
    public bool Allows(string? origin) => TryOrigin(origin, out var normalized) && _origins.Contains(normalized);
    private static bool TryOrigin(string? origin, out string normalized)
    {
        normalized = string.Empty;
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || (uri.Scheme != "https" && uri.Scheme != "http")
            || uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.UserInfo.Length != 0) return false;
        normalized = uri.GetLeftPart(UriPartial.Authority); return true;
    }
}
public static class BrowserSecurityRegistration
{
    public static IServiceCollection AddAuthBrowserSecurity(this IServiceCollection services, IEnumerable<string> origins)
    {
        services.AddSingleton(new BrowserOriginPolicy(origins)); services.AddSingleton<RefreshCookieWriter>(); services.AddScoped<CsrfFilter>();
        services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-CSRF-TOKEN"; options.Cookie.Name = "__Secure-cloud-dms-csrf"; options.Cookie.Path = "/api/auth";
            options.Cookie.HttpOnly = true; options.Cookie.SecurePolicy = CookieSecurePolicy.Always; options.Cookie.SameSite = SameSiteMode.Lax;
        });
        services.Configure<ApiBehaviorOptions>(options => options.InvalidModelStateResponseFactory = _ => new BadRequestObjectResult(new { error = "invalid_request" }));
        return services;
    }
}
