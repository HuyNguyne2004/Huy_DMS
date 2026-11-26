using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Files.Queries.GetFileShares;

public record FileShareRecipientDto(Guid RecipientId, string Email, string Name, string Role, DateTime? ExpiresAt);
public record GetFileSharesQuery(Guid FileId) : IRequest<Result<List<FileShareRecipientDto>>>, ISensitiveReadRequest;

public class GetFileSharesQueryHandler(IApplicationDbContext db, IFileAccessContextResolver resolver)
    : IRequestHandler<GetFileSharesQuery, Result<List<FileShareRecipientDto>>>
{
    /// <summary>@ears .sdd/features/user/share-file/SPEC.md#EARS-01</summary>
    public async Task<Result<List<FileShareRecipientDto>>> Handle(GetFileSharesQuery request, CancellationToken ct)
    {
        var context = await resolver.ResolveContextAsync(ct);
        if (await FileSharingPolicy.IsTenantAdminAsync(db, context.Actor.UserId, ct))
            return Result<List<FileShareRecipientDto>>.Failure(FileSharingPolicy.TenantAdminExcluded);
        var file = await db.FileEntries.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(f =>
            f.Id == request.FileId && f.TenantId == context.TenantId && !f.IsDeleted
            && f.Lifecycle == FileLifecycle.Active, ct);
        if (file is null) return Result<List<FileShareRecipientDto>>.Failure("Tệp tin không tồn tại hoặc đã bị xóa.");
        if (file.OwnerId != context.Actor.UserId)
            return Result<List<FileShareRecipientDto>>.Failure("Chỉ chủ sở hữu tệp tin mới có quyền chia sẻ.");

        var now = DateTime.UtcNow;
        var recipients = await (from share in db.FileShares.IgnoreQueryFilters().AsNoTracking()
            join user in db.Users.IgnoreQueryFilters().AsNoTracking() on share.SharedWithUserId equals user.Id
            where share.FileEntryId == file.Id && user.TenantId == context.TenantId
                && share.CanRead && (!share.ExpiresAt.HasValue || share.ExpiresAt > now)
            orderby user.Email
            select new FileShareRecipientDto(user.Id, user.Email, user.FirstName + " " + user.LastName,
                share.CanWrite ? "Editor" : "Viewer", share.ExpiresAt)).ToListAsync(ct);
        return Result<List<FileShareRecipientDto>>.Success(recipients);
    }
}
