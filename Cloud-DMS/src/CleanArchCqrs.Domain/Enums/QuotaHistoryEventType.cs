namespace CleanArchCqrs.Domain.Enums;

public enum QuotaHistoryEventType
{
    Created,
    Cancelled,
    Approved,
    PartiallyApproved,
    Rejected,
    InitialGrant,
    TemporaryExpired,
    Escalated
}
