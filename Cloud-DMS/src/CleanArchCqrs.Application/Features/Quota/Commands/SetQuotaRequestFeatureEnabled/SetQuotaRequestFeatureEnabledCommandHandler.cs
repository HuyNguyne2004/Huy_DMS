using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Quota.Commands.SetQuotaRequestFeatureEnabled;

/// <summary>
/// T-45: chỉ SystemAdmin gọi được (chặn ở Controller qua [Authorize(Roles = "SystemAdmin")] — không dùng
/// policy "storage.manage" vì policy đó cũng cấp cho TenantAdmin/DepartmentAdmin của mọi tenant).
/// </summary>
public class SetQuotaRequestFeatureEnabledCommandHandler
    : IRequestHandler<SetQuotaRequestFeatureEnabledCommand, Result>
{
    private readonly IApplicationDbContext _context;

    public SetQuotaRequestFeatureEnabledCommandHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<Result> Handle(SetQuotaRequestFeatureEnabledCommand request, CancellationToken cancellationToken)
    {
        var tenant = await _context.Tenants
            .FirstOrDefaultAsync(t => t.Id == request.TenantId, cancellationToken);

        if (tenant == null)
        {
            return Result.Failure($"Không tìm thấy Tenant với ID {request.TenantId}");
        }

        tenant.QuotaRequestFeatureEnabled = request.Enabled;

        await _context.SaveChangesAsync(cancellationToken);

        return Result.Success();
    }
}
