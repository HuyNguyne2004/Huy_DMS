namespace CleanArchCqrs.API.Authentication;

public sealed class GatewayIdentityOptions
{
    public string[] TrustedRootPaths { get; set; } = [];
    public string[] KongCertificateFingerprints { get; set; } = [];
    public bool CheckRevocation { get; set; } = true;
    public string Issuer { get; set; } = string.Empty;
    public string Audience { get; set; } = string.Empty;
    public string Algorithm { get; set; } = string.Empty;
    /// <summary>Paths to PEM files (SPKI format) containing the RS256 public keys trusted for token signing.</summary>
    public string[] SigningKeyPaths { get; set; } = [];
}
