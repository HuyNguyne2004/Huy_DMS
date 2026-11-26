using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.Commands.RevokeShare;
using CleanArchCqrs.Application.Features.Files.Commands.ShareFile;
using CleanArchCqrs.Application.Features.Files.Queries.GetSharedFiles;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using Moq;
using FileShare = CleanArchCqrs.Domain.Entities.FileShare;

namespace CleanArchCqrs.Tests.Files;

public class SharedFilesTests
{
    [Theory]
    [InlineData(ResourceRole.Viewer, false, false)]
    [InlineData(ResourceRole.Editor, true, false)]
    [InlineData(ResourceRole.Owner, true, true)]
    public async Task InheritedPermissionsAndMetadataIgnoreExpiredDirectShares(ResourceRole role, bool write, bool delete)
    {
        var (db, tenant, owner, recipient, _) = CreateEnvironment();
        using var disposal = db;
        var root = new Folder { Id = Guid.NewGuid(), TenantId = tenant, Name = "Shared", OwnerId = owner.Id };
        var child = new Folder { Id = Guid.NewGuid(), TenantId = tenant, Name = "Child", ParentFolderId = root.Id };
        var file = new FileEntry { Id = Guid.NewGuid(), TenantId = tenant, OwnerId = owner.Id,
            FolderId = child.Id, Name = "Nested.txt", ContentType = "text/plain", Lifecycle = FileLifecycle.Active };
        var sharedAt = DateTime.UtcNow.AddDays(-2);
        var expiry = DateTimeOffset.UtcNow.AddDays(2);
        db.Folders.AddRange(root, child);
        db.FileEntries.Add(file);
        db.ResourceGrants.Add(new ResourceGrant { Id = Guid.NewGuid(), TenantId = tenant,
            ResourceKind = ResourceKind.Folder, ResourceId = root.Id, PrincipalKind = PrincipalKind.User,
            PrincipalId = recipient.Id, Role = role, CreatedAt = sharedAt, ExpiresAt = expiry });
        db.FileShares.Add(new FileShare { Id = Guid.NewGuid(), FileEntryId = file.Id,
            SharedWithUserId = recipient.Id, CanRead = true, CanWrite = true, CanDelete = true,
            ExpiresAt = DateTime.UtcNow.AddDays(-1) });
        await db.SaveChangesAsync();
        var handler = new GetSharedFilesQueryHandler(db, CreateResolver(recipient.Id, tenant));
        var item = Assert.Single((await handler.Handle(new(), default)).Value!.Items);
        Assert.Equal(write, item.CanWrite);
        Assert.Equal(delete, item.CanDelete);
        Assert.Equal(role.ToString(), item.PermissionLevel);
        Assert.Equal(db.ResourceGrants.Single().CreatedAt, item.SharedAt);
        Assert.Equal(expiry.UtcDateTime, item.ExpiresAt);
        Assert.Empty((await handler.Handle(new() { FolderId = root.Id }, default)).Value!.Items);
        Assert.Single((await handler.Handle(new() { FolderId = child.Id }, default)).Value!.Items);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TenantAdminCannotSendOrReceiveSharesEvenWithAnotherRole(bool adminIsOwner)
    {
        var (db, tenant, owner, recipient, _) = CreateEnvironment();
        var admin = adminIsOwner ? owner : recipient;
        var adminRole = new Role(Guid.NewGuid(), "TenantAdmin", "Tenant admin");
        var employeeRole = new Role(Guid.NewGuid(), "Employee", "Employee");
        db.Roles.AddRange(adminRole, employeeRole);
        db.UserRoles.AddRange(new UserRole(Guid.NewGuid(), admin.Id, adminRole.Id),
            new UserRole(Guid.NewGuid(), admin.Id, employeeRole.Id));
        var file = new FileEntry { Id = Guid.NewGuid(), TenantId = tenant, OwnerId = owner.Id,
            Name = "Restricted.pdf", ContentType = "application/pdf", Lifecycle = FileLifecycle.Active };
        db.FileEntries.Add(file);
        await db.SaveChangesAsync();
        var resolver = CreateResolver(owner.Id, tenant);
        var result = await new ShareFileCommandHandler(db, resolver, Mock.Of<IFileAccessService>(), Mock.Of<IHandoverLockGuard>())
            .Handle(new(file.Id, recipient.Email, "Viewer"), CancellationToken.None);
        Assert.False(result.IsSuccess);
        Assert.Equal(FileSharingPolicy.TenantAdminExcluded, result.Error);
        Assert.Empty(db.FileShares);
        Assert.Empty(db.ResourceGrants);
        Assert.Empty(db.DocumentOutboxMessages);
        if (adminIsOwner)
        {
            Assert.Equal(FileSharingPolicy.TenantAdminExcluded,
                (await new RevokeShareCommandHandler(db, resolver, Mock.Of<IFileAccessService>())
                    .Handle(new(file.Id, recipient.Id), CancellationToken.None)).Error);
            Assert.Equal(FileSharingPolicy.TenantAdminExcluded,
                (await new CleanArchCqrs.Application.Features.Files.Queries.GetFileShares.GetFileSharesQueryHandler(db, resolver)
                    .Handle(new(file.Id), CancellationToken.None)).Error);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExistingSharesStopParticipatingWhenOwnerOrRecipientBecomesTenantAdmin(bool adminIsOwner)
    {
        var (db, tenant, owner, recipient, _) = CreateEnvironment();
        var file = new FileEntry { Id = Guid.NewGuid(), TenantId = tenant, OwnerId = owner.Id,
            Name = "Existing.pdf", ContentType = "application/pdf", Lifecycle = FileLifecycle.Active };
        db.FileEntries.Add(file);
        await db.SaveChangesAsync();
        var share = new ShareFileCommandHandler(db, CreateResolver(owner.Id, tenant), Mock.Of<IFileAccessService>(), Mock.Of<IHandoverLockGuard>());
        Assert.True((await share.Handle(new(file.Id, recipient.Email, "Editor"), CancellationToken.None)).IsSuccess);
        var recipientResolver = CreateResolver(recipient.Id, tenant);
        var query = new GetSharedFilesQueryHandler(db, recipientResolver);
        Assert.Single((await query.Handle(new(), CancellationToken.None)).Value!.Items);

        var role = new Role(Guid.NewGuid(), "TenantAdmin", "Tenant admin");
        db.Roles.Add(role);
        db.UserRoles.Add(new UserRole(Guid.NewGuid(), adminIsOwner ? owner.Id : recipient.Id, role.Id));
        await db.SaveChangesAsync();
        var result = await query.Handle(new(), CancellationToken.None);
        if (adminIsOwner) Assert.Empty(result.Value!.Items);
        else Assert.Equal(FileSharingPolicy.TenantAdminExcluded, result.Error);
        var acl = new CleanArchCqrs.Infrastructure.Security.FileAclQuery(db, new Moq.Mock<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>().Object);
        var context = new FileAccessContext(new ActorIdentity(recipient.Id, Guid.NewGuid()), tenant);
        var current = await acl.ResolveManyAsync(context, new[] { file.Id }, DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.Empty(current[file.Id].Grants);
        Assert.Single(db.FileShares); // Existing data is preserved, not destructively migrated.
    }

    [Theory]
    [InlineData("Employee", "DepartmentAdmin")]
    [InlineData("DepartmentAdmin", "Employee")]
    public async Task NonTenantAdminOwnersCanStillShareAcrossDepartments(string ownerRole, string recipientRole)
    {
        var (db, tenant, owner, recipient, _) = CreateEnvironment();
        var ownerDepartment = new Department(Guid.NewGuid(), tenant, "First", "FIRST");
        var recipientDepartment = new Department(Guid.NewGuid(), tenant, "Second", "SECOND");
        db.Departments.AddRange(ownerDepartment, recipientDepartment);
        owner.DepartmentId = ownerDepartment.Id;
        recipient.DepartmentId = recipientDepartment.Id;
        var firstRole = new Role(Guid.NewGuid(), ownerRole, ownerRole);
        var secondRole = new Role(Guid.NewGuid(), recipientRole, recipientRole);
        db.Roles.AddRange(firstRole, secondRole);
        db.UserRoles.AddRange(new UserRole(Guid.NewGuid(), owner.Id, firstRole.Id),
            new UserRole(Guid.NewGuid(), recipient.Id, secondRole.Id));
        var file = new FileEntry { Id = Guid.NewGuid(), TenantId = tenant, OwnerId = owner.Id,
            Name = "Allowed.pdf", ContentType = "application/pdf", Lifecycle = FileLifecycle.Active };
        db.FileEntries.Add(file);
        await db.SaveChangesAsync();
        Assert.True((await new ShareFileCommandHandler(db, CreateResolver(owner.Id, tenant), Mock.Of<IFileAccessService>(), Mock.Of<IHandoverLockGuard>())
            .Handle(new(file.Id, recipient.Email, "Viewer"), CancellationToken.None)).IsSuccess);
    }

    [Theory]
    [InlineData("Owner")]
    [InlineData("commenter")]
    [InlineData("")]
    public async Task SharingRejectsUnsupportedRolesWithoutWriting(string role)
    {
        var (db, tenant, owner, recipient, _) = CreateEnvironment();
        var handler = new ShareFileCommandHandler(db, CreateResolver(owner.Id, tenant), Mock.Of<IFileAccessService>(), Mock.Of<IHandoverLockGuard>());
        var result = await handler.Handle(new ShareFileCommand(Guid.NewGuid(), recipient.Email, role), CancellationToken.None);
        Assert.False(result.IsSuccess);
        Assert.Empty(db.FileShares);
        Assert.Empty(db.ResourceGrants);
        Assert.Empty(db.DocumentOutboxMessages);
    }

    [Fact]
    public async Task OwnerCanListUpdateAndRevokeRecipientsButRecipientCannotManageSharing()
    {
        var (db, tenant, owner, recipient, _) = CreateEnvironment();
        var file = new FileEntry { Id = Guid.NewGuid(), TenantId = tenant, OwnerId = owner.Id,
            Name = "Shared.pdf", ContentType = "application/pdf", Lifecycle = FileLifecycle.Active };
        db.FileEntries.Add(file);
        await db.SaveChangesAsync();
        var resolver = CreateResolver(owner.Id, tenant);
        var access = Mock.Of<IFileAccessService>();
        var share = new ShareFileCommandHandler(db, resolver, access, Mock.Of<IHandoverLockGuard>());
        Assert.True((await share.Handle(new(file.Id, recipient.Email.ToUpperInvariant(), "Editor"), CancellationToken.None)).IsSuccess);
        Assert.True((await share.Handle(new(file.Id, recipient.Email, "Viewer"), CancellationToken.None)).IsSuccess);
        Assert.Single(db.FileShares);
        Assert.Single(db.ResourceGrants);
        Assert.False(db.FileShares.Single().CanWrite);
        Assert.Equal(ResourceRole.Viewer, db.ResourceGrants.Single().Role);
        var listing = new CleanArchCqrs.Application.Features.Files.Queries.GetFileShares.GetFileSharesQueryHandler(db, resolver);
        var query = new CleanArchCqrs.Application.Features.Files.Queries.GetFileShares.GetFileSharesQuery(file.Id);
        var listed = await listing.Handle(query, CancellationToken.None);
        Assert.Equal(recipient.Id, Assert.Single(listed.Value!).RecipientId);
        var recipientResolver = CreateResolver(recipient.Id, tenant);
        var denied = await new ShareFileCommandHandler(db, recipientResolver, access, Mock.Of<IHandoverLockGuard>())
            .Handle(new(file.Id, owner.Email, "Editor"), CancellationToken.None);
        Assert.False(denied.IsSuccess);
        Assert.False((await new RevokeShareCommandHandler(db, recipientResolver, access)
            .Handle(new(file.Id, recipient.Id), CancellationToken.None)).IsSuccess);
        Assert.False((await new CleanArchCqrs.Application.Features.Files.Queries.GetFileShares.GetFileSharesQueryHandler(db, recipientResolver)
            .Handle(query, CancellationToken.None)).IsSuccess);
        Assert.True((await new RevokeShareCommandHandler(db, resolver, access)
            .Handle(new(file.Id, recipient.Id), CancellationToken.None)).IsSuccess);
        Assert.Empty((await listing.Handle(query, CancellationToken.None)).Value!);
        Assert.Empty(db.ResourceGrants);
    }

    [Fact]
    public async Task SharingRejectsRecipientsFromAnotherTenantAndInactiveRecipients()
    {
        var (db, tenant, owner, recipient, _) = CreateEnvironment();
        var file = new FileEntry { Id = Guid.NewGuid(), TenantId = tenant, OwnerId = owner.Id,
            Name = "Private.pdf", ContentType = "application/pdf", Lifecycle = FileLifecycle.Active };
        var outsider = new User(Guid.NewGuid(), null, "outside@example.com", "Outside", "User", null);
        db.Users.Add(outsider);
        recipient.IsActive = false;
        db.FileEntries.Add(file);
        await db.SaveChangesAsync();
        var handler = new ShareFileCommandHandler(db, CreateResolver(owner.Id, tenant), Mock.Of<IFileAccessService>(), Mock.Of<IHandoverLockGuard>());
        foreach (var email in new[] { outsider.Email, recipient.Email, "missing@example.com" })
        {
            var result = await handler.Handle(new(file.Id, email, "Viewer"), CancellationToken.None);
            Assert.False(result.IsSuccess);
            Assert.Equal("Người dùng không tồn tại trong tổ chức của bạn.", result.Error);
        }
        Assert.Empty(db.FileShares);
        Assert.Empty(db.ResourceGrants);
    }

    private static (AppDbContext db, Guid tenantId, User owner, User userA, User userB) CreateEnvironment()
    {
        var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();

        var owner = new User(tenantId, null, "owner@example.com", "Owner", "User", null);
        var userA = new User(tenantId, null, "usera@example.com", "Alice", "Nguyen", null);
        var userB = new User(tenantId, null, "userb@example.com", "Bob", "Tran", null);

        var tenant = new Tenant(tenantId, "Test Org", "tenant-slug", 1024 * 1024 * 1024);
        var provider = new StorageProvider
        {
            Id = Guid.NewGuid(),
            Name = "Local Storage",
            Type = StorageProviderType.Local,
            ConfigEncrypted = "{}",
            TotalCapacityBytes = 1024 * 1024 * 1024,
            IsActive = true
        };

        db.Tenants.Add(tenant);
        db.StorageProviders.Add(provider);
        db.Users.AddRange(owner, userA, userB);
        db.SaveChanges();

        return (db, tenantId, owner, userA, userB);
    }

    private static IFileAccessContextResolver CreateResolver(Guid userId, Guid tenantId)
    {
        var resolverMock = new Mock<IFileAccessContextResolver>();
        resolverMock.Setup(r => r.ResolveContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileAccessContext(new ActorIdentity(userId, Guid.NewGuid()), tenantId));
        return resolverMock.Object;
    }

    [Fact]
    public async Task AuthenticatedUserCanViewFilesSharedWithThem_ViaFileShare()
    {
        var (db, tenantId, owner, userA, _) = CreateEnvironment();
        var resolver = CreateResolver(userA.Id, tenantId);

        var file = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OwnerId = owner.Id,
            Name = "Budget2026.xlsx",
            ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            SizeBytes = 45000,
            Lifecycle = FileLifecycle.Active,
            IsDeleted = false,
            CreatedAt = DateTime.UtcNow
        };
        db.FileEntries.Add(file);

        var share = new FileShare
        {
            Id = Guid.NewGuid(),
            FileEntryId = file.Id,
            SharedWithUserId = userA.Id,
            CanRead = true,
            CanWrite = true,
            CanDelete = false,
            CreatedAt = DateTime.UtcNow
        };
        db.FileShares.Add(share);
        await db.SaveChangesAsync();

        var handler = new GetSharedFilesQueryHandler(db, resolver);
        var result = await handler.Handle(new GetSharedFilesQuery(), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value);
        Assert.Equal(1, result.Value.TotalCount);
        Assert.Single(result.Value.Items);

        var item = result.Value.Items[0];
        Assert.Equal(file.Id, item.Id);
        Assert.Equal("Budget2026.xlsx", item.Name);
        Assert.Equal(owner.Id, item.OwnerId);
        Assert.Equal("Owner User", item.OwnerName);
        Assert.True(item.CanRead);
        Assert.True(item.CanWrite);
        Assert.False(item.CanDelete);
        Assert.Equal("Editor", item.PermissionLevel);
    }

    [Fact]
    public async Task AuthenticatedUserCanViewFilesSharedWithThem_ViaResourceGrant()
    {
        var (db, tenantId, owner, userA, _) = CreateEnvironment();
        var resolver = CreateResolver(userA.Id, tenantId);

        var file = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OwnerId = owner.Id,
            Name = "Architecture.pdf",
            ContentType = "application/pdf",
            SizeBytes = 120000,
            Lifecycle = FileLifecycle.Active,
            IsDeleted = false,
            CreatedAt = DateTime.UtcNow
        };
        db.FileEntries.Add(file);

        var grant = new ResourceGrant
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ResourceKind = ResourceKind.File,
            ResourceId = file.Id,
            PrincipalKind = PrincipalKind.User,
            PrincipalId = userA.Id,
            Role = ResourceRole.Viewer,
            CreatedAt = DateTime.UtcNow
        };
        db.ResourceGrants.Add(grant);
        await db.SaveChangesAsync();

        var handler = new GetSharedFilesQueryHandler(db, resolver);
        var result = await handler.Handle(new GetSharedFilesQuery(), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value!.TotalCount);
        var item = result.Value.Items[0];
        Assert.Equal("Architecture.pdf", item.Name);
        Assert.True(item.CanRead);
        Assert.False(item.CanWrite);
        Assert.Equal("Viewer", item.PermissionLevel);
    }

    [Fact]
    public async Task UserWithNoSharedFiles_SeesAppropriateEmptyState()
    {
        var (db, tenantId, _, userA, _) = CreateEnvironment();
        var resolver = CreateResolver(userA.Id, tenantId);

        var handler = new GetSharedFilesQueryHandler(db, resolver);
        var result = await handler.Handle(new GetSharedFilesQuery(), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value);
        Assert.Equal(0, result.Value.TotalCount);
        Assert.Empty(result.Value.Items);
        Assert.False(result.Value.HasMore);
    }

    [Fact]
    public async Task UserACannotViewFilesSharedExclusivelyWithUserB()
    {
        var (db, tenantId, owner, userA, userB) = CreateEnvironment();
        var resolverA = CreateResolver(userA.Id, tenantId);

        var fileForB = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OwnerId = owner.Id,
            Name = "ConfidentialForBob.docx",
            ContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            SizeBytes = 50000,
            Lifecycle = FileLifecycle.Active,
            IsDeleted = false
        };
        db.FileEntries.Add(fileForB);

        db.FileShares.Add(new FileShare
        {
            Id = Guid.NewGuid(),
            FileEntryId = fileForB.Id,
            SharedWithUserId = userB.Id,
            CanRead = true,
            CanWrite = false
        });
        await db.SaveChangesAsync();

        var handler = new GetSharedFilesQueryHandler(db, resolverA);
        var result = await handler.Handle(new GetSharedFilesQuery(), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value!.TotalCount);
        Assert.Empty(result.Value.Items);
    }

