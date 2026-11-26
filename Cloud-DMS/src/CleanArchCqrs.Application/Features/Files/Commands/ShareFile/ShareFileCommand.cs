using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.DTOs;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using FileShare = CleanArchCqrs.Domain.Entities.FileShare;

namespace CleanArchCqrs.Application.Features.Files.Commands.ShareFile;

public record ShareFileCommand(
    Guid FileId,
    string Email,
    string Role,
    DateTimeOffset? ExpiresAt = null,
    string? IdempotencyKey = null
) : IRequest<Result<SharedFileItemDto>>;

public class ShareFileCommandHandler(
    IApplicationDbContext db,
    IFileAccessContextResolver resolver,
    IFileAccessService access,
    IHandoverLockGuard lockGuard)
    : IRequestHandler<ShareFileCommand, Result<SharedFileItemDto>>
{
    public async Task<Result<SharedFileItemDto>> Handle(ShareFileCommand request, CancellationToken cancellationToken)
    {
        if (request.FileId == Guid.Empty)
            return Result<SharedFileItemDto>.Failure("FileId không hợp lệ.");

        if (string.IsNullOrWhiteSpace(request.Email))
            return Result<SharedFileItemDto>.Failure("Email người nhận không được để trống.");

        if (request.ExpiresAt.HasValue && request.ExpiresAt.Value <= DateTimeOffset.UtcNow)
            return Result<SharedFileItemDto>.Failure("Thời gian hết hạn phải ở tương lai.");

        if (!string.Equals(request.Role, "Viewer", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(request.Role, "Editor", StringComparison.OrdinalIgnoreCase))
            return Result<SharedFileItemDto>.Failure("Quyền chia sẻ phải là Viewer hoặc Editor.");
        var context = await resolver.ResolveContextAsync(cancellationToken);
        if (await FileSharingPolicy.IsTenantAdminAsync(db, context.Actor.UserId, cancellationToken))
            return Result<SharedFileItemDto>.Failure(FileSharingPolicy.TenantAdminExcluded);

        var file = await db.FileEntries.IgnoreQueryFilters()
            .Include(f => f.Owner)
            .Include(f => f.Department)
            .Include(f => f.StorageProvider)
            .SingleOrDefaultAsync(f => f.Id == request.FileId
                && f.TenantId == context.TenantId
                && !f.IsDeleted
                && f.Lifecycle == FileLifecycle.Active, cancellationToken);

        if (file is null)
            return Result<SharedFileItemDto>.Failure("Tệp tin không tồn tại hoặc đã bị xóa.");

        try { await lockGuard.EnsureNotLockedAsync(file.FolderId, cancellationToken); }
        catch (BusinessRuleException ex) { return Result<SharedFileItemDto>.Failure(ex.Message); }

        if (file.OwnerId != context.Actor.UserId)
            return Result<SharedFileItemDto>.Failure("Chỉ chủ sở hữu tệp tin mới có quyền chia sẻ.");

        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var recipient = await db.Users.IgnoreQueryFilters()
            .SingleOrDefaultAsync(u => u.TenantId == context.TenantId
                && u.Email.ToLower() == normalizedEmail
                && u.IsActive, cancellationToken);

        if (recipient is null)
            return Result<SharedFileItemDto>.Failure("Người dùng không tồn tại trong tổ chức của bạn.");

        if (await FileSharingPolicy.IsTenantAdminAsync(db, recipient.Id, cancellationToken))
            return Result<SharedFileItemDto>.Failure(FileSharingPolicy.TenantAdminExcluded);

        if (recipient.Id == context.Actor.UserId)
            return Result<SharedFileItemDto>.Failure("Không thể chia sẻ tệp tin cho chính mình.");

        var isEditor = string.Equals(request.Role, "Editor", StringComparison.OrdinalIgnoreCase);
        var resourceRole = isEditor ? ResourceRole.Editor : ResourceRole.Viewer;

        // Upsert FileShare (Legacy table used across ACL and direct queries)
        var existingShare = await db.FileShares.IgnoreQueryFilters()
            .SingleOrDefaultAsync(s => s.FileEntryId == file.Id && s.SharedWithUserId == recipient.Id, cancellationToken);

        if (existingShare != null)
        {
            existingShare.CanRead = true;
            existingShare.CanWrite = isEditor;
            existingShare.CanDelete = false;
            existingShare.ExpiresAt = request.ExpiresAt?.UtcDateTime;
            existingShare.SetUpdatedAt();
        }
        else
        {
            db.FileShares.Add(new FileShare
            {
                Id = Guid.NewGuid(),
                FileEntryId = file.Id,
                SharedWithUserId = recipient.Id,
                CanRead = true,
                CanWrite = isEditor,
                CanDelete = false,
                ExpiresAt = request.ExpiresAt?.UtcDateTime,
                CreatedAt = DateTime.UtcNow
            });
        }

        // Upsert ResourceGrant (ACL table)
        var existingGrant = await db.ResourceGrants.IgnoreQueryFilters()
            .SingleOrDefaultAsync(g => g.TenantId == context.TenantId
                && g.ResourceKind == ResourceKind.File
                && g.ResourceId == file.Id
                && g.PrincipalKind == PrincipalKind.User
                && g.PrincipalId == recipient.Id, cancellationToken);

        if (existingGrant != null)
        {
            existingGrant.Role = resourceRole;
            existingGrant.ExpiresAt = request.ExpiresAt;
            existingGrant.SetUpdatedAt();
        }
        else
        {
            db.ResourceGrants.Add(new ResourceGrant
            {
                Id = Guid.NewGuid(),
                TenantId = context.TenantId,
                ResourceKind = ResourceKind.File,
                ResourceId = file.Id,
                PrincipalKind = PrincipalKind.User,
                PrincipalId = recipient.Id,
                Role = resourceRole,
                ExpiresAt = request.ExpiresAt,
                CreatedAt = DateTime.UtcNow
            });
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

        var ownerDisplayName = file.Owner != null && !string.IsNullOrWhiteSpace(file.Owner.FirstName)
            ? $"{file.Owner.FirstName} {file.Owner.LastName}".Trim()
            : (file.Owner != null ? file.Owner.Email : "Unknown");

        return Result<SharedFileItemDto>.Success(new SharedFileItemDto(
            file.Id,
            file.TenantId,
            file.OwnerId,
            ownerDisplayName,
            file.Owner?.Email,
            file.FolderId,
            file.Name,
            file.ContentType,
            file.SizeBytes,
            file.ScanStatus ?? "Clean",
            file.StorageProviderId,
            file.StorageProvider?.Name,
            file.StorageProvider?.Type.ToString(),
            file.DepartmentId,
            file.Department?.Name,
            file.CreatedAt,
            DateTime.UtcNow,
            request.ExpiresAt?.UtcDateTime,
            isEditor ? "Editor" : "Viewer",
            true,
            isEditor,
            false
        ));
    }
}
