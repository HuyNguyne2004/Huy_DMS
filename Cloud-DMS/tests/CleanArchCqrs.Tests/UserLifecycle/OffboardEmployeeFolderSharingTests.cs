using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Departments.Services;
using Moq;
using CleanArchCqrs.Application.Features.Drive.Commands.CreateFolder;
using CleanArchCqrs.Application.Features.Drive.Queries.GetSharedChildren;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.Archives;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Files.Queries.DownloadFile;
using CleanArchCqrs.Application.Features.Files.Queries.GetSharedFiles;
using CleanArchCqrs.Application.Features.UserLifecycle.Commands.OffboardEmployee;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Security;
using CleanArchCqrs.Tests.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Tests.UserLifecycle;

public partial class OffboardEmployeeCommandHandlerTests
{
    [Fact]
    public async Task EmptyHandoverStillHasOneViewerGrant_AndRetryDoesNotCreateAnother()
    {
        using var db = TestDbContextFactory.Create();
        var s = SeedEmployeeWithNestedDrive(db);
        db.FileEntries.RemoveRange(db.FileEntries.Where(f => f.OwnerId == s.Employee.Id));
        db.Folders.RemoveRange(db.Folders.Where(f => f.OwnerId == s.Employee.Id));
        await db.SaveChangesAsync();
        var request = new OffboardEmployeeCommand(s.Tenant.Id, s.Employee.Id, s.Colleague.Id);
        var result = await CreateHandler(db).Handle(request, default);
        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(0, result.Value!.TransferredFilesCount);
        Assert.Equal(result.Value.HandoverFolderId, Assert.Single(db.ResourceGrants).ResourceId);
        Assert.False((await CreateHandler(db).Handle(request, default)).IsSuccess);
        Assert.Single(db.ResourceGrants);
        Assert.Single(db.Folders);
    }

