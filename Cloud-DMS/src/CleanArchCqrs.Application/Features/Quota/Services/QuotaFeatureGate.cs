using CleanArchCqrs.Application.Common.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Quota.Services;

/// <inheritdoc cref="IQuotaFeatureGate"/>
public class QuotaFeatureGate : IQuotaFeatureGate
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public QuotaFeatureGate(IApplicationDbContext context, ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<bool> IsEnabledAsync(Guid? tenantId, CancellationToken cancellationToken)
    {
        if (!tenantId.HasValue || tenantId.Value == Guid.Empty)
        {
            return true;
        }

        return await _context.Tenants
            .Where(t => t.Id == tenantId.Value)
            .Select(t => t.QuotaRequestFeatureEnabled)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<bool> IsEnabledForCurrentUserAsync(CancellationToken cancellationToken)
    {
        if (_currentUserService.Role == QuotaAccountRoles.SystemAdmin)
        {
            return true;
        }

        var tenantId = _currentUserService.TenantId;

        if ((!tenantId.HasValue || tenantId.Value == Guid.Empty) && _currentUserService.UserId.HasValue)
        {
            tenantId = await _context.Users
                .Where(u => u.Id == _currentUserService.UserId.Value)
                .Select(u => u.TenantId)
                .FirstOrDefaultAsync(cancellationToken);
        }

        return await IsEnabledAsync(tenantId, cancellationToken);
    }
}
