using CleanArchCqrs.Domain.Entities;

namespace CleanArchCqrs.Application.Common.Interfaces;

public record QuotaValidationResult(bool IsSuccess, long AvailableBytes, string? ErrorMessage = null)
{
    public static QuotaValidationResult Success(long availableBytes) => new(true, availableBytes);
    public static QuotaValidationResult Failure(string error, long availableBytes) => new(false, availableBytes, error);
}

public interface IQuotaBudgetService
{
    Task<QuotaValidationResult> CanAllocateDepartmentQuotaAsync(
        Tenant tenant,
        long requestedQuotaBytes,
        Guid? excludingDepartmentId,
        CancellationToken cancellationToken);

    Task<QuotaValidationResult> CanAllocateUserQuotaAsync(
        Department department,
        long requestedQuotaBytes,
        Guid? excludingUserId,
        CancellationToken cancellationToken);
}
