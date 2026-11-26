namespace CloudDms.Auth.Domain.Entities;

public sealed class AuthSession
{
    public Guid SessionId { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset AbsoluteExpiresAt { get; set; }
    public bool IsActive { get; set; }
    public long Version { get; set; }
    public long SessionGeneration { get; set; }
    public Guid? PendingOperationId { get; set; }
}
