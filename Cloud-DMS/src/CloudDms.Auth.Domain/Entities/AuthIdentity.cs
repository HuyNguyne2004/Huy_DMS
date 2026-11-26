namespace CloudDms.Auth.Domain.Entities;

public sealed class AuthIdentity
{
    public Guid UserId { get; set; }
    public string NormalizedEmail { get; set; } = string.Empty;
    public bool IsActive { get; set; }
    public long Version { get; set; }
    public long SessionGeneration { get; set; }
    public string? PasswordHash { get; set; }
    public DateTimeOffset? CredentialVerifiedAt { get; set; }
    public DateTimeOffset? InvitationAcceptedAt { get; set; }
    public bool Ready { get; set; }
    public Guid? PendingOperationId { get; set; }
}
