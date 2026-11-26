namespace CloudDms.Auth.Domain.Entities;

public sealed class Invitation
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    /// <summary>TenantAdminInvitation | DepartmentAdminInvitation | EmployeeInvitation</summary>
    public string Type { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? AcceptedAt { get; set; }
}