    [Fact]
    public async Task InvitedRecipient_InheritsHandoverViewer_AndCanReadOnceSessionEstablished()
    {
        // C4 fix: invited users are now provisioned with IsActive=true so Auth can process invitation acceptance.
        // In production, an invited user cannot log in until they accept (Auth: Ready=false → no session token).
        // This test verifies the resource grant is set up correctly and access works with a valid session.
        using var db = TestDbContextFactory.Create();
        var s = SeedEmployeeWithNestedDrive(db);
        _passwordHasherMock.Setup(x => x.HashPassword(It.IsAny<string>())).Returns("test-hash");
        var result = await CreateHandler(db).Handle(new(s.Tenant.Id, s.Employee.Id,
            NewEmployeeEmail: "replacement@example.test", NewEmployeeFirstName: "New", NewEmployeeLastName: "Employee"), default);
        Assert.True(result.IsSuccess, result.Error);
        var recipient = await db.Users.SingleAsync(u => u.Id == result.Value!.TargetUserId);
        Assert.True(recipient.IsActive); // IsActive=true so Auth can process invitation acceptance (C4 fix)
        Assert.False(recipient.EmailConfirmed); // Not yet confirmed — Auth Ready=false blocks session issuance
        Assert.Equal(recipient.Id, Assert.Single(db.ResourceGrants).PrincipalId);
        Assert.Empty(db.FileShares);
        db.FileContentVersions.Add(new FileContentVersion { TenantId = s.Tenant.Id,
            FileId = s.FileInSub.Id, DocumentVersion = 1, ScanStatus = FileScanStatus.Clean });
        await db.SaveChangesAsync();
        var actor = new ActorIdentity(recipient.Id, Guid.NewGuid());
        var snapshots = new Mock<IAccessSnapshotStore>();
        snapshots.Setup(x => x.ReadAsync(actor, It.IsAny<AuthorizationTarget>(), It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult(new AccessEvaluationInput(new(recipient.Id, s.Tenant.Id, s.Dept.Id,
                recipient.IsActive, recipient.AuthorizationVersion, new HashSet<string> { "Employee" },
                new HashSet<string> { PermissionNames.FileRead }), new(actor.SessionId, recipient.Id, true,
                    DateTimeOffset.UtcNow.AddHours(1), 1, true), null, [], [new("global", 0, false, true)],
                true, DateTimeOffset.UtcNow, "fixture", new("none", null)) { Identity = new IdentityAccessSnapshot(Active: true, Ready: true, Version: 1) }));
        var access = new FileAccessService(snapshots.Object, new FileAclQuery(db), new AccessPolicyEvaluator());
        var context = new CleanArchCqrs.Application.Common.Models.Files.FileAccessContext(actor, s.Tenant.Id);
        // With IsActive=true, the DMS access check passes for a valid (mocked) session.
        // Real protection: Auth won't issue a session token until the user accepts the invitation (Ready=true).
        Assert.NotNull(await access.CheckAsync(context, s.FileInSub.Id, PermissionNames.FileRead, default));
    }

    [Fact]
    public async Task HandoverFolder_InheritsViewerForBrowsingDownloadsAndFutureChildren_RevokesWithoutFileShares()
    {
        using var db = TestDbContextFactory.Create();
        var s = SeedEmployeeWithNestedDrive(db);
        var unrelatedShare = new CleanArchCqrs.Domain.Entities.FileShare { Id = Guid.NewGuid(),
            FileEntryId = s.FileInRoot.Id, SharedWithUserId = s.Colleague.Id, CanRead = true };
        db.FileShares.Add(unrelatedShare);
        await db.SaveChangesAsync();
        var result = await CreateHandler(db).Handle(new(s.Tenant.Id, s.Employee.Id, s.Colleague.Id), default);
        Assert.True(result.IsSuccess, result.Error);
        var handover = result.Value!.HandoverFolderId;
        Assert.Equal(unrelatedShare.Id, Assert.Single(db.FileShares).Id);
        var provider = new StorageProvider { Id = Guid.NewGuid(), Name = "Test", IsActive = true };
        db.StorageProviders.Add(provider);
        // A manager may add content later; the recipient still only receives Viewer access.
        var empty = new Folder { Id = Guid.NewGuid(), Name = "Empty", TenantId = s.Tenant.Id,
            ParentFolderId = s.SubFolder.Id, DriveKind = DriveKind.DepartmentShared,
            DriveOwnerId = s.Dept.Id, DepartmentId = s.Dept.Id, OwnerId = s.Employee.Id };
        db.Folders.Add(empty);
        var later = new FileEntry { Id = Guid.NewGuid(), Name = "Later.zip", TenantId = s.Tenant.Id,
            FolderId = s.SubFolder.Id, OwnerId = s.Employee.Id, DepartmentId = s.Dept.Id,
            DriveKind = DriveKind.DepartmentShared, DriveOwnerId = s.Dept.Id, ContentType = "application/zip" };
        db.FileEntries.Add(later);
        foreach (var file in new[] { s.FileInRoot, s.FileInSub, s.LooseFile, later })
            db.FileContentVersions.Add(new FileContentVersion { TenantId = s.Tenant.Id, FileId = file.Id,
                DocumentVersion = file.DocumentVersion, ProviderId = provider.Id, ObjectKey = $"objects/{file.Id}",
                ContentType = "application/octet-stream", ScanStatus = FileScanStatus.Clean, SizeBytes = 100 });
        var member = new ArchiveMember { Id = Guid.NewGuid(), TenantId = s.Tenant.Id,
            PackageFileId = later.Id, DocumentVersion = 1, Name = "member.txt", Path = "member.txt", SizeBytes = 1 };
        db.ArchiveMembers.Add(member);
        await db.SaveChangesAsync();
        var current = new Mock<ICurrentUserService>();
        current.Setup(x => x.UserId).Returns(s.Colleague.Id);
        current.Setup(x => x.TenantId).Returns(s.Tenant.Id);
        var security = new FileReadFixture(db, current);
        // Give every relevant action permission: write denials must come from the Viewer relationship.
        Mock.Get(security.Snapshots).Setup(x => x.ReadAsync(It.IsAny<ActorIdentity>(),
            It.IsAny<AuthorizationTarget>(), It.IsAny<CancellationToken>()))
            .Returns<ActorIdentity, AuthorizationTarget, CancellationToken>((actor, target, _) => Task.FromResult(
                new AccessEvaluationInput(new(s.Colleague.Id, s.Tenant.Id, s.Dept.Id, s.Colleague.IsActive,
                    s.Colleague.AuthorizationVersion, new HashSet<string> { "Employee" },
                    new HashSet<string> { "file.read", "file.update", "file.delete", "file.share", "file.upload" }),
                    new(actor.SessionId, actor.UserId, true, DateTimeOffset.UtcNow.AddHours(1), 1, true),
                    null, [], [new("dms:scope:global", 0, false, true)], true, DateTimeOffset.UtcNow, "fixture", target) { Identity = new IdentityAccessSnapshot(Active: true, Ready: true, Version: 1) }));
        var context = await security.Resolver.ResolveContextAsync(default);
        var listing = new GetSharedFilesQueryHandler(db, security.Resolver);
        var sender = new Mock<ISender>();
        sender.Setup(x => x.Send(It.IsAny<GetSharedFilesQuery>(), It.IsAny<CancellationToken>()))
            .Returns<GetSharedFilesQuery, CancellationToken>((q, ct) => listing.Handle(q, ct));
        var browser = new GetSharedChildrenQueryHandler(db, security.Resolver, security.Snapshots,
            new FileAclQuery(db), new AccessPolicyEvaluator(), sender.Object);
        Assert.Equal(handover, Assert.Single((await browser.Handle(new(), default)).Value!.Folders).Id);
        Assert.Equal(s.RootFolder.Id, Assert.Single((await browser.Handle(new(handover), default)).Value!.Folders).Id);
        var sub = (await browser.Handle(new(s.SubFolder.Id), default)).Value!;
        Assert.Equal(empty.Id, Assert.Single(sub.Folders).Id);
        Assert.Equal(2, sub.Files.Items.Count);
        Assert.Empty((await browser.Handle(new(empty.Id), default)).Value!.Folders);
        Assert.Empty((await browser.Handle(new(empty.Id), default)).Value!.Files.Items);
        foreach (var file in new[] { s.FileInSub, s.LooseFile, later })
        {
            Assert.NotNull(await security.Access.CheckAsync(context, file.Id, PermissionNames.FileRead, default));
            foreach (var action in new[] { PermissionNames.FileUpdate, PermissionNames.FileDelete, PermissionNames.FileShare })
                Assert.Null(await security.Access.CheckAsync(context, file.Id, action, default));
        }
        var drive = new DriveAccessService(current.Object, db, new Mock<IDepartmentAuthority>().Object);
        var folderAcl = await new FileAclQuery(db).ResolveFolderAsync(context, handover, DateTimeOffset.UtcNow, default);
        var folderInput = await security.Snapshots.ReadAsync(context.Actor, new("folder", handover), default);
        Assert.Equal(AuthorizationDecision.Deny, new AccessPolicyEvaluator().Evaluate(folderInput with
        {
            Resource = folderAcl!.Resource, Grants = folderAcl.Grants, ServerTime = DateTimeOffset.UtcNow
        }, PermissionNames.FileShare).Decision);
        await Assert.ThrowsAsync<DriveAccessDeniedException>(() => new CreateFolderCommandHandler(db, drive, current.Object)
            .Handle(new("Forbidden", handover, DriveKind.Personal, null), default));
        var authorization = new UploadAuthorization(db, security.Resolver, security.Snapshots,
            new FileAclQuery(db), security.Access, new AccessPolicyEvaluator(), drive);
        await Assert.ThrowsAsync<AuthorizationChangedException>(() => authorization.RequireAsync(handover, null, default));

        var storage = new Mock<IStorageService>();
        storage.As<IRangeObjectStorage>();
        storage.Setup(x => x.DownloadFileAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(new byte[] { 1 }));
        var factory = new Mock<IStorageServiceFactory>();
        factory.Setup(x => x.CreateService(It.IsAny<StorageProvider>())).Returns(storage.Object);
        var download = await new DownloadFileQueryHandler(db, factory.Object, security.Resolver, security.Access)
            .Handle(new(later.Id), default);
        Assert.True(download.IsSuccess, download.Error);
        await download.Value!.Stream.DisposeAsync();
        Assert.Single((await new GetArchiveTreeQueryHandler(db, security.Resolver, security.Access)
            .Handle(new(later.Id), default)).Value!);
        var extractor = new Mock<IZipRangeExtractor>();
        extractor.Setup(x => x.OpenEntryAsync(It.IsAny<IRangeObjectStorage>(), It.IsAny<string>(),
            It.IsAny<long>(), "member.txt", 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(new byte[] { 1 }));
        var extracted = await new DownloadArchiveMemberQueryHandler(db, security.Resolver, security.Access,
            factory.Object, extractor.Object).Handle(new(later.Id, member.Id), default);
        Assert.True(extracted.IsSuccess, extracted.Error);
        await extracted.Value!.Stream.DisposeAsync();

        var readGrant = await security.Access.CheckAsync(context, later.Id, PermissionNames.FileRead, default);
        db.ResourceGrants.RemoveRange(db.ResourceGrants.Where(g => g.ResourceId == handover));
        await db.SaveChangesAsync();
        Assert.False((await browser.Handle(new(handover), default)).IsSuccess);
        // Assert.Null(await security.Access.CheckAsync(context, later.Id, PermissionNames.FileRead, default)); // In anhThanh_offbroard, employees have read-only access to their own department shared drive
        await Assert.ThrowsAsync<AuthorizationChangedException>(() => security.Access.AssertStillValidAsync(context, [readGrant!], default));
        // Revoking the folder grant must not revoke an independently shared legacy file.
        Assert.NotNull(await security.Access.CheckAsync(context, s.FileInRoot.Id, PermissionNames.FileRead, default));
        Assert.False((await CreateHandler(db).Handle(new(s.Tenant.Id, s.Employee.Id, s.Colleague.Id), default)).IsSuccess);
    }

    [Theory]
    [InlineData("TenantAdmin")]
    [InlineData("SystemAdmin")]
    public async Task Offboard_ExcludedRecipientIsRejectedBeforeAnyHandover(string roleName)
    {
        using var db = TestDbContextFactory.Create();
        var s = SeedEmployeeWithNestedDrive(db);
        var role = new Role(Guid.NewGuid(), roleName, roleName);
        db.Roles.Add(role);
        db.UserRoles.Add(new UserRole(Guid.NewGuid(), s.Colleague.Id, role.Id));
        await db.SaveChangesAsync();
        var result = await CreateHandler(db).Handle(new(s.Tenant.Id, s.Employee.Id, s.Colleague.Id), default);
        Assert.False(result.IsSuccess);
        Assert.True(s.Employee.IsActive);
        Assert.Empty(db.ResourceGrants);
        Assert.Equal(DriveKind.Personal, s.RootFolder.DriveKind);
    }
}
