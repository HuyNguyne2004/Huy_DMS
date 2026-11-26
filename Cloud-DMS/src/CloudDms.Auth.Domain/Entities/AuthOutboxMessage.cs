namespace CloudDms.Auth.Domain.Entities;

public sealed class AuthOutboxMessage
{
    public Guid OperationId { get; set; }
    public Guid UserId { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string PayloadHash { get; set; } = string.Empty;
    public string Payload { get; set; } = string.Empty;
    public string Result { get; set; } = string.Empty;
    public long Version { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    public DateTimeOffset? ProjectionAppliedAt { get; set; }
}
