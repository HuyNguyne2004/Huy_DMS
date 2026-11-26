        using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using Microsoft.Extensions.Configuration;

namespace CleanArchCqrs.Infrastructure.Security;

// Independent HTTP wire: Auth never references the DMS assemblies or its local epoch.
public sealed class HttpAuthSecurityRecoveryParticipant : IAuthSecurityRecoveryParticipant, IDisposable
{
    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private readonly TimeSpan _heartbeat;
    private readonly List<X509Certificate2> _certificates = [];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public HttpAuthSecurityRecoveryParticipant(Uri endpoint, X509Certificate2 clientCertificate, IReadOnlyList<X509Certificate2> roots, bool checkRevocation = true)
    {
        _http = CreateMtlsClient(endpoint, clientCertificate, roots, checkRevocation);
        _time = TimeProvider.System; _heartbeat = TimeSpan.FromSeconds(30);
    }
    public HttpAuthSecurityRecoveryParticipant(HttpClient client, TimeProvider? time = null, TimeSpan? heartbeat = null)
    {
        if (client.BaseAddress?.Scheme != Uri.UriSchemeHttps) throw new ArgumentException("Auth recovery requires HTTPS.");
        _http = client; _time = time ?? TimeProvider.System; _heartbeat = heartbeat ?? TimeSpan.FromSeconds(30);
        if (_heartbeat <= TimeSpan.Zero || _heartbeat > TimeSpan.FromSeconds(60)) throw new ArgumentException("Invalid recovery heartbeat.");
    }
    public static HttpClient CreateMtlsClient(Uri endpoint, X509Certificate2 clientCertificate, IReadOnlyList<X509Certificate2> roots, bool checkRevocation = true)
    {
        if (endpoint.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(endpoint.UserInfo) || roots.Count == 0 || !clientCertificate.HasPrivateKey)
            throw new ArgumentException("Auth recovery mTLS configuration is required.");
        var handler = new HttpClientHandler { AllowAutoRedirect = false, CheckCertificateRevocationList = checkRevocation };
        handler.ClientCertificates.Add(clientCertificate);
        handler.ServerCertificateCustomValidationCallback = (_, certificate, _, errors) =>
        {
            if (certificate is null || (errors & (SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateNotAvailable)) != 0) return false;
            using var chain = new X509Chain(); chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            foreach (var root in roots) chain.ChainPolicy.CustomTrustStore.Add(root);
            chain.ChainPolicy.RevocationMode = checkRevocation ? X509RevocationMode.Online : X509RevocationMode.NoCheck;
            chain.ChainPolicy.RevocationFlag = X509RevocationFlag.ExcludeRoot; chain.ChainPolicy.UrlRetrievalTimeout = TimeSpan.FromSeconds(2);
            chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
            try { return chain.Build(certificate); } catch (CryptographicException) { return false; }
        };
        return new HttpClient(handler) { BaseAddress = endpoint, Timeout = Timeout.InfiniteTimeSpan };
    }
    public static HttpAuthSecurityRecoveryParticipant FromConfiguration(IConfiguration configuration)
    {
        var endpoint = new Uri(configuration["AuthService:BaseUrl"] ?? "https://localhost:7443");
        var path = configuration["AuthService:ClientCertificatePath"] ?? throw new ArgumentException("Auth service client certificate path is required.");
        var client = new X509Certificate2(path, configuration["AuthService:ClientCertificatePassword"]);
        var roots = (configuration.GetSection("AuthService:TrustedRootPaths").Get<string[]>() ?? []).Select(x => new X509Certificate2(x)).ToArray();
        var checkRevocation = configuration.GetValue<bool?>("AuthService:CheckRevocation") ?? true;
        try
        {
            var participant = new HttpAuthSecurityRecoveryParticipant(endpoint, client, roots, checkRevocation);
            participant._certificates.Add(client); participant._certificates.AddRange(roots); return participant;
        }
        catch { client.Dispose(); foreach (var root in roots) root.Dispose(); throw; }
    }
    public Task<IAuthSecurityRecoveryLease> PrepareAsync(SecurityRecoveryRequest request, CancellationToken ct)
        => BeginAsync("prepare", request, request, ct);
    public Task<IAuthSecurityRecoveryLease> VerifyExistingAsync(SecurityRecoveryRequest request, string authWatermark, CancellationToken ct)
        => BeginAsync("verify", new { request, authWatermark }, request, ct);
    private async Task<IAuthSecurityRecoveryLease> BeginAsync(string method, object body, SecurityRecoveryRequest request, CancellationToken ct)
    {
        var ack = await SendAsync("internal/security-recovery/" + method, body, TimeSpan.FromMinutes(4), ct);
        ValidateAck(ack, request); return new Lease(this, request, ack);
    }
    private async Task<AuthSecurityRecoveryAcknowledgement> SendAsync(string path, object? body, TimeSpan timeout, CancellationToken ct, bool ack = true)
    {
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct); bounded.CancelAfter(timeout);
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, path);
            if (body is not null) message.Content = JsonContent.Create(body, options: Json);
            using var response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, bounded.Token);
            if (!response.IsSuccessStatusCode)
            {
                var err = await response.Content.ReadAsStringAsync(bounded.Token);
                throw new SecurityUnavailableException($"HTTP {(int)response.StatusCode}: {err}");
            }
            if (!ack) return new("", "", "");
            await using var stream = await response.Content.ReadAsStreamAsync(bounded.Token);
            var bytes = new byte[4097]; var count = 0;
            while (count < bytes.Length)
            {
                var read = await stream.ReadAsync(bytes.AsMemory(count), bounded.Token); if (read == 0) break; count += read;
            }
            if (count > 4096) throw new SecurityUnavailableException();
            return JsonSerializer.Deserialize<AuthSecurityRecoveryAcknowledgement>(bytes.AsSpan(0, count), Json) ?? throw new SecurityUnavailableException();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or OperationCanceledException)
        { throw new SecurityUnavailableException(); }
    }
    private static void ValidateAck(AuthSecurityRecoveryAcknowledgement ack, SecurityRecoveryRequest request)
    {
        if (ack.Generation != request.Generation || ack.ServerRunId != request.Runtime.ServerRunId || string.IsNullOrWhiteSpace(ack.DurableWatermark)
            || !Guid.TryParseExact(ack.LeaseId, "N", out var id) || id.ToString("N") != ack.LeaseId || ack.ExpiresAt == default)
            throw new SecurityUnavailableException();
    }
    private sealed class Lease : IAuthSecurityRecoveryLease
    {
        private readonly HttpAuthSecurityRecoveryParticipant _owner;
        private readonly SecurityRecoveryRequest _request;
        private readonly CancellationTokenSource _stop = new();
        private readonly SemaphoreSlim _mutex = new(1);
        private readonly Task _renewals;
        private bool _healthy = true;
        private bool _ended;
        public AuthSecurityRecoveryAcknowledgement Acknowledgement { get; private set; }
        public Lease(HttpAuthSecurityRecoveryParticipant owner, SecurityRecoveryRequest request, AuthSecurityRecoveryAcknowledgement ack)
        { _owner = owner; _request = request; Acknowledgement = ack; _renewals = RenewLoopAsync(); }
        public async Task ApproveAsync(CancellationToken ct)
        {
            await _mutex.WaitAsync(ct);
            try { if (!_healthy || _ended) throw new SecurityUnavailableException(); await ControlAsync("approve", TimeSpan.FromSeconds(20), ct); }
            catch { _healthy = false; throw; }
            finally { _mutex.Release(); }
        }
        public async Task AbortAsync(CancellationToken ct)
        {
            await _mutex.WaitAsync(ct);
            try { _healthy = false; if (!_ended) await ControlAsync("abort", TimeSpan.FromSeconds(5), ct); }
            finally { _mutex.Release(); }
        }
        private async Task RenewLoopAsync()
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    await Task.Delay(_owner._heartbeat, _owner._time, _stop.Token); await _mutex.WaitAsync(_stop.Token);
                    try
                    {
                        if (!_healthy || _ended) return;
                        var renewed = await _owner.SendAsync(Path("renew"), null, TimeSpan.FromSeconds(5), _stop.Token);
                        ValidateAck(renewed, _request);
                        if (renewed.LeaseId != Acknowledgement.LeaseId || renewed.DurableWatermark != Acknowledgement.DurableWatermark) throw new SecurityUnavailableException();
                        Acknowledgement = renewed;
                    }
                    finally { _mutex.Release(); }
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch
            {
                _healthy = false;
                try { await ControlAsync("abort", TimeSpan.FromSeconds(5), CancellationToken.None); } catch { }
            }
        }
        private string Path(string method) => "internal/security-recovery/" + Acknowledgement.LeaseId + "/" + method;
        private Task ControlAsync(string method, TimeSpan timeout, CancellationToken ct) => _owner.SendAsync(Path(method), null, timeout, ct, false);
        public async ValueTask DisposeAsync()
        {
            _stop.Cancel(); await _renewals; await _mutex.WaitAsync();
            try
            {
                if (_ended) return; _ended = true;
                await ControlAsync(_healthy ? "dispose" : "abort", TimeSpan.FromSeconds(5), CancellationToken.None);
            }
            finally { _mutex.Release(); _stop.Dispose(); }
        }
    }
    public void Dispose() { _http.Dispose(); foreach (var certificate in _certificates) certificate.Dispose(); }
}
