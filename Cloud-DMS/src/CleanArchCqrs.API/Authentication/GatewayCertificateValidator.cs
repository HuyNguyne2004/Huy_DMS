using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace CleanArchCqrs.API.Authentication;

public sealed class GatewayCertificateValidator : IDisposable
{
    private readonly X509Certificate2Collection _roots = [];
    private readonly GatewayIdentityOptions _options;

    public GatewayCertificateValidator(IOptions<GatewayIdentityOptions> options, IWebHostEnvironment? environment = null)
    {
        _options = options.Value;
        if (environment?.IsDevelopment() == true && _options.TrustedRootPaths.Length == 0 && _options.KongCertificateFingerprints.Length == 0)
        {
            return;
        }

        if (_options.TrustedRootPaths.Length == 0 || _options.KongCertificateFingerprints.Length == 0
            || _options.KongCertificateFingerprints.Any(value => value.Length != 64 || !value.All(Uri.IsHexDigit)))
            throw new ArgumentException("Kong certificate trust and pins are required.");
        try { foreach (var path in _options.TrustedRootPaths) _roots.Add(new X509Certificate2(path)); }
        catch { Dispose(); throw new ArgumentException("Kong certificate trust is invalid."); }
    }

    public bool Validate(X509Certificate2? certificate)
    {
        if (_options.TrustedRootPaths.Length == 0 && _options.KongCertificateFingerprints.Length == 0)
            return true;

        if (certificate is null
            || !_options.KongCertificateFingerprints.Contains(
                certificate.GetCertHashString(HashAlgorithmName.SHA256),
                StringComparer.OrdinalIgnoreCase)
            || certificate.NotBefore.ToUniversalTime() > DateTime.UtcNow
            || certificate.NotAfter.ToUniversalTime() <= DateTime.UtcNow
            || !certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>()
                .Any(ext => ext.EnhancedKeyUsages.Cast<Oid>()
                    .Any(oid => oid.Value == "1.3.6.1.5.5.7.3.2")))
            return false;

        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.AddRange(_roots);
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.2"));
        chain.ChainPolicy.RevocationMode = _options.CheckRevocation
            ? X509RevocationMode.Online
            : X509RevocationMode.NoCheck;
        chain.ChainPolicy.RevocationFlag = X509RevocationFlag.ExcludeRoot;
        chain.ChainPolicy.UrlRetrievalTimeout = TimeSpan.FromSeconds(2);
        try { return chain.Build(certificate); }
        catch (CryptographicException) { return false; }
    }

    public void Dispose()
    {
        foreach (var root in _roots) root.Dispose();
        _roots.Clear();
    }
}
