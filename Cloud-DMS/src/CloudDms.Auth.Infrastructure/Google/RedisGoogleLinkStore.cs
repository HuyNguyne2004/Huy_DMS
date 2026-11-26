using System.Text.Json;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
using CloudDms.Auth.Infrastructure.Security;
namespace CloudDms.Auth.Infrastructure.Google;
public sealed class RedisGoogleLinkStore(ISecurityRedis redis) : IGoogleLinkStore
{
    public Task SaveStateAsync(string state, GoogleLoginState value, CancellationToken ct) => ExecuteAsync("state", state, "put", JsonSerializer.Serialize(value), "", ct);
    public async Task<GoogleLoginState> ConsumeStateAsync(string state, string correlation, CancellationToken ct)
    {
        if (!Valid(correlation)) throw new InvalidLoginException();
        var raw = await ExecuteAsync("state", state, "consume", "", correlation, ct);
        return Deserialize<GoogleLoginState>(raw);
    }
    private async Task<string> ExecuteAsync(string kind, string id, string mode, string data, string proof, CancellationToken ct)
    {
        if (!Valid(id)) throw new InvalidLoginException();
        var raw = await redis.ExecuteAsync("google-link", ["auth:google:" + kind + ":" + id], [kind, mode, data, proof], ct);
        if (raw == "invalid") throw new InvalidLoginException();
        if (raw.StartsWith("wait:") && int.TryParse(raw[5..], out var retry)) throw new LoginLockedException(retry);
        if (mode == "put" && raw != "ok") throw new SecurityUnavailableException();
        return raw;
    }
    private static bool Valid(string value) => value is { Length: 43 } && value.All(x => char.IsAsciiLetterOrDigit(x) || x is '-' or '_');
    private static T Deserialize<T>(string raw)
    {
        try
        {
            var value = JsonSerializer.Deserialize<T>(raw) ?? throw new SecurityUnavailableException();
            if (value is GoogleLoginState state && (!Valid(state.Correlation) || !Valid(state.Verifier) || !Valid(state.Nonce))) throw new SecurityUnavailableException();
            return value;
        }
        catch (JsonException) { throw new SecurityUnavailableException(); }
    }
}
public static class GoogleLinkScripts
{
    public static void Register(RedisOptions options)
    {
        using var stream = typeof(GoogleLinkScripts).Assembly.GetManifestResourceStream("CloudDms.Auth.Infrastructure.Security.Scripts.google-link.lua") ?? throw new InvalidOperationException("Google script missing.");
        using var reader = new StreamReader(stream); options.Scripts.Add("google-link", reader.ReadToEnd());
    }
}
