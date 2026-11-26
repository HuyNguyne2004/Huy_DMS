using CleanArchCqrs.Domain.Common;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Domain.Entities;

public class DelegationAssignment : BaseEntity
{
    public Guid DelegatorUserId { get; set; }
    public Guid TargetUserId { get; set; }
    public Guid RoleId { get; set; }
    public Guid? TenantId { get; set; }
    public Guid? DepartmentId { get; set; }

    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DelegationStatus Status { get; set; } = DelegationStatus.Active;
    public string? Reason { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public Guid? RevokedByUserId { get; set; }

    public User DelegatorUser { get; set; } = null!;
    public User TargetUser { get; set; } = null!;
    public Role Role { get; set; } = null!;
    public Tenant? Tenant { get; set; }
    public Department? Department { get; set; }

    public bool IsEffectiveAt(DateTimeOffset timestamp)
    {
        if (Status != DelegationStatus.Active)
            return false;

        if (timestamp < StartsAt)
            return false;

        if (ExpiresAt.HasValue && timestamp >= ExpiresAt.Value)
            return false;

        return true;
    }

    public void Revoke(Guid revokedByUserId, DateTimeOffset timestamp, string? reason = null)
    {
        Status = DelegationStatus.Revoked;
        RevokedByUserId = revokedByUserId;
        RevokedAt = timestamp;
        if (!string.IsNullOrWhiteSpace(reason))
        {
            Reason = string.IsNullOrWhiteSpace(Reason) ? reason : $"{Reason} | Revoked: {reason}";
        }
    }
}
