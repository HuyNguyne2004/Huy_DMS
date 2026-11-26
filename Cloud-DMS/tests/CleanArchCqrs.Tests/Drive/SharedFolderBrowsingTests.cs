using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.Queries.GetSharedChildren;
using CleanArchCqrs.Application.Features.Files.DTOs;
using CleanArchCqrs.Application.Features.Files.Queries.GetSharedFiles;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Security;
using CleanArchCqrs.Tests.Common;
using MediatR;

namespace CleanArchCqrs.Tests.Drive;

public class SharedFolderBrowsingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GrantedEmptyFolderAndDescendantsAreBrowsableButUnrelatedFoldersAreDenied(bool teamGrant)
    {
        using var db = TestDbContextFactory.Create();
        var tenant = new Tenant(Guid.NewGuid(), "Test", "test", 1000);
        db.Tenants.Add(tenant);
        var owner = new User(tenant.Id, null, "owner@example.test", "Owner", "Test", null);
        var reader = new User(tenant.Id, null, "reader@example.test", "Reader", "Test", null);
        db.Users.AddRange(owner, reader);
        var root = new Folder { Id = Guid.NewGuid(), TenantId = tenant.Id, OwnerId = owner.Id,
            DriveOwnerId = owner.Id, Name = "Shared" };
        var child = new Folder { Id = Guid.NewGuid(), TenantId = tenant.Id, OwnerId = owner.Id,
            DriveOwnerId = owner.Id, Name = "Empty", ParentFolderId = root.Id };
        var privateFolder = new Folder { Id = Guid.NewGuid(), TenantId = tenant.Id, OwnerId = owner.Id,
            DriveOwnerId = owner.Id, Name = "Private" };
        db.Folders.AddRange(root, child, privateFolder);
        var principalId = reader.Id;
        if (teamGrant)
        {
            var team = new Team { Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "Readers" };
            db.Teams.Add(team);
            db.TeamMembers.Add(new TeamMember { Id = Guid.NewGuid(), TenantId = tenant.Id,
                TeamId = team.Id, UserId = reader.Id });
            principalId = team.Id;
        }
        var grant = new ResourceGrant { Id = Guid.NewGuid(), TenantId = tenant.Id,
            ResourceKind = ResourceKind.Folder, ResourceId = root.Id, PrincipalId = principalId,
            PrincipalKind = teamGrant ? PrincipalKind.Team : PrincipalKind.User, Role = ResourceRole.Viewer };
        db.ResourceGrants.Add(grant);
        await db.SaveChangesAsync();
        var current = new Mock<ICurrentUserService>();
        current.Setup(x => x.UserId).Returns(reader.Id);
        current.Setup(x => x.TenantId).Returns(tenant.Id);
        var security = new FileReadFixture(db, current);
        var sender = new Mock<ISender>();
        sender.Setup(s => s.Send(It.IsAny<GetSharedFilesQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<SharedFileListDto>.Success(new([], 0, 1, 20)));
        var handler = new GetSharedChildrenQueryHandler(db, security.Resolver, security.Snapshots,
            new FileAclQuery(db), new AccessPolicyEvaluator(), sender.Object);

        var roots = await handler.Handle(new(), default);
        Assert.True(roots.IsSuccess);
        Assert.Equal(root.Id, Assert.Single(roots.Value!.Folders).Id);
        Assert.Null(roots.Value.Folders[0].ParentId);
        var children = await handler.Handle(new(root.Id), default);
        Assert.Equal(child.Id, Assert.Single(children.Value!.Folders).Id);
        Assert.Empty((await handler.Handle(new(child.Id), default)).Value!.Folders);
        Assert.False((await handler.Handle(new(privateFolder.Id), default)).IsSuccess);
        Assert.False((await handler.Handle(new(Guid.NewGuid()), default)).IsSuccess);
        Assert.False((await handler.Handle(new(null, 0), default)).IsSuccess);

        grant.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        await db.SaveChangesAsync();
        Assert.Empty((await handler.Handle(new(), default)).Value!.Folders);
        Assert.False((await handler.Handle(new(child.Id), default)).IsSuccess);
        grant.ExpiresAt = null;
        root.IsDeleted = true;
        await db.SaveChangesAsync();
        Assert.False((await handler.Handle(new(child.Id), default)).IsSuccess);
        root.IsDeleted = false;
        db.ResourceGrants.Remove(grant);
        await db.SaveChangesAsync();
        Assert.Empty((await handler.Handle(new(), default)).Value!.Folders);

        db.ResourceGrants.Add(grant);
        await db.SaveChangesAsync();
        // A revoke while the nested file query runs must prevent folder metadata from being returned.
        sender.Setup(s => s.Send(It.IsAny<GetSharedFilesQuery>(), It.IsAny<CancellationToken>()))
            .Callback(() => { db.ResourceGrants.Remove(grant); db.SaveChanges(); })
            .ReturnsAsync(Result<SharedFileListDto>.Success(new([], 0, 1, 20)));
        await Assert.ThrowsAsync<CleanArchCqrs.Application.Common.Exceptions.AuthorizationChangedException>(
            () => handler.Handle(new(root.Id), default));
    }
}
