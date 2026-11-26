using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.TenantAdmin.Commands.SetUnscannedDownloadPolicy;

/// <summary>
/// Cho phép TenantAdmin bật/tắt chính sách tải xuống file chưa quét virus.
/// </summary>
public record SetUnscannedDownloadPolicyCommand(bool Allow) : IRequest<Result>;

public class SetUnscannedDownloadPolicyCommandHandler : IRequestHandler<SetUnscannedDownloadPolicyCommand, Result>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public SetUnscannedDownloadPolicyCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<Result> Handle(SetUnscannedDownloadPolicyCommand request, CancellationToken cancellationToken)
    {
        var tenantId = _currentUserService.TenantId;
        if (!tenantId.HasValue)
            return Result.Failure("Không xác định được tổ chức của người gọi.");

        var tenant = await _context.Tenants
            .FirstOrDefaultAsync(t => t.Id == tenantId.Value, cancellationToken);

        if (tenant == null)
            return Result.Failure("Không tìm thấy tổ chức.");

        var oldValue = tenant.AllowUnscannedLargeFileDownload;
        if (oldValue == request.Allow)
            return Result.Success();

        tenant.AllowUnscannedLargeFileDownload = request.Allow;

        var auditLog = new AuditLog
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            UserId = _currentUserService.UserId,
            Action = "TenantUnscannedDownloadPolicyChanged",
            EntityName = "Tenant",
            EntityId = tenant.Id,
            Details = $"Old={oldValue};New={request.Allow}"
        };
        _context.AuditLogs.Add(auditLog);

        await _context.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}
