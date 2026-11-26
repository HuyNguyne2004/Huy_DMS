namespace CleanArchCqrs.Application.Features.Quota.Services;

/// <summary>
/// T-45: feature flag theo tenant cho luồng yêu cầu/duyệt tăng quota (6 handler của
/// QuotaRequestsController). Giải pháp đơn giản nhất theo AGENTS.md (KISS) — KHÔNG dùng framework
/// feature-flag ngoài, chỉ đọc 1 cột boolean trên <see cref="Domain.Entities.Tenant"/>.
/// </summary>
public interface IQuotaFeatureGate
{
    /// <summary>
    /// <paramref name="tenantId"/> null (hoặc <see cref="Guid.Empty"/>) nghĩa là tài khoản KHÔNG thuộc
    /// tenant nào (SystemAdmin) → flag này chỉ áp dụng cho TenantAdmin/DepartmentAdmin/Employee theo
    /// Tenant của họ, nên trường hợp này LUÔN coi là bật (không bị chặn).
    /// </summary>
    Task<bool> IsEnabledAsync(Guid? tenantId, CancellationToken cancellationToken);

    /// <summary>
    /// Tiện ích: tự xác định tenant của NGƯỜI DÙNG HIỆN TẠI (qua ICurrentUserService, có fallback đọc DB
    /// nếu TenantId trong token rỗng — cùng cách GetQuotaHistoryQueryHandler đang làm) rồi gọi
    /// <see cref="IsEnabledAsync"/>. SystemAdmin luôn trả về true.
    /// </summary>
    Task<bool> IsEnabledForCurrentUserAsync(CancellationToken cancellationToken);
}
