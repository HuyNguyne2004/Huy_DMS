using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Application.Features.Quota.Services;

/// <summary>
/// Quota được tăng (target) và pool bị cắt (source) của một yêu cầu.
/// Source = null khi không có cấp trên cấp quota (TenantAdmin).
/// </summary>
public sealed record QuotaSource(
    QuotaOwnerKind TargetKind, Guid TargetId, long TargetCurrentBytes,
    QuotaOwnerKind? SourceKind, Guid? SourceId, long? SourceRemainingBytes);

/// <summary>Xác định target và nguồn cấp quota theo vai trò người yêu cầu.</summary>
public interface IQuotaSourceResolver
{
    /// <summary>
    /// requester phải được load kèm UserRoles.Role. <paramref name="tracking"/> = false cho query chỉ đọc.
    /// </summary>
    Task<Result<QuotaSource>> ResolveAsync(User requester, CancellationToken ct, bool tracking = true);

    /// <summary>Σ(GrantedBytes − AllocatedToChildrenBytes) của owner, clamp về 0.</summary>
    Task<long> GetRemainingAsync(QuotaOwnerKind kind, Guid ownerId, CancellationToken ct);
}
