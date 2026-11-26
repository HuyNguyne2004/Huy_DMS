using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Common.Utils;
using CleanArchCqrs.Application.Features.Files.DTOs;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Files.Queries.GetMyExpiringFiles;

public class GetMyExpiringFilesQueryHandler
    : IRequestHandler<GetMyExpiringFilesQuery, Result<ExpiringFilesSummaryDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public GetMyExpiringFilesQueryHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<Result<ExpiringFilesSummaryDto>> Handle(
        GetMyExpiringFilesQuery request,
        CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserId;
        var tenantId = _currentUserService.TenantId;

        if (!userId.HasValue || !tenantId.HasValue)
        {
            return Result<ExpiringFilesSummaryDto>.Failure("Yêu cầu không hợp lệ: Chưa xác thực danh tính người dùng hoặc tổ chức.");
        }

        var nowUtc = DateTimeOffset.UtcNow;
        var days = request.Days <= 0 ? 7 : request.Days;
        var threshold = nowUtc.AddDays(days);

        // Anti-IDOR: Chỉ truy vấn tệp thuộc quyền sở hữu của chính User trong Tenant
        var baseQuery = _context.FileEntries.AsNoTracking()
            .Where(f => f.TenantId == tenantId.Value
                     && f.OwnerId == userId.Value
                     && f.Lifecycle == FileLifecycle.Active
                     && !f.IsDeleted
                     && f.ExpiresAt.HasValue
                     && f.ExpiresAt.Value <= threshold);

        var totalCount = await baseQuery.CountAsync(cancellationToken);
        var totalSizeBytes = totalCount > 0
            ? await baseQuery.SumAsync(f => f.SizeBytes, cancellationToken)
            : 0L;

        var page = Math.Max(1, request.PageNumber);
        var size = Math.Clamp(request.PageSize, 1, 100);

        var rawItems = await baseQuery
            .OrderBy(f => f.ExpiresAt)
            .Skip((page - 1) * size)
            .Take(size)
            .Select(f => new
            {
                f.Id,
                f.Name,
                f.SizeBytes,
                f.ArchiveKind,
                f.OriginalSizeBytes,
                f.ContentType,
                f.CreatedAt,
                ExpiresAt = f.ExpiresAt!.Value,
                f.OwnerId,
                OwnerName = f.Owner.FullName,
                f.DepartmentId,
                DepartmentName = f.Department != null ? f.Department.Name : null
            })
            .ToListAsync(cancellationToken);

        var items = rawItems.Select(x => new ExpiringFileItemDto(
            x.Id,
            x.Name,
            x.SizeBytes,
            ByteFormatter.Format(x.SizeBytes),
            x.ContentType,
            x.CreatedAt,
            x.ExpiresAt,
            Math.Max(0, (int)Math.Ceiling((x.ExpiresAt - nowUtc).TotalDays)),
            x.OwnerId,
            x.OwnerName,
            x.DepartmentId,
            x.DepartmentName, x.ArchiveKind, x.OriginalSizeBytes
        )).ToList();

        var summary = new ExpiringFilesSummaryDto(
            totalCount,
            totalSizeBytes,
            ByteFormatter.Format(totalSizeBytes),
            items,
            page,
            size,
            (page * size) < totalCount
        );

        return Result<ExpiringFilesSummaryDto>.Success(summary);
    }
}

