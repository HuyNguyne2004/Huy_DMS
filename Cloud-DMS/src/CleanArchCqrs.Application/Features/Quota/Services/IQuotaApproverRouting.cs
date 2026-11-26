using CleanArchCqrs.Domain.Entities;

namespace CleanArchCqrs.Application.Features.Quota.Services;

/// <summary>Phạm vi của một người duyệt: role cao nhất cùng tổ chức/phòng ban họ quản lý.</summary>
public sealed record ApproverScope(Guid UserId, string Role, Guid? TenantId, Guid? DepartmentId);

/// <summary>
/// Quy tắc theo cơ cấu tổ chức: ai được xem và duyệt một yêu cầu tăng quota
/// (không dựa vào User.CreatedByUserId).
/// </summary>
public interface IQuotaApproverRouting
{
    /// <summary>Null nếu user không tồn tại, bị khoá, hoặc role cao nhất không phải SystemAdmin/TenantAdmin/DepartmentAdmin.</summary>
    Task<ApproverScope?> GetScopeAsync(Guid userId, CancellationToken ct);

    /// <summary>Lọc SQL-translatable: request Pending mà scope được xem và duyệt.</summary>
    IQueryable<QuotaRequest> ApplyActionableFilter(IQueryable<QuotaRequest> requests, ApproverScope scope);

    Task<bool> CanActAsync(Guid requestId, ApproverScope scope, CancellationToken ct);

    /// <summary>Mọi user đang hoạt động mà CanActAsync == true.</summary>
    Task<IReadOnlyList<User>> GetEligibleApproversAsync(Guid requestId, CancellationToken ct);

    /// <summary>Cấp trên dùng khi leo thang: Employee → TenantAdmin của T; DepartmentAdmin → SystemAdmin; TenantAdmin → rỗng.</summary>
    Task<IReadOnlyList<User>> GetUpperLevelApproversAsync(Guid requestId, CancellationToken ct);

    /// <summary>Người duyệt chính dự kiến lúc tạo request; null nếu không tìm được ai.</summary>
    Task<Guid?> ResolvePrimaryApproverIdAsync(User requester, CancellationToken ct);
}
