namespace CloudDms.Auth.Domain.Entities;

public sealed class ExternalIdentity
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string Issuer { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public DateTimeOffset VerifiedAt { get; set; }
}
