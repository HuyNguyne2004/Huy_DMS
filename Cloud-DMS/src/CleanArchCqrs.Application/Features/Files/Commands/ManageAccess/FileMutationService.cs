using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Locking;
using CleanArchCqrs.Application.Features.SystemAdmin.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.Files.Commands.ManageAccess;

public sealed class FileMutationService(
    IApplicationDbContext db,
    IFileAccessContextResolver resolver,
    IAccessSnapshotStore snapshots,
    IFileAccessService access,
    IFileAclQuery acl,
    AccessPolicyEvaluator evaluator,
    IAuthorizationMutationCoordinator coordinator,
    IQuotaReleaseWriter quotaReleaseWriter,
    IStorageServiceFactory storageServiceFactory,
    IExternalFolderService externalFolderService,
    IStorageProviderAlertMonitor alertMonitor,
    IQuotaLockMonitor lockMonitor,
    ILogger<FileMutationService> logger,
    IHandoverLockGuard lockGuard,
    IDepartmentSharedLinkCleaner? linkCleaner = null)
{
    public FileMutationService(
        IApplicationDbContext db,
        IFileAccessContextResolver resolver,
        IAccessSnapshotStore snapshots,
        IFileAccessService access,
        IFileAclQuery acl,
        AccessPolicyEvaluator evaluator,
        IAuthorizationMutationCoordinator coordinator,
        IQuotaReleaseWriter quotaReleaseWriter,
        IStorageServiceFactory storageServiceFactory,
        IExternalFolderService externalFolderService,
        ILogger<FileMutationService> logger,
        IHandoverLockGuard lockGuard)
        : this(db, resolver, snapshots, access, acl, evaluator, coordinator, quotaReleaseWriter, storageServiceFactory, externalFolderService, null!, null!, logger, lockGuard, null) {}

    public async Task<MutationReceipt> ChangeLifecycleAsync(
        Guid id, FileLifecycle lifecycle, string idempotencyKey, CancellationToken ct)
    {
        if (id == Guid.Empty || lifecycle is not (FileLifecycle.Active or FileLifecycle.Binned or FileLifecycle.Purging))
            throw new ArgumentException("Invalid lifecycle mutation.");

        var context = await resolver.ResolveContextForMutationReceiptAsync(ct);
        var request = CreateRequest(context, idempotencyKey, new { Kind = "Lifecycle", FileId = id, Lifecycle = lifecycle });
        var existing = await ReplayAsync(context, request, ct);
        if (existing is not null)
            return existing;

        context = await resolver.ResolveContextAsync(ct);

        // Guard handover lock: check file's folder before any mutation
        var fileFolderId = await db.FileEntries.IgnoreQueryFilters().AsNoTracking()
            .Where(f => f.TenantId == context.TenantId && f.Id == id)
            .Select(f => f.FolderId)
            .FirstOrDefaultAsync(ct);
        await lockGuard.EnsureNotLockedAsync(fileFolderId, ct);

        var action = lifecycle switch
        {
            FileLifecycle.Binned => PermissionNames.FileDelete,
            FileLifecycle.Active => PermissionNames.FileRestore,
            _ => PermissionNames.FilePurge
        };
        var grant = await access.CheckAsync(context, id, action, ct);
        if (grant is null && lifecycle == FileLifecycle.Purging)
            grant = await access.CheckAsync(context, id, PermissionNames.BinPurge, ct);
        if (grant is null)
            throw new AuthorizationChangedException();

        var input = await CaptureAsync(context, ct);
        if (input.Generation != grant.Stamp.Generation || input.User!.Version != grant.Stamp.UserVersion
            || !ScopeStamps(input).SequenceEqual(grant.Stamp.ScopeVersions))
            throw new AuthorizationChangedException();

        DriveRef? restoreToRootDrive = null;
        Guid? purgedFileProviderId = null;

        var receipt = await coordinator.ExecuteAsync(request, context.Actor.UserId, async token =>
        {
            await AssertContextCurrentAsync(context, input, token);
            await AssertFileCurrentAsync(context, input, grant, token);
            var file = await db.FileEntries.IgnoreQueryFilters()
                .SingleAsync(f => f.TenantId == context.TenantId && f.Id == id, token);
            // Files trashed with a folder can only be moved by the folder's restore/purge logic
            if (file.TrashedWithFolderId != null)
                throw new AuthorizationChangedException();
            if (lifecycle == FileLifecycle.Binned && file.Lifecycle != FileLifecycle.Active
                || lifecycle != FileLifecycle.Binned && file.Lifecycle != FileLifecycle.Binned)
                throw new AuthorizationChangedException();

            file.Lifecycle = lifecycle;
            file.IsDeleted = lifecycle != FileLifecycle.Active;
            file.AuthorizationVersion = checked(file.AuthorizationVersion + 1);
            file.ActiveSearchGenerationId = null;
            file.DeletedAt = file.IsDeleted ? DateTime.UtcNow : null;
            file.DeletedByUserId = file.IsDeleted ? context.Actor.UserId : null;

            // When restoring a file, check if its folder is gone or deleted; if so, move to drive root
            if (lifecycle == FileLifecycle.Active && file.FolderId.HasValue)
            {
                var folder = await db.Folders.IgnoreQueryFilters().AsNoTracking()
                    .FirstOrDefaultAsync(f => f.Id == file.FolderId.Value, token);
                if (folder is null || folder.IsDeleted)
                {
                    file.FolderId = null;
                    restoreToRootDrive = new DriveRef(file.DriveKind, file.DriveOwnerId, file.TenantId, file.DepartmentId);
                }
            }

            if (lifecycle == FileLifecycle.Purging)
            {
                if (!file.QuotaReleasedAt.HasValue)
                {
                    await quotaReleaseWriter.ReleaseAsync(file, token);
                    file.QuotaReleasedAt = DateTimeOffset.UtcNow;
                    purgedFileProviderId = file.StorageProviderId;
                }
            }

            // Remove department shared links when file is trashed or permanently deleted
            if (lifecycle is FileLifecycle.Binned or FileLifecycle.Purging && linkCleaner is not null)
                await linkCleaner.RemoveForFilesAsync(new[] { file.Id }, token);

            db.DocumentOutboxMessages.Add(new()
            {
                TenantId = context.TenantId,
                FileId = id,
                DocumentVersion = file.DocumentVersion,
                EventType = lifecycle switch
                {
                    FileLifecycle.Active => "DocumentRestored",
                    FileLifecycle.Binned => "DocumentBinned",
                    _ => "DocumentDeleted"
                },
                IdempotencyKey = request.IdempotencyKey,
                Payload = JsonSerializer.Serialize(new
                {
                    file.Id, file.DocumentVersion,
                    AuthorizationVersion = file.AuthorizationVersion,
                    Lifecycle = lifecycle.ToString()
                })
            });
            Audit(context, "FileLifecycle", id);
        }, ct);

        // Task 8: đánh giá lại cảnh báo dung lượng sau khi trả quota (best-effort)
        if (purgedFileProviderId.HasValue)
        {
            try { await alertMonitor.ReevaluateAsync(purgedFileProviderId.Value, CancellationToken.None); }
            catch (Exception ex) { logger.LogWarning(ex, "ReevaluateAsync sau FilePurge thất bại cho provider {ProviderId}.", purgedFileProviderId.Value); }

            // Task 11: kiểm tra mở khoá sau khi purge trả lại quota (best-effort, không tạo khoá mới)
            try
            {
                await lockMonitor.ReevaluateAsync(new LockReevaluation(
                    context.TenantId,
                    null,
                    Array.Empty<QuotaOwnerRef>(),
                    false), CancellationToken.None);
            }
            catch (Exception ex) { logger.LogWarning(ex, "LockMonitor sau FilePurge thất bại."); }
        }

        // After commit: physically move file to drive root if its folder was gone (best-effort)
        if (restoreToRootDrive is not null)
        {
            try
            {
                var file = await db.FileEntries.IgnoreQueryFilters().AsNoTracking()
                    .SingleOrDefaultAsync(f => f.Id == id, CancellationToken.None);
                if (file?.StorageProviderId.HasValue == true)
                {
                    var rootNode = StorageNode.DriveRoot(restoreToRootDrive.Kind, restoreToRootDrive.OwnerId);
                    var rootFolderId = await externalFolderService.FindAsync(
                        file.StorageProviderId.Value, rootNode, CancellationToken.None);
                    if (rootFolderId is not null)
                    {
                        var provider = await db.StorageProviders.AsNoTracking()
                            .FirstOrDefaultAsync(p => p.Id == file.StorageProviderId.Value, CancellationToken.None);
                        if (provider is not null)
                        {
                            var storage = storageServiceFactory.CreateService(provider);
                            await storage.MoveItemAsync(file.StorageKey, rootFolderId, CancellationToken.None);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Best-effort: failed to physically move file {FileId} to drive root on restore.", id);
            }
        }

        return receipt;
    }

    public async Task<MutationReceipt> ManageAsync(ManageAccessCommand command, CancellationToken ct)
    {
        if (command.ResourceId == Guid.Empty || !Enum.IsDefined(command.Kind)
            || !Enum.IsDefined(command.PrincipalKind) || !Enum.IsDefined(command.Role))
            throw new ArgumentException("Invalid access mutation.");

        var context = await resolver.ResolveContextForMutationReceiptAsync(ct);
        var request = CreateRequest(context, command.IdempotencyKey, command with { IdempotencyKey = "" });
        var existing = await ReplayAsync(context, request, ct);
        if (existing is not null)
            return existing;

        if (command.ExpiresAt <= DateTimeOffset.UtcNow)
            throw new ArgumentException("Invalid access mutation.");
        context = await resolver.ResolveContextAsync(ct);

        // Guard handover lock for file/folder mutations
        if (command.Kind is AccessMutationKind.UpsertFileGrant or AccessMutationKind.RevokeFileGrant)
        {
            var guardFolderId = await db.FileEntries.IgnoreQueryFilters().AsNoTracking()
                .Where(f => f.Id == command.ResourceId)
                .Select(f => f.FolderId)
                .FirstOrDefaultAsync(ct);
            await lockGuard.EnsureNotLockedAsync(guardFolderId, ct);
        }
        else if (command.Kind is AccessMutationKind.UpsertFolderGrant or AccessMutationKind.RevokeFolderGrant)
        {
            await lockGuard.EnsureNotLockedAsync(command.ResourceId, ct);
        }

        var input = await CaptureAsync(context, ct);
        FileAccessGrant? grant = null;
        CurrentFileAcl? folderAuthority = null;
        CurrentFileAcl? destinationAuthority = null;
        if (command.Kind is AccessMutationKind.UpsertFileGrant or AccessMutationKind.RevokeFileGrant)
        {
            grant = await access.CheckAsync(context, command.ResourceId, PermissionNames.FileShare, ct);
            if (grant is null)
                throw new AuthorizationChangedException();
            if (input.Generation != grant.Stamp.Generation || input.User!.Version != grant.Stamp.UserVersion
                || !ScopeStamps(input).SequenceEqual(grant.Stamp.ScopeVersions))
                throw new AuthorizationChangedException();
        }
        else
        {
            var teamMutation = command.Kind is AccessMutationKind.AddTeamMember or AccessMutationKind.RemoveTeamMember;
            if (teamMutation)
                AssertStructureAuthority(context, input, PermissionNames.UserManage);
            else
            {
                folderAuthority = await RequireFolderOwnerAsync(context, input, command.ResourceId, ct);
                if (command.Kind == AccessMutationKind.MoveFolder && command.ParentFolderId.HasValue)
                    destinationAuthority = await RequireFolderOwnerAsync(context, input, command.ParentFolderId.Value, ct);
            }
        }

        return await coordinator.ExecuteAsync(request, context.Actor.UserId, async token =>
        {
            await AssertContextCurrentAsync(context, input, token);
            if (grant is not null)
                await AssertFileCurrentAsync(context, input, grant, token);
            if (folderAuthority is not null)
                await AssertFolderCurrentAsync(context, input, folderAuthority, token);
            if (destinationAuthority is not null)
                await AssertFolderCurrentAsync(context, input, destinationAuthority, token);

            if (command.Kind == AccessMutationKind.MoveFolder)
                throw new CleanArchCqrs.Application.Common.Exceptions.BusinessRuleException("Hãy dùng chức năng di chuyển thư mục mới.");
            else if (command.Kind is AccessMutationKind.AddTeamMember or AccessMutationKind.RemoveTeamMember)
                await TeamMemberAsync(context, command, token);
            else
                await ResourceGrantAsync(context, command, token);
            await EmitPermissionEventsAsync(context, command, request.IdempotencyKey, token);
            Audit(context, command.Kind.ToString(), command.ResourceId);
        }, ct);
    }

    private async Task<AccessEvaluationInput> CaptureAsync(FileAccessContext context, CancellationToken ct)
    {
        var input = await snapshots.ReadAsync(context.Actor, new("none", null), ct);
        var decision = evaluator.Evaluate(input, "context.validate").Decision;
        if (decision == AuthorizationDecision.Unavailable)
            throw new SecurityUnavailableException();
        if (decision == AuthorizationDecision.Unauthenticated || input.User?.UserId != context.Actor.UserId
            || input.User?.TenantId != context.TenantId || input.User?.IsActive != true
            || input.Session?.SessionId != context.Actor.SessionId)
            throw new AuthorizationChangedException();
        return input;
    }

    private async Task AssertContextCurrentAsync(FileAccessContext context, AccessEvaluationInput input, CancellationToken ct)
    {
        // The raw atomic envelope remains readable while our barrier blocks content evaluation.
        // A blocked session or changed generation must still reject this callback.
        var currentSnapshot = await snapshots.ReadAsync(context.Actor, new("none", null), ct);
        if (!currentSnapshot.SnapshotsComplete || currentSnapshot.Scopes.Any(s => !s.Complete)
            || currentSnapshot.Scopes.Count == 0)
            throw new SecurityUnavailableException();
        if (currentSnapshot.Generation != input.Generation || currentSnapshot.User?.UserId != context.Actor.UserId
            || currentSnapshot.User?.TenantId != context.TenantId || currentSnapshot.User?.IsActive != true
            || currentSnapshot.User?.Version != input.User?.Version
            || currentSnapshot.Session is not { IsActive: true, Complete: true }
            || currentSnapshot.Session.UserId != context.Actor.UserId
            || currentSnapshot.Session.SessionId != context.Actor.SessionId
            || currentSnapshot.Session.Version != input.Session?.Version
            || currentSnapshot.Session.ExpiresAt <= currentSnapshot.ServerTime)
            throw new AuthorizationChangedException();
        foreach (var scope in currentSnapshot.Scopes)
        {
            var prior = input.Scopes.SingleOrDefault(s => s.Key == scope.Key);
            if (prior is null || !(scope.Version == prior.Version && !scope.IsUpdating
                || scope.Key == "dms:scope:global" && scope.IsUpdating && scope.Version == prior.Version + 1))
                throw new AuthorizationChangedException();
        }

        var user = await db.Users.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(u => u.Id == context.Actor.UserId && u.TenantId == context.TenantId, ct);
        if (user is null || !user.IsActive || user.AuthorizationVersion != input.User!.Version)
            throw new AuthorizationChangedException();

        var keys = input.Scopes.Select(s => s.Key.Replace("dms:scope:", "")).ToArray();
        var scopes = await db.AuthorizationScopes.AsNoTracking().Where(s => keys.Contains(s.ScopeKey)).ToArrayAsync(ct);
        foreach (var stamp in input.Scopes)
        {
            var current = scopes.SingleOrDefault(s => s.ScopeKey == stamp.Key.Replace("dms:scope:", ""));
            if ((current?.Version ?? 0) != stamp.Version || current?.IsUpdating == true)
                throw new AuthorizationChangedException();
        }
    }

    private async Task AssertFileCurrentAsync(
        FileAccessContext context, AccessEvaluationInput input, FileAccessGrant grant, CancellationToken ct)
    {
        var rows = await acl.ResolveManyAsync(context, new[] { grant.FileId }, DateTimeOffset.UtcNow, ct);
        if (!rows.TryGetValue(grant.FileId, out var row) || row.DocumentVersion != grant.DocumentVersion
            || row.Resource.Version != grant.AuthorizationVersion || row.Fingerprint != grant.AclFingerprint)
            throw new AuthorizationChangedException();
        var current = evaluator.Evaluate(input with
        {
            Resource = row.Resource, Grants = row.Grants,
            ServerTime = DateTimeOffset.UtcNow, Target = new("file", grant.FileId)
        }, grant.Stamp.Action);
        if (current.Decision != AuthorizationDecision.Allow || current.Stamp is null
            || !FileAccessService.SameStamp(grant.Stamp, current.Stamp))
            throw new AuthorizationChangedException();
    }

    private void AssertStructureAuthority(FileAccessContext context, AccessEvaluationInput input, string action)
    {
        if (!input.User!.Roles.Contains("TenantAdmin", StringComparer.OrdinalIgnoreCase)
            || evaluator.Evaluate(input with
            {
                Resource = new(context.TenantId, context.TenantId, null, Guid.Empty, FileLifecycle.Active, 0),
                Target = new("tenant", context.TenantId)
            }, action).Decision != AuthorizationDecision.Allow)
            throw new AuthorizationChangedException();
    }

    private async Task<CurrentFileAcl> RequireFolderOwnerAsync(
        FileAccessContext context, AccessEvaluationInput input, Guid id, CancellationToken ct)
    {
        var folder = await acl.ResolveFolderAsync(context, id, DateTimeOffset.UtcNow, ct);
        if (folder is null || evaluator.Evaluate(input with
        {
            Resource = folder.Resource, Grants = folder.Grants,
            Target = new("folder", id), ServerTime = DateTimeOffset.UtcNow
        }, PermissionNames.FileShare).Decision != AuthorizationDecision.Allow)
            throw new AuthorizationChangedException();
        return folder;
    }

    private async Task AssertFolderCurrentAsync(
        FileAccessContext context, AccessEvaluationInput input, CurrentFileAcl old, CancellationToken ct)
    {
        var current = await RequireFolderOwnerAsync(context, input, old.Resource.Id, ct);
        if (current.Resource.Version != old.Resource.Version || current.Fingerprint != old.Fingerprint)
            throw new AuthorizationChangedException();
    }

    private async Task TeamMemberAsync(FileAccessContext context, ManageAccessCommand command, CancellationToken ct)
    {
        var team = await db.Teams.IgnoreQueryFilters()
            .SingleOrDefaultAsync(t => t.TenantId == context.TenantId && t.Id == command.ResourceId, ct);
        if (team is null || !await db.Users.IgnoreQueryFilters()
            .AnyAsync(u => u.TenantId == context.TenantId && u.Id == command.PrincipalId, ct))
            throw new AuthorizationChangedException();
        var member = await db.TeamMembers.IgnoreQueryFilters().SingleOrDefaultAsync(
            m => m.TenantId == context.TenantId && m.TeamId == team.Id && m.UserId == command.PrincipalId, ct);
        if (command.Kind == AccessMutationKind.AddTeamMember)
        {
            if (member is null)
                db.TeamMembers.Add(new() { TenantId = context.TenantId, TeamId = team.Id, UserId = command.PrincipalId });
        }
        else if (member is not null)
            db.TeamMembers.Remove(member);
        team.AuthorizationVersion = checked(team.AuthorizationVersion + 1);
    }

    private async Task ResourceGrantAsync(FileAccessContext context, ManageAccessCommand command, CancellationToken ct)
    {
        var fileKind = command.Kind is AccessMutationKind.UpsertFileGrant or AccessMutationKind.RevokeFileGrant;
        var resourceKind = fileKind ? ResourceKind.File : ResourceKind.Folder;
        var principalExists = command.PrincipalKind == PrincipalKind.User
            ? await db.Users.IgnoreQueryFilters().AnyAsync(u => u.TenantId == context.TenantId && u.Id == command.PrincipalId, ct)
            : await db.Teams.IgnoreQueryFilters().AnyAsync(t => t.TenantId == context.TenantId && t.Id == command.PrincipalId, ct);
        if (command.PrincipalId == Guid.Empty || !principalExists)
            throw new AuthorizationChangedException();
        if (command.Kind is AccessMutationKind.UpsertFileGrant or AccessMutationKind.UpsertFolderGrant
            && command.PrincipalKind == PrincipalKind.User
            && await FileSharingPolicy.IsTenantAdminAsync(db, command.PrincipalId, ct))
            throw new AuthorizationChangedException();
        if (fileKind)
        {
            var file = await db.FileEntries.IgnoreQueryFilters()
                .SingleAsync(f => f.TenantId == context.TenantId && f.Id == command.ResourceId, ct);
            file.AuthorizationVersion = checked(file.AuthorizationVersion + 1);
        }
        else
        {
            var folder = await db.Folders.IgnoreQueryFilters()
                .SingleOrDefaultAsync(f => f.TenantId == context.TenantId && f.Id == command.ResourceId, ct);
            if (folder is null)
                throw new AuthorizationChangedException();
            folder.AuthorizationVersion = checked(folder.AuthorizationVersion + 1);
        }
        var grants = await db.ResourceGrants.IgnoreQueryFilters().Where(g => g.TenantId == context.TenantId
            && g.ResourceKind == resourceKind && g.ResourceId == command.ResourceId
            && g.PrincipalKind == command.PrincipalKind && g.PrincipalId == command.PrincipalId).ToArrayAsync(ct);
        db.ResourceGrants.RemoveRange(grants);
        if (command.Kind is AccessMutationKind.UpsertFileGrant or AccessMutationKind.UpsertFolderGrant)
            db.ResourceGrants.Add(new()
            {
                TenantId = context.TenantId, ResourceKind = resourceKind, ResourceId = command.ResourceId,
                PrincipalKind = command.PrincipalKind, PrincipalId = command.PrincipalId,
                Role = command.Role, ExpiresAt = command.ExpiresAt
            });
        if (fileKind && command.PrincipalKind == PrincipalKind.User)
        {
            var legacy = await db.FileShares.IgnoreQueryFilters().Where(s => s.FileEntryId == command.ResourceId
                && s.SharedWithUserId == command.PrincipalId).ToArrayAsync(ct);
            db.FileShares.RemoveRange(legacy);
        }
    }

    private async Task EmitPermissionEventsAsync(FileAccessContext context,
        ManageAccessCommand command, string idempotencyKey, CancellationToken ct)
    {
        IQueryable<FileEntry> files = db.FileEntries.IgnoreQueryFilters()
            .Where(f => f.TenantId == context.TenantId && !f.IsDeleted);
        if (command.Kind is AccessMutationKind.UpsertFileGrant or AccessMutationKind.RevokeFileGrant)
            files = files.Where(f => f.Id == command.ResourceId);
        else if (command.Kind is not (AccessMutationKind.AddTeamMember or AccessMutationKind.RemoveTeamMember))
        {
            var folders = await db.Folders.IgnoreQueryFilters().AsNoTracking()
                .Where(f => f.TenantId == context.TenantId)
                .Select(f => new { f.Id, f.ParentFolderId }).ToArrayAsync(ct);
            var affected = new HashSet<Guid> { command.ResourceId };
            var changed = true;
            while (changed)
            {
                changed = false;
                foreach (var folder in folders)
                    if (folder.ParentFolderId.HasValue && affected.Contains(folder.ParentFolderId.Value))
                        changed |= affected.Add(folder.Id);
            }
            files = files.Where(f => f.FolderId.HasValue && affected.Contains(f.FolderId.Value));
        }
        var rows = await files.Select(f => new { f.Id, f.DocumentVersion }).ToArrayAsync(ct);
        foreach (var row in rows)
            db.DocumentOutboxMessages.Add(new DocumentOutboxMessage
            {
                TenantId = context.TenantId, FileId = row.Id,
                DocumentVersion = row.DocumentVersion, EventType = "DocumentPermissionsChanged",
                IdempotencyKey = $"{idempotencyKey}:{row.Id:N}", Payload = "{}"
            });
    }

    private static MutationRequest CreateRequest(FileAccessContext context, string key, object payload)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128)
            throw new ArgumentException("A valid Idempotency-Key is required.");
        return new("global", Hash($"file-mutation:{context.Actor.UserId:N}:{key}"), Hash(JsonSerializer.Serialize(payload)));
    }

    private async Task<MutationReceipt?> ReplayAsync(FileAccessContext context, MutationRequest request, CancellationToken ct)
    {
        var old = await db.AuthorizationOperations.AsNoTracking()
            .SingleOrDefaultAsync(o => o.ScopeKey == "global" && o.IdempotencyKey == request.IdempotencyKey, ct);
        if (old is null)
            return null;
        if (old.InitiatedByUserId != context.Actor.UserId || old.PayloadHash != request.PayloadHash)
            throw new AuthorizationMutationConflictException();
        return new(old.Id, old.Version, old.Status);
    }

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private static ScopeVersionStamp[] ScopeStamps(AccessEvaluationInput input) =>
        input.Scopes.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => new ScopeVersionStamp(s.Key, s.Version)).ToArray();

    private void Audit(FileAccessContext context, string action, Guid id) => db.AuditLogs.Add(new()
    {
        TenantId = context.TenantId, UserId = context.Actor.UserId, Action = action,
        EntityName = "FileAccess", EntityId = id, Details = "Thay đổi trạng thái/quyền tài liệu."
    });
}
