using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CloudDms.Auth.API.Authentication;
using Microsoft.Extensions.Options;
using Xunit;
namespace AuthService.UnitTests;
public sealed class ServiceCertificateTests : IDisposable
{
    private readonly string _rootPath = Path.Combine(Path.GetTempPath(), "auth-ca-" + Guid.NewGuid().ToString("N") + ".cer");
    private readonly X509Certificate2 _root;
    private readonly RSA _rootKey = RSA.Create(2048);
    public ServiceCertificateTests()
    {
        var request = new CertificateRequest("CN=AuthTestRoot", _rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        _root = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-3), DateTimeOffset.UtcNow.AddDays(1));
        File.WriteAllBytes(_rootPath, _root.Export(X509ContentType.Cert));
    }
    private X509Certificate2 Leaf(bool clientEku = true, bool trusted = true, bool expired = false)
    {
        using var key = RSA.Create(2048); var request = new CertificateRequest("CN=dms", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid(clientEku ? "1.3.6.1.5.5.7.3.2" : "1.3.6.1.5.5.7.3.1") }, true));
        var start = DateTimeOffset.UtcNow.AddMinutes(-1); var end = DateTimeOffset.UtcNow.AddHours(1);
        if (expired) { start = DateTimeOffset.UtcNow.AddMinutes(-2); end = DateTimeOffset.UtcNow.AddSeconds(-1); }
        if (!trusted) return request.CreateSelfSigned(start, end);
        using var issued = request.Create(_root, start, end, RandomNumberGenerator.GetBytes(16)); return issued.CopyWithPrivateKey(key);
    }
    private ServiceCertificateValidator Validator(X509Certificate2 allowed) => new(Options.Create(new ServiceCertificateOptions
    {
        CheckRevocation = false,
        TrustedRootPaths = [_rootPath],
        AllowedClients = new Dictionary<string, string> { { allowed.GetCertHashString(HashAlgorithmName.SHA256), "dms" } }
    }));
    [Fact] public void ValidTrustedAllowlistedCertificateIsAccepted() { using var cert = Leaf(); using var validator = Validator(cert); Assert.Equal("dms", validator.Validate(cert)); }
    [Fact] public void CertificateWithoutAllowlistIsRejected() { using var allowed = Leaf(); using var other = Leaf(); using var validator = Validator(allowed); Assert.Null(validator.Validate(other)); }
    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public void InvalidEkuIssuerOrExpiryIsRejected(bool eku, bool trusted, bool expired) { using var cert = Leaf(eku, trusted, expired); using var validator = Validator(cert); Assert.Null(validator.Validate(cert)); }
    [Fact] public void MissingTrustConfigurationFailsClosed() => Assert.Throws<ArgumentException>(() => new ServiceCertificateValidator(Options.Create(new ServiceCertificateOptions())));
    public void Dispose() { _root.Dispose(); _rootKey.Dispose(); File.Delete(_rootPath); }
}
