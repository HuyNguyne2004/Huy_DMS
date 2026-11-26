namespace CleanArchCqrs.Domain.Enums;

public enum QuotaRequestStatus
{
    Pending,
    Approved,
    PartiallyApproved,
    Rejected,
    Cancelled
}
