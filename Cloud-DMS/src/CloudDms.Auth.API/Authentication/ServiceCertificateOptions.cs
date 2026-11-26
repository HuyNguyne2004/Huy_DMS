namespace CloudDms.Auth.API.Authentication;
public sealed class ServiceCertificateOptions
{
    public string[] TrustedRootPaths { get; set; } = [];
    public Dictionary<string, string> AllowedClients { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool CheckRevocation { get; set; } = true;
    public string[] ProvisioningServices { get; set; } = ["dms"];
    public string[] RecoveryServices { get; set; } = [];
}