    [Fact]
    public async Task UserDoesNotSeeFilesTheyOwnInSharedFiles()
    {
        var (db, tenantId, owner, userA, _) = CreateEnvironment();
        var resolverOwner = CreateResolver(owner.Id, tenantId);

        var file = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OwnerId = owner.Id,
            Name = "MyOwnFile.txt",
            ContentType = "text/plain",
            SizeBytes = 100,
            Lifecycle = FileLifecycle.Active,
            IsDeleted = false
        };
        db.FileEntries.Add(file);

        // Share it with userA
        db.FileShares.Add(new FileShare
        {
            Id = Guid.NewGuid(),
            FileEntryId = file.Id,
            SharedWithUserId = userA.Id,
            CanRead = true
        });
        await db.SaveChangesAsync();

        // Owner queries shared files
        var handler = new GetSharedFilesQueryHandler(db, resolverOwner);
        var result = await handler.Handle(new GetSharedFilesQuery(), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value!.TotalCount);
        Assert.Empty(result.Value.Items);
    }

    [Fact]
    public async Task ExpiredOrRevokedSharingPermissionsAreEnforced()
    {
        var (db, tenantId, owner, userA, _) = CreateEnvironment();
        var resolver = CreateResolver(userA.Id, tenantId);

        var expiredFile = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OwnerId = owner.Id,
            Name = "ExpiredContract.pdf",
            ContentType = "application/pdf",
            SizeBytes = 80000,
            Lifecycle = FileLifecycle.Active,
            IsDeleted = false
        };
        db.FileEntries.Add(expiredFile);

        db.FileShares.Add(new FileShare
        {
            Id = Guid.NewGuid(),
            FileEntryId = expiredFile.Id,
            SharedWithUserId = userA.Id,
            CanRead = true,
            ExpiresAt = DateTime.UtcNow.AddMinutes(-10) // EXPIRED!
        });
        await db.SaveChangesAsync();

        var handler = new GetSharedFilesQueryHandler(db, resolver);
        var result = await handler.Handle(new GetSharedFilesQuery(), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value!.TotalCount);
        Assert.Empty(result.Value.Items);
    }

    [Fact]
    public async Task DeletedOrBinnedFilesAreNotReturnedInSharedFiles()
    {
        var (db, tenantId, owner, userA, _) = CreateEnvironment();
        var resolver = CreateResolver(userA.Id, tenantId);

        var deletedFile = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OwnerId = owner.Id,
            Name = "DeletedDoc.pdf",
            ContentType = "application/pdf",
            SizeBytes = 20000,
            Lifecycle = FileLifecycle.Binned,
            IsDeleted = true
        };
        db.FileEntries.Add(deletedFile);

        db.FileShares.Add(new FileShare
        {
            Id = Guid.NewGuid(),
            FileEntryId = deletedFile.Id,
            SharedWithUserId = userA.Id,
            CanRead = true
        });
        await db.SaveChangesAsync();

        var handler = new GetSharedFilesQueryHandler(db, resolver);
        var result = await handler.Handle(new GetSharedFilesQuery(), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value!.TotalCount);
        Assert.Empty(result.Value.Items);
    }

    [Fact]
    public async Task InvalidRequestParameters_ReturnValidationFailure()
    {
        var (db, tenantId, _, userA, _) = CreateEnvironment();
        var resolver = CreateResolver(userA.Id, tenantId);

        var handler = new GetSharedFilesQueryHandler(db, resolver);

        var invalidPage = await handler.Handle(new GetSharedFilesQuery { PageNumber = 0 }, CancellationToken.None);
        Assert.False(invalidPage.IsSuccess);
        Assert.Equal("INVALID_LIST_REQUEST", invalidPage.Error);

        var invalidSize = await handler.Handle(new GetSharedFilesQuery { PageSize = 101 }, CancellationToken.None);
        Assert.False(invalidSize.IsSuccess);
        Assert.Equal("INVALID_LIST_REQUEST", invalidSize.Error);
    }

    [Fact]
    public async Task SearchFilterAndSort_WorksCorrectly()
    {
        var (db, tenantId, owner, userA, _) = CreateEnvironment();
        var resolver = CreateResolver(userA.Id, tenantId);

        var file1 = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OwnerId = owner.Id,
            Name = "AlphaReport.pdf",
            ContentType = "application/pdf",
            SizeBytes = 1000,
            CreatedAt = DateTime.UtcNow.AddHours(-2),
            Lifecycle = FileLifecycle.Active
        };
        var file2 = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OwnerId = owner.Id,
            Name = "BetaSheet.xlsx",
            ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            SizeBytes = 5000,
            CreatedAt = DateTime.UtcNow.AddHours(-1),
            Lifecycle = FileLifecycle.Active
        };
        db.FileEntries.AddRange(file1, file2);

        db.FileShares.AddRange(
            new FileShare { Id = Guid.NewGuid(), FileEntryId = file1.Id, SharedWithUserId = userA.Id, CanRead = true },
            new FileShare { Id = Guid.NewGuid(), FileEntryId = file2.Id, SharedWithUserId = userA.Id, CanRead = true }
        );
        await db.SaveChangesAsync();

        var handler = new GetSharedFilesQueryHandler(db, resolver);

        // Search by name
        var searchRes = await handler.Handle(new GetSharedFilesQuery { SearchTerm = "Alpha" }, CancellationToken.None);
        Assert.Equal(1, searchRes.Value!.TotalCount);
        Assert.Equal("AlphaReport.pdf", searchRes.Value.Items[0].Name);

        // Filter by fileType
        var sheetRes = await handler.Handle(new GetSharedFilesQuery { FileType = "sheet" }, CancellationToken.None);
        Assert.Equal(1, sheetRes.Value!.TotalCount);
        Assert.Equal("BetaSheet.xlsx", sheetRes.Value.Items[0].Name);

        // Sort by size ascending
        var sortRes = await handler.Handle(new GetSharedFilesQuery { SortBy = "size", SortDirection = "asc" }, CancellationToken.None);
        Assert.Equal(2, sortRes.Value!.TotalCount);
        Assert.Equal("AlphaReport.pdf", sortRes.Value.Items[0].Name);
        Assert.Equal("BetaSheet.xlsx", sortRes.Value.Items[1].Name);
    }

    [Fact]
    public async Task ShareFileCommand_And_RevokeShareCommand_Lifecycle()
    {
        var (db, tenantId, owner, userA, _) = CreateEnvironment();
        var ownerResolver = CreateResolver(owner.Id, tenantId);
        var userAResolver = CreateResolver(userA.Id, tenantId);

        var file = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OwnerId = owner.Id,
            Name = "ProjectPlan.docx",
            ContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            SizeBytes = 30000,
            Lifecycle = FileLifecycle.Active
        };
        db.FileEntries.Add(file);
        await db.SaveChangesAsync();

        var accessMock = new Mock<IFileAccessService>();
        var shareHandler = new ShareFileCommandHandler(db, ownerResolver, accessMock.Object, Mock.Of<IHandoverLockGuard>());

        // 1. Share file with userA as Editor
        var shareResult = await shareHandler.Handle(new ShareFileCommand(
            file.Id,
            userA.Email,
            "Editor"
        ), CancellationToken.None);

        Assert.True(shareResult.IsSuccess);
        Assert.NotNull(shareResult.Value);
        Assert.Equal("Editor", shareResult.Value.PermissionLevel);
        Assert.True(shareResult.Value.CanWrite);

        // 2. Verify UserA can view it
        var queryHandler = new GetSharedFilesQueryHandler(db, userAResolver);
        var queryResult = await queryHandler.Handle(new GetSharedFilesQuery(), CancellationToken.None);

        Assert.True(queryResult.IsSuccess);
        Assert.Equal(1, queryResult.Value!.TotalCount);
        Assert.Equal("ProjectPlan.docx", queryResult.Value.Items[0].Name);

        // 3. Revoke share
        var revokeHandler = new RevokeShareCommandHandler(db, ownerResolver, accessMock.Object);
        var revokeResult = await revokeHandler.Handle(new RevokeShareCommand(file.Id, userA.Id), CancellationToken.None);

        Assert.True(revokeResult.IsSuccess);

        // 4. Verify UserA can no longer view it
        var queryAfterRevoke = await queryHandler.Handle(new GetSharedFilesQuery(), CancellationToken.None);
        Assert.Equal(0, queryAfterRevoke.Value!.TotalCount);
        Assert.Empty(queryAfterRevoke.Value.Items);
    }
}
