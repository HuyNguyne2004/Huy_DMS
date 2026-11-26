using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Options;
namespace CloudDms.Auth.API.Authentication;
public sealed class ServiceCertificateValidator : IDisposable
{
    private readonly X509Certificate2Collection _roots = [];
    private readonly Dictionary<string, string> _clients;
    private readonly bool _checkRevocation;
    public ServiceCertificateValidator(IOptions<ServiceCertificateOptions> options)
    {
        var settings = options.Value;
        if (settings.TrustedRootPaths.Length == 0 || settings.AllowedClients.Count == 0)
            throw new ArgumentException("Service certificate trust and allowlist are required.");
        _clients = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in settings.AllowedClients)
        {
            if (pair.Key.Length != 64 || !pair.Key.All(Uri.IsHexDigit) || string.IsNullOrWhiteSpace(pair.Value))
                throw new ArgumentException("Service certificate allowlist must use SHA-256 fingerprints and service identifiers.");
            _clients.Add(pair.Key, pair.Value);
        }
        _checkRevocation = settings.CheckRevocation;
        try { foreach (var path in settings.TrustedRootPaths) _roots.Add(new X509Certificate2(path)); }
        catch { Dispose(); throw new ArgumentException("Service certificate trust configuration is invalid."); }
    }
    public string? Validate(X509Certificate2? certificate)
    {
        if (certificate is null || !_clients.TryGetValue(certificate.GetCertHashString(HashAlgorithmName.SHA256), out var service)) return null;
        var now = DateTime.UtcNow;
        if (certificate.NotBefore.ToUniversalTime() > now || certificate.NotAfter.ToUniversalTime() <= now) return null;
        if (!certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().Any(extension => extension.EnhancedKeyUsages.Cast<Oid>().Any(oid => oid.Value == "1.3.6.1.5.5.7.3.2"))) return null;
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.AddRange(_roots);
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.2"));
        chain.ChainPolicy.RevocationMode = _checkRevocation ? X509RevocationMode.Online : X509RevocationMode.NoCheck;
        chain.ChainPolicy.RevocationFlag = X509RevocationFlag.ExcludeRoot;
        chain.ChainPolicy.UrlRetrievalTimeout = TimeSpan.FromSeconds(2);
        chain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;
        try { return chain.Build(certificate) ? service : null; }
        catch (CryptographicException) { return null; }
    }
    public void Dispose() { foreach (var certificate in _roots) certificate.Dispose(); _roots.Clear(); }
}
