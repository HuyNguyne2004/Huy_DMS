namespace CloudDms.Auth.Domain.Entities;

// Một dòng bền vững: mutation giữ khóa shared; recovery giữ khóa exclusive.
public sealed class AuthSecurityGuard
{
    public int Id { get; set; }
    public string? LeaseId { get; set; }
    public string? LeaseOwner { get; set; }
    public string? LeaseGeneration { get; set; }
    public string? LeaseRunId { get; set; }
    public DateTime? LeaseExpiresAt { get; set; }
}
