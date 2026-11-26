namespace CloudDms.Auth.Infrastructure.Security;
public static class AuthLoginScripts
{
    public static void Register(RedisOptions options)
    {
        using var source = typeof(AuthLoginScripts).Assembly.GetManifestResourceStream("CloudDms.Auth.Infrastructure.Security.Scripts.complete-login.lua")
            ?? throw new InvalidOperationException("Login security script is missing.");
        using var reader = new StreamReader(source); options.Scripts.Add("complete-login", reader.ReadToEnd());
    }
}
