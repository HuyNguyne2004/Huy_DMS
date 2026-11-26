using CloudDms.Auth.Application.Common.Models;
namespace CloudDms.Auth.API.Security;
public sealed class RefreshCookieWriter
{
    public const string Name = "__Secure-cloud-dms-refresh";
    private static CookieOptions Options(DateTimeOffset? expires = null) => new()
    { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, Path = "/api/auth", Expires = expires, IsEssential = true };
    public void Write(HttpResponse response, SessionTokens tokens) => response.Cookies.Append(Name, tokens.RefreshToken, Options(tokens.SessionExpiresAt));
    public void Clear(HttpResponse response) => response.Cookies.Delete(Name, Options());
}
