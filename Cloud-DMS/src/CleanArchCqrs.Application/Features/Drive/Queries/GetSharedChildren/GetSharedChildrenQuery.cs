using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Files.DTOs;
using CleanArchCqrs.Application.Features.Files.Queries.GetSharedFiles;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Drive.Queries.GetSharedChildren;

public sealed record SharedFolderItemDto(Guid Id, string Name, Guid? ParentId);
public sealed record SharedChildrenDto(IReadOnlyList<SharedFolderItemDto> Folders,
    SharedFileListDto Files, int TotalFolders);
public sealed record GetSharedChildrenQuery(Guid? FolderId = null, int PageNumber = 1, int PageSize = 20)
    : IRequest<Result<SharedChildrenDto>>, ISensitiveReadRequest;

public sealed class GetSharedChildrenQueryHandler(IApplicationDbContext db,
    IFileAccessContextResolver resolver, IAccessSnapshotStore snapshots, IFileAclQuery acl,
    AccessPolicyEvaluator evaluator, ISender sender)
    : IRequestHandler<GetSharedChildrenQuery, Result<SharedChildrenDto>>
{
    public async Task<Result<SharedChildrenDto>> Handle(GetSharedChildrenQuery request, CancellationToken ct)
    {
        if (request.PageNumber < 1 || request.PageSize is < 1 or > 100
            || (long)(request.PageNumber - 1) * request.PageSize > int.MaxValue)
            return Result<SharedChildrenDto>.Failure("INVALID_LIST_REQUEST");
        var context = await resolver.ResolveContextAsync(ct);
        if (await FileSharingPolicy.IsTenantAdminAsync(db, context.Actor.UserId, ct))
            return Result<SharedChildrenDto>.Failure(FileSharingPolicy.TenantAdminExcluded);
        var now = DateTimeOffset.UtcNow;
        var folders = await db.Folders.IgnoreQueryFilters().AsNoTracking()
            .Where(f => f.TenantId == context.TenantId).ToDictionaryAsync(f => f.Id, ct);
        var granted = await db.ResourceGrants.IgnoreQueryFilters().AsNoTracking()
            .Where(g => g.TenantId == context.TenantId && g.ResourceKind == ResourceKind.Folder
                && (g.Role == ResourceRole.Viewer || g.Role == ResourceRole.Editor || g.Role == ResourceRole.Owner)
                && (!g.ExpiresAt.HasValue || g.ExpiresAt > now)
                && (g.PrincipalKind == PrincipalKind.User && g.PrincipalId == context.Actor.UserId
                    || g.PrincipalKind == PrincipalKind.Team
                    && db.Teams.IgnoreQueryFilters().Any(t => t.Id == g.PrincipalId && t.TenantId == context.TenantId)
                    && db.TeamMembers.IgnoreQueryFilters().Any(m => m.TeamId == g.PrincipalId
                        && m.UserId == context.Actor.UserId && m.TenantId == context.TenantId)))
            .Select(g => g.ResourceId).ToListAsync(ct);
        var grantIds = granted.ToHashSet();
        var excludedOwners = (await db.UserRoles.IgnoreQueryFilters().AsNoTracking()
            .Where(ur => ur.Role.Name == "TenantAdmin").Select(ur => ur.UserId).ToListAsync(ct)).ToHashSet();
        bool Visible(Guid id)
        {
            var seen = new HashSet<Guid>();
            var shared = false;
            Guid? current = id;
            while (current.HasValue)
            {
                if (!seen.Add(current.Value) || !folders.TryGetValue(current.Value, out var f)
                    || f.IsDeleted || f.OwnerId.HasValue && excludedOwners.Contains(f.OwnerId.Value)) return false;
                shared |= grantIds.Contains(f.Id);
                current = f.ParentFolderId;
            }
            return shared;
        }

        var checkedFolders = new Dictionary<Guid, string>();
        async Task<bool> CanRead(Guid id)
        {
            var row = await acl.ResolveFolderAsync(context, id, DateTimeOffset.UtcNow, ct);
            if (row is null) return false;
            var input = await snapshots.ReadAsync(context.Actor, new("folder", id), ct);
            var decision = evaluator.Evaluate(input with { Resource = row.Resource, Grants = row.Grants,
                ServerTime = DateTimeOffset.UtcNow }, PermissionNames.FileRead).Decision;
            if (decision == AuthorizationDecision.Unavailable) throw new SecurityUnavailableException();
            if (decision != AuthorizationDecision.Allow) return false;
            checkedFolders[id] = row.Fingerprint;
            return true;
        }

        if (request.FolderId.HasValue
            && (!Visible(request.FolderId.Value) || !await CanRead(request.FolderId.Value)))
            return Result<SharedChildrenDto>.Failure("Shared folder is unavailable or access is denied.");
        var candidates = folders.Values.Where(f => Visible(f.Id)
            && (request.FolderId.HasValue ? f.ParentFolderId == request.FolderId
                : f.OwnerId != context.Actor.UserId && (!f.ParentFolderId.HasValue || !Visible(f.ParentFolderId.Value))))
            .OrderBy(f => f.Name).ThenBy(f => f.Id).ToList();
        var items = new List<SharedFolderItemDto>();
        foreach (var folder in candidates.Skip((request.PageNumber - 1) * request.PageSize).Take(request.PageSize))
        {
            if (!await CanRead(folder.Id)) throw new AuthorizationChangedException();
            items.Add(new(folder.Id, folder.Name, request.FolderId));
        }
        var files = await sender.Send(new GetSharedFilesQuery { FolderId = request.FolderId,
            PageNumber = request.PageNumber, PageSize = request.PageSize }, ct);
        if (!files.IsSuccess || files.Value is null)
            return Result<SharedChildrenDto>.Failure(files.Error ?? "Shared files are unavailable.");
        // Recheck grants and session snapshots before disclosing folder metadata.
        foreach (var (id, fingerprint) in checkedFolders.ToArray())
        {
            if (!await CanRead(id) || checkedFolders[id] != fingerprint)
                throw new AuthorizationChangedException();
        }
        return Result<SharedChildrenDto>.Success(new(items, files.Value, candidates.Count));
    }
}
