using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Files.Commands.RevokeShare;

public record RevokeShareCommand(
    Guid FileId,
    Guid RecipientId,
    string? IdempotencyKey = null
) : IRequest<Result>;

public class RevokeShareCommandHandler(
    IApplicationDbContext db,
    IFileAccessContextResolver resolver,
    IFileAccessService access)
    : IRequestHandler<RevokeShareCommand, Result>
{
    public async Task<Result> Handle(RevokeShareCommand request, CancellationToken cancellationToken)
    {
        if (request.FileId == Guid.Empty || request.RecipientId == Guid.Empty)
            return Result.Failure("Thông tin thu hồi chia sẻ không hợp lệ.");

        var context = await resolver.ResolveContextAsync(cancellationToken);
        if (await FileSharingPolicy.IsTenantAdminAsync(db, context.Actor.UserId, cancellationToken))
            return Result.Failure(FileSharingPolicy.TenantAdminExcluded);

        var file = await db.FileEntries.IgnoreQueryFilters()
            .SingleOrDefaultAsync(f => f.Id == request.FileId
                && f.TenantId == context.TenantId
                && !f.IsDeleted
                && f.Lifecycle == FileLifecycle.Active, cancellationToken);

        if (file is null)
            return Result.Failure("Tệp tin không tồn tại hoặc đã bị xóa.");

        if (file.OwnerId != context.Actor.UserId)
            return Result.Failure("Chỉ chủ sở hữu tệp tin mới có quyền chia sẻ.");

        // Remove from FileShares
        var shares = await db.FileShares.IgnoreQueryFilters()
            .Where(s => s.FileEntryId == file.Id && s.SharedWithUserId == request.RecipientId)
            .ToListAsync(cancellationToken);

        if (shares.Count > 0)
        {
            db.FileShares.RemoveRange(shares);
        }

        // Remove from ResourceGrants
        var grants = await db.ResourceGrants.IgnoreQueryFilters()
            .Where(g => g.TenantId == context.TenantId
                && g.ResourceKind == ResourceKind.File
                && g.ResourceId == file.Id
                && g.PrincipalKind == PrincipalKind.User
                && g.PrincipalId == request.RecipientId)
            .ToListAsync(cancellationToken);

        if (grants.Count > 0)
        {
            db.ResourceGrants.RemoveRange(grants);
        }

        file.AuthorizationVersion = checked(file.AuthorizationVersion + 1);

        var idempotency = request.IdempotencyKey ?? Guid.NewGuid().ToString("N");
        db.DocumentOutboxMessages.Add(new DocumentOutboxMessage
        {
            TenantId = context.TenantId,
            FileId = file.Id,
            DocumentVersion = file.DocumentVersion,
            EventType = "DocumentPermissionsChanged",
            IdempotencyKey = $"{idempotency}:{file.Id:N}",
            Payload = "{}"
        });

        await db.SaveChangesAsync(cancellationToken);

        return Result.Success();
    }
}
