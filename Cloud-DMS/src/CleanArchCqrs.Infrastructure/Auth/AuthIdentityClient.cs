using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Infrastructure.Security;
using Microsoft.Extensions.Configuration;

namespace CleanArchCqrs.Infrastructure.Auth;

/// <summary>
/// HTTP client for the Auth service identity provisioning endpoints.
/// Uses mTLS for transport security.
/// </summary>
public sealed class AuthIdentityClient : IAuthIdentityClient, IDisposable
{
    private readonly HttpClient _http;
    private readonly List<X509Certificate2> _certificates = [];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public AuthIdentityClient(HttpClient http)
    {
        if (http.BaseAddress?.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("Auth identity client requires HTTPS.");
        _http = http;
    }

    public static AuthIdentityClient FromConfiguration(IConfiguration configuration)
    {
        var endpoint = new Uri(configuration["AuthService:BaseUrl"] ?? "https://localhost:7443");
        var certPath = configuration["AuthService:ClientCertificatePath"]
            ?? throw new ArgumentException("AuthService:ClientCertificatePath is required.");
        var certificate = new X509Certificate2(certPath, configuration["AuthService:ClientCertificatePassword"]);
        var roots = (configuration.GetSection("AuthService:TrustedRootPaths").Get<string[]>() ?? [])
            .Select(x => new X509Certificate2(x))
            .ToArray();
        try
        {
            var http = HttpAuthSecurityRecoveryParticipant.CreateMtlsClient(endpoint, certificate, roots,
                configuration.GetValue<bool?>("AuthService:CheckRevocation") ?? true);
            var client = new AuthIdentityClient(http);
            client._certificates.Add(certificate);
            client._certificates.AddRange(roots);
            return client;
        }
        catch
        {
            certificate.Dispose();
            foreach (var root in roots) root.Dispose();
            throw;
        }
    }

    public Task ProvisionAsync(Guid operationId, Guid userId, string email, bool active, long version, CancellationToken ct, PendingInvitation? invitation = null)
    {
        var body = new
        {
            operationId,
            userId,
            normalizedEmail = email.Trim().ToUpperInvariant(),
            isActive = active,
            version,
            invitation = invitation is null ? null : (object)new
            {
                id = invitation.Id,
                tokenHash = invitation.TokenHash,
                type = invitation.Type,
                expiresAt = invitation.ExpiresAt
            }
        };
        return MutateAsync("provision", body, operationId, userId, ct);
    }

    public Task ResetPasswordAsync(Guid operationId, Guid userId, string newPassword, CancellationToken ct)
        => MutateAsync("reset-password", new { operationId, userId, newPassword }, operationId, userId, ct);

    private async Task MutateAsync(string path, object body, Guid operationId, Guid userId, CancellationToken ct)
    {
        try
        {
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
            bounded.CancelAfter(TimeSpan.FromSeconds(10));
            using var request = new HttpRequestMessage(HttpMethod.Post, "internal/identities/" + path)
            {
                Content = JsonContent.Create(body, options: Json)
            };
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, bounded.Token);
            // HTTP 409 is NOT idempotent replay — it means the payload conflicts with stored state
            // (different isActive/email, or email owned by another user). Treat it as a permanent failure
            // so the outbox row is not marked published and an alert can fire.
            if (response.StatusCode == HttpStatusCode.Conflict)
                throw new InvalidOperationException($"Auth service rejected identity mutation with Conflict for operation {operationId}.");
            if (!response.IsSuccessStatusCode) throw new SecurityUnavailableException();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (SecurityUnavailableException) { throw; }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
        {
            // transient — fall through to IsApplied check
        }

        if (!await IsAppliedAsync(operationId, userId, ct))
            throw new SecurityUnavailableException();
    }

    public async Task<bool> IsAppliedAsync(Guid operationId, Guid userId, CancellationToken ct)
    {
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bounded.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"internal/identities/operations/{operationId:D}?userId={userId:D}");
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, bounded.Token);
            if (response.StatusCode == HttpStatusCode.NotFound) return false;
            if (!response.IsSuccessStatusCode) throw new SecurityUnavailableException();

            await using var stream = await response.Content.ReadAsStreamAsync(bounded.Token);
            var buffer = new byte[4097];
            var count = 0;
            while (count < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(count), bounded.Token);
                if (read == 0) break;
                count += read;
            }
            if (count > 4096) throw new SecurityUnavailableException();
            var status = JsonSerializer.Deserialize<OperationStatus>(buffer.AsSpan(0, count), Json);
            if (status is null || status.OperationId != operationId || status.UserId != userId || status.Applied is null)
                throw new SecurityUnavailableException();
            return status.Applied.Value;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or OperationCanceledException)
        {
            throw new SecurityUnavailableException();
        }
    }

    public async Task<bool> IsActivatedAsync(Guid userId, CancellationToken ct)
    {
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bounded.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"internal/identities/{userId:D}/activation");
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, bounded.Token);
            if (!response.IsSuccessStatusCode) throw new SecurityUnavailableException();

            var state = await response.Content.ReadFromJsonAsync<ActivationState>(Json, bounded.Token);
            if (state is null || state.UserId != userId || state.Activated is null) throw new SecurityUnavailableException();
            return state.Activated.Value;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (SecurityUnavailableException) { throw; }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or OperationCanceledException)
        {
            throw new SecurityUnavailableException();
        }
    }

    public void Dispose()
    {
        _http.Dispose();
        foreach (var cert in _certificates) cert.Dispose();
    }

    private sealed record OperationStatus(Guid OperationId, Guid UserId, bool? Applied);
    private sealed record ActivationState(Guid UserId, bool? Exists, bool? Activated);
}

/// <summary>
/// Null implementation used when Auth service is not configured (dev/test environments).
/// </summary>
internal sealed class MissingAuthIdentityClient : IAuthIdentityClient
{
    public Task ProvisionAsync(Guid operationId, Guid userId, string email, bool active, long version, CancellationToken ct, PendingInvitation? invitation = null)
        => throw new SecurityUnavailableException();

    public Task ResetPasswordAsync(Guid operationId, Guid userId, string newPassword, CancellationToken ct)
        => throw new SecurityUnavailableException();

    public Task<bool> IsAppliedAsync(Guid operationId, Guid userId, CancellationToken ct)
        => throw new SecurityUnavailableException();

    public Task<bool> IsActivatedAsync(Guid userId, CancellationToken ct)
        => throw new SecurityUnavailableException();
}
