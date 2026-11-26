using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Files.Queries.GetShareCandidates;

public sealed record ShareCandidateDto(Guid Id, string Email, string Name);
public sealed record GetShareCandidatesQuery(Guid FileId, string? Query)
    : IRequest<Result<List<ShareCandidateDto>>>, ISensitiveReadRequest;

public sealed class GetShareCandidatesQueryHandler(IApplicationDbContext db, IFileAccessContextResolver resolver)
    : IRequestHandler<GetShareCandidatesQuery, Result<List<ShareCandidateDto>>>
{
    public async Task<Result<List<ShareCandidateDto>>> Handle(GetShareCandidatesQuery request, CancellationToken ct)
    {
        var context = await resolver.ResolveContextAsync(ct);
        if (await FileSharingPolicy.IsTenantAdminAsync(db, context.Actor.UserId, ct))
            return Result<List<ShareCandidateDto>>.Failure(FileSharingPolicy.TenantAdminExcluded);
        var file = await db.FileEntries.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(f =>
            f.Id == request.FileId && f.TenantId == context.TenantId && !f.IsDeleted
            && f.Lifecycle == FileLifecycle.Active, ct);
        if (file is null) return Result<List<ShareCandidateDto>>.Failure("Tệp tin không tồn tại hoặc đã bị xóa.");
        if (file.OwnerId != context.Actor.UserId)
            return Result<List<ShareCandidateDto>>.Failure("Chỉ chủ sở hữu tệp tin mới có quyền chia sẻ.");

        var query = request.Query?.Trim().ToLowerInvariant() ?? "";
        if (query.Length > 254) return Result<List<ShareCandidateDto>>.Failure("Từ khóa tìm kiếm quá dài.");
        if (query.Length == 0) return Result<List<ShareCandidateDto>>.Success([]);
        var now = DateTime.UtcNow;
        var candidates = await db.Users.IgnoreQueryFilters().AsNoTracking()
            .Where(u => u.TenantId == context.TenantId && u.IsActive && u.Id != context.Actor.UserId
                && u.Email.ToLower().Contains(query)
                && !db.UserRoles.IgnoreQueryFilters().Any(ur => ur.UserId == u.Id && ur.Role.Name == "TenantAdmin")
                && !db.FileShares.IgnoreQueryFilters().Any(s => s.FileEntryId == file.Id && s.SharedWithUserId == u.Id
                    && s.CanRead && (!s.ExpiresAt.HasValue || s.ExpiresAt > now)))
            .OrderByDescending(u => u.Email.ToLower().StartsWith(query)).ThenBy(u => u.Email).ThenBy(u => u.Id)
            .Take(10).Select(u => new ShareCandidateDto(u.Id, u.Email, u.FirstName + " " + u.LastName))
            .ToListAsync(ct);
        return Result<List<ShareCandidateDto>>.Success(candidates);
    }
}
