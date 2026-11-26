using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Drive.DTOs;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace CleanArchCqrs.Tests.Drive;

public class DriveTrashTests
{
    // -----------------------------------------------------------------------
    //  Helpers
    // -----------------------------------------------------------------------

    private static User MakeUser(Guid id, Guid tenantId, Guid? deptId, string roleName)
    {
        var user = new User(tenantId, deptId, $"{id}@test.com", "A", "B", null) { Id = id };
        var role = new Role(Guid.NewGuid(), roleName, null);
        var userRole = new UserRole(Guid.NewGuid(), id, role.Id) { Role = role };
        user.UserRoles = new List<UserRole> { userRole };
        return user;
    }

    private record Sut(
        DriveTrashService Service,
        AppDbContext Db,
        Guid UserId,
        Guid TenantId,
        DriveRef Drive,
        Mock<IPhysicalMoveService> MoveMock,
        Mock<IQuotaReleaseWriter> QuotaMock,
        Mock<IStorageServiceFactory> FactoryMock,
        Mock<IStorageService> StorageMock);

    private static Sut BuildSut(string roleName = "Employee")
    {
        var db = TestDbContextFactory.Create();
        var userId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var user = MakeUser(userId, tenantId, null, roleName);
        db.Users.Add(user);
        db.SaveChanges();

        var moveMock = new Mock<IPhysicalMoveService>();
        moveMock.Setup(m => m.MoveAsync(
                It.IsAny<StorageNode>(), It.IsAny<StorageNode?>(), It.IsAny<DriveRef>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var quotaMock = new Mock<IQuotaReleaseWriter>();
        quotaMock.Setup(q => q.ReleaseAsync(It.IsAny<FileEntry>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var storageMock = new Mock<IStorageService>();
        storageMock.Setup(s => s.DeleteFolderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var factoryMock = new Mock<IStorageServiceFactory>();
        factoryMock.Setup(f => f.CreateService(It.IsAny<StorageProvider>())).Returns(storageMock.Object);

        var svc = new DriveTrashService(
            db, moveMock.Object, quotaMock.Object, factoryMock.Object,
            Mock.Of<CleanArchCqrs.Application.Features.SystemAdmin.Services.IStorageProviderAlertMonitor>(),
            Mock.Of<CleanArchCqrs.Application.Features.Quota.Locking.IQuotaLockMonitor>(),
            NullLogger<DriveTrashService>.Instance);

        var drive = new DriveRef(DriveKind.Personal, userId, tenantId, null);
        return new Sut(svc, db, userId, tenantId, drive, moveMock, quotaMock, factoryMock, storageMock);
    }

    private static Folder MakeFolder(Guid tenantId, Guid ownerId, Guid? parentId = null, string name = "Folder")
        => new Folder
        {
            Id = Guid.NewGuid(), TenantId = tenantId, Name = name,
            DriveKind = DriveKind.Personal, DriveOwnerId = ownerId,
            ParentFolderId = parentId, IsDeleted = false
        };

    private static FileEntry MakeFile(Guid tenantId, Guid ownerId, Guid? folderId = null, long size = 100)
        => new FileEntry
        {
            Id = Guid.NewGuid(), TenantId = tenantId, OwnerId = ownerId,
            Name = "file.txt", StorageKey = Guid.NewGuid().ToString(),
            ContentType = "text/plain", SizeBytes = size,
            DriveKind = DriveKind.Personal, DriveOwnerId = ownerId,
            FolderId = folderId, Lifecycle = FileLifecycle.Active
        };

    // -----------------------------------------------------------------------
    //  TrashFolder tests
    // -----------------------------------------------------------------------

    [Fact]
    public async Task TrashFolder_MarksSubtree_WithTrashedWithFolderId_FilesBinned_QuotaStillCounted()
    {
        var s = BuildSut();
        var root = MakeFolder(s.TenantId, s.UserId);
        var child = MakeFolder(s.TenantId, s.UserId, root.Id, "Child");
        var file = MakeFile(s.TenantId, s.UserId, child.Id);
        s.Db.Folders.AddRange(root, child);
        s.Db.FileEntries.Add(file);
        await s.Db.SaveChangesAsync(default);

        await s.Service.TrashFolderAsync(root.Id, s.UserId, default);

        var rootDb = await s.Db.Folders.IgnoreQueryFilters().SingleAsync(f => f.Id == root.Id);
        var childDb = await s.Db.Folders.IgnoreQueryFilters().SingleAsync(f => f.Id == child.Id);
        var fileDb = await s.Db.FileEntries.IgnoreQueryFilters().SingleAsync(f => f.Id == file.Id);

        rootDb.IsDeleted.Should().BeTrue();
        rootDb.TrashedWithFolderId.Should().BeNull();

        childDb.IsDeleted.Should().BeTrue();
        childDb.TrashedWithFolderId.Should().Be(root.Id);

        fileDb.Lifecycle.Should().Be(FileLifecycle.Binned);
        fileDb.TrashedWithFolderId.Should().Be(root.Id);
        fileDb.QuotaReleasedAt.Should().BeNull(); // quota NOT released on trash

        s.QuotaMock.Verify(q => q.ReleaseAsync(It.IsAny<FileEntry>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task TrashFolder_KeepsPreviouslyTrashedChildIndependent()
    {
        var s = BuildSut();
        var root = MakeFolder(s.TenantId, s.UserId);
        var child = MakeFolder(s.TenantId, s.UserId, root.Id, "PreTrashed");
        // Child was already trashed independently before root
        child.IsDeleted = true;
        child.DeletedAt = DateTime.UtcNow.AddDays(-3);
        child.TrashedWithFolderId = null; // independently trashed
        s.Db.Folders.AddRange(root, child);
        await s.Db.SaveChangesAsync(default);

        await s.Service.TrashFolderAsync(root.Id, s.UserId, default);

        var childDb = await s.Db.Folders.IgnoreQueryFilters().SingleAsync(f => f.Id == child.Id);
        // Should remain independently trashed
        childDb.TrashedWithFolderId.Should().BeNull();
    }

    // -----------------------------------------------------------------------
    //  RestoreFolder tests
    // -----------------------------------------------------------------------

    [Fact]
    public async Task RestoreFolder_RestoresOnlyItemsTrashedWithIt()
    {
        var s = BuildSut();
        var root = MakeFolder(s.TenantId, s.UserId);
        root.IsDeleted = true;
        root.DeletedAt = DateTime.UtcNow.AddDays(-1);
        var child = MakeFolder(s.TenantId, s.UserId, root.Id);
        child.IsDeleted = true;
        child.DeletedAt = DateTime.UtcNow.AddDays(-1);
        child.TrashedWithFolderId = root.Id;
        var independent = MakeFolder(s.TenantId, s.UserId, root.Id, "Independent");
        independent.IsDeleted = true;
        independent.DeletedAt = DateTime.UtcNow.AddDays(-5);
        independent.TrashedWithFolderId = null; // was trashed before root

        s.Db.Folders.AddRange(root, child, independent);
        await s.Db.SaveChangesAsync(default);

        await s.Service.RestoreFolderAsync(root.Id, default);

        var rootDb = await s.Db.Folders.IgnoreQueryFilters().SingleAsync(f => f.Id == root.Id);
        var childDb = await s.Db.Folders.IgnoreQueryFilters().SingleAsync(f => f.Id == child.Id);
        var indepDb = await s.Db.Folders.IgnoreQueryFilters().SingleAsync(f => f.Id == independent.Id);

        rootDb.IsDeleted.Should().BeFalse();
        childDb.IsDeleted.Should().BeFalse();
        indepDb.IsDeleted.Should().BeTrue(); // not restored — trashed independently
    }

    [Fact]
    public async Task RestoreFolder_ParentTrashed_MovesToDriveRoot()
    {
        var s = BuildSut();
        var parent = MakeFolder(s.TenantId, s.UserId);
        parent.IsDeleted = true;
        parent.DeletedAt = DateTime.UtcNow.AddDays(-2);
        var folder = MakeFolder(s.TenantId, s.UserId, parent.Id);
        folder.IsDeleted = true;
        folder.DeletedAt = DateTime.UtcNow.AddDays(-1);
        s.Db.Folders.AddRange(parent, folder);
        await s.Db.SaveChangesAsync(default);

        await s.Service.RestoreFolderAsync(folder.Id, default);

        var folderDb = await s.Db.Folders.IgnoreQueryFilters().SingleAsync(f => f.Id == folder.Id);
        folderDb.ParentFolderId.Should().BeNull();

        s.MoveMock.Verify(m => m.MoveAsync(
            StorageNode.ForFolder(folder.Id), null, It.IsAny<DriveRef>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RestoreFolder_NameClash_GetsSuffix()
    {
        var s = BuildSut();
        var existing = MakeFolder(s.TenantId, s.UserId, null, "MyFolder");
        var restoring = MakeFolder(s.TenantId, s.UserId, null, "MyFolder");
        restoring.IsDeleted = true;
        restoring.DeletedAt = DateTime.UtcNow.AddDays(-1);
        s.Db.Folders.AddRange(existing, restoring);
        await s.Db.SaveChangesAsync(default);

        await s.Service.RestoreFolderAsync(restoring.Id, default);

        var folderDb = await s.Db.Folders.IgnoreQueryFilters().SingleAsync(f => f.Id == restoring.Id);
        folderDb.Name.Should().Be("MyFolder (2)");
    }

    [Fact]
    public async Task RestoreFolder_ParentTrashed_MovesPhysicallyToDriveRoot()
    {
        var s = BuildSut();
        var parent = MakeFolder(s.TenantId, s.UserId);
        parent.IsDeleted = true;
        var child = MakeFolder(s.TenantId, s.UserId, parent.Id);
        child.IsDeleted = true;
        child.DeletedAt = DateTime.UtcNow;
        s.Db.Folders.AddRange(parent, child);
        await s.Db.SaveChangesAsync(default);

        await s.Service.RestoreFolderAsync(child.Id, default);

        s.MoveMock.Verify(m => m.MoveAsync(
            StorageNode.ForFolder(child.Id), null, It.IsAny<DriveRef>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    // -----------------------------------------------------------------------
    //  PurgeFolder tests
    // -----------------------------------------------------------------------

    [Fact]
    public async Task PurgeFolder_ReleasesQuotaOnRecordedAllocations_DeletesRows()
    {
        var s = BuildSut();
        var folder = MakeFolder(s.TenantId, s.UserId);
        folder.IsDeleted = true;
        folder.DeletedAt = DateTime.UtcNow.AddDays(-5);
        var file = MakeFile(s.TenantId, s.UserId, folder.Id);
        file.Lifecycle = FileLifecycle.Binned;
        file.IsDeleted = true;
        file.TrashedWithFolderId = folder.Id;
        file.QuotaAllocationId = Guid.NewGuid(); // must be set so ReleaseAsync is called
        s.Db.Folders.Add(folder);
        s.Db.FileEntries.Add(file);
        await s.Db.SaveChangesAsync(default);

        await s.Service.PurgeFolderAsync(folder.Id, default);

        s.QuotaMock.Verify(q => q.ReleaseAsync(It.IsAny<FileEntry>(), It.IsAny<CancellationToken>()), Times.Once);

        var folderExists = await s.Db.Folders.IgnoreQueryFilters().AnyAsync(f => f.Id == folder.Id);
        folderExists.Should().BeFalse();
    }

    [Fact]
    public async Task PurgeFolder_CallsDeleteFolderOnEachProviderMapping()
    {
        var s = BuildSut();
        var provider = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "P", Type = StorageProviderType.GoogleDrive,
            ConfigEncrypted = "{}", IsActive = true
        };
        var folder = MakeFolder(s.TenantId, s.UserId);
        folder.IsDeleted = true;
        folder.DeletedAt = DateTime.UtcNow.AddDays(-5);
        var extFolder = new ExternalFolder
        {
            Id = Guid.NewGuid(), TenantId = s.TenantId, StorageProviderId = provider.Id,
            NodeKind = ExternalFolderNodeKind.Folder, NodeId = folder.Id,
            ExternalFolderId = "ext-abc"
        };
        s.Db.StorageProviders.Add(provider);
        s.Db.Folders.Add(folder);
        s.Db.ExternalFolders.Add(extFolder);
        await s.Db.SaveChangesAsync(default);

        await s.Service.PurgeFolderAsync(folder.Id, default);

        s.StorageMock.Verify(st => st.DeleteFolderAsync("ext-abc", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task PurgeFolder_ProviderDeleteFails_StillCommitsDb()
    {
        var s = BuildSut();
        var provider = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "P", Type = StorageProviderType.GoogleDrive,
            ConfigEncrypted = "{}", IsActive = true
        };
        var folder = MakeFolder(s.TenantId, s.UserId);
        folder.IsDeleted = true;
        folder.DeletedAt = DateTime.UtcNow.AddDays(-5);
        var extFolder = new ExternalFolder
        {
            Id = Guid.NewGuid(), TenantId = s.TenantId, StorageProviderId = provider.Id,
            NodeKind = ExternalFolderNodeKind.Folder, NodeId = folder.Id,
            ExternalFolderId = "fail-ext"
        };
        s.Db.StorageProviders.Add(provider);
        s.Db.Folders.Add(folder);
        s.Db.ExternalFolders.Add(extFolder);
        await s.Db.SaveChangesAsync(default);

        s.StorageMock.Setup(st => st.DeleteFolderAsync("fail-ext", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("Provider error"));

        // Should not throw
        await s.Service.PurgeFolderAsync(folder.Id, default);

        // DB row deleted
        var folderExists = await s.Db.Folders.IgnoreQueryFilters().AnyAsync(f => f.Id == folder.Id);
        folderExists.Should().BeFalse();
    }

    [Fact]
    public async Task PurgeFolder_IndependentlyTrashedChild_IsMovedToRootPhysically_AndKeepsDeletedAt()
    {
        var s = BuildSut();
        var root = MakeFolder(s.TenantId, s.UserId);
        root.IsDeleted = true;
        root.DeletedAt = DateTime.UtcNow.AddDays(-5);
        var child = MakeFolder(s.TenantId, s.UserId, root.Id, "IndepChild");
        var originalDeletedAt = DateTime.UtcNow.AddDays(-10);
        child.IsDeleted = true;
        child.DeletedAt = originalDeletedAt;
        child.TrashedWithFolderId = null; // independently trashed before root

        s.Db.Folders.AddRange(root, child);
        await s.Db.SaveChangesAsync(default);

        await s.Service.PurgeFolderAsync(root.Id, default);

        // Root folder is purged
        var rootExists = await s.Db.Folders.IgnoreQueryFilters().AnyAsync(f => f.Id == root.Id);
        rootExists.Should().BeFalse();

        // Child folder is rescued and still exists
        var childDb = await s.Db.Folders.IgnoreQueryFilters().SingleAsync(f => f.Id == child.Id);
        childDb.IsDeleted.Should().BeTrue();
        childDb.ParentFolderId.Should().BeNull(); // moved to root
        childDb.DeletedAt.Should().BeCloseTo(originalDeletedAt, TimeSpan.FromSeconds(1)); // kept original

        // Physical move was called for the child
        s.MoveMock.Verify(m => m.MoveAsync(
            StorageNode.ForFolder(child.Id), null, It.IsAny<DriveRef>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    // -----------------------------------------------------------------------
    //  FileMutationService integration (reject TrashedWithFolderId)
    // -----------------------------------------------------------------------

    [Fact]
    public async Task FileRestore_WhenTrashedWithFolder_Rejected()
    {
        // FileMutationService.ChangeLifecycleAsync must throw AuthorizationChangedException
        // when the file has TrashedWithFolderId != null — files trashed with a folder cannot
        // be restored independently; only folder restore logic may touch them.
        using var db = TestDbContextFactory.Create();
        var f = new FileMutationFixture(db);
        var folderId = Guid.NewGuid();
        var file = new FileEntry
        {
            TenantId = f.User.TenantId!.Value, OwnerId = f.User.Id,
            Lifecycle = FileLifecycle.Binned, IsDeleted = true,
            TrashedWithFolderId = folderId // trashed with a folder
        };
        db.FileEntries.Add(file);
        await db.SaveChangesAsync();

        var act = async () => await f.Service.ChangeLifecycleAsync(file.Id, FileLifecycle.Active, "restore-trashed-with-folder", default);
        await act.Should().ThrowAsync<AuthorizationChangedException>();

        // File must remain Binned
        file.Lifecycle.Should().Be(FileLifecycle.Binned);
    }

    [Fact]
    public async Task FileRestore_FolderGone_MovesToRoot_PhysicallyToo()
    {
        // FileMutationService.ChangeLifecycleAsync: when restoring a standalone-binned file
        // (TrashedWithFolderId == null) whose FolderId points to a deleted folder,
        // the file's FolderId must be set to null AND IStorageService.MoveItemAsync called
        // with (file.StorageKey, rootExternalFolderId).
        using var db = TestDbContextFactory.Create();
        var f = new FileMutationFixture(db);

        var providerId = Guid.NewGuid();
        const string rootExternalId = "ext-root-folder-id";
        const string fileStorageKey = "provider-file-key-abc";

        // Configure ExternalFolderService mock to return a root folder id
        f.ExternalFolderServiceMock
            .Setup(e => e.FindAsync(providerId, StorageNode.DriveRoot(DriveKind.Personal, f.User.Id), It.IsAny<CancellationToken>()))
            .ReturnsAsync(rootExternalId);

        // Create a deleted folder as the file's parent
        var deletedFolder = new Folder
        {
            Id = Guid.NewGuid(), TenantId = f.User.TenantId!.Value, Name = "deleted-parent",
            DriveKind = DriveKind.Personal, DriveOwnerId = f.User.Id, IsDeleted = true
        };
        var provider = new StorageProvider
        {
            Id = providerId, Name = "P", Type = StorageProviderType.GoogleDrive,
            ConfigEncrypted = "{}", IsActive = true
        };
        db.StorageProviders.Add(provider);
        db.Folders.Add(deletedFolder);

        var file = new FileEntry
        {
            TenantId = f.User.TenantId!.Value, OwnerId = f.User.Id,
            DriveKind = DriveKind.Personal, DriveOwnerId = f.User.Id,
            Lifecycle = FileLifecycle.Binned, IsDeleted = true,
            FolderId = deletedFolder.Id,
            TrashedWithFolderId = null, // standalone-binned, not trashed with folder
            StorageKey = fileStorageKey,
            StorageProviderId = providerId
        };
        db.FileEntries.Add(file);
        await db.SaveChangesAsync();

        await f.Service.ChangeLifecycleAsync(file.Id, FileLifecycle.Active, "restore-folder-gone", default);

        var fileDb = await db.FileEntries.IgnoreQueryFilters().SingleAsync(x => x.Id == file.Id);
        fileDb.FolderId.Should().BeNull();
        fileDb.Lifecycle.Should().Be(FileLifecycle.Active);

        f.StorageServiceMock.Verify(s => s.MoveItemAsync(fileStorageKey, rootExternalId, CancellationToken.None), Times.Once);
    }

    // -----------------------------------------------------------------------
    //  ListAsync tests
    // -----------------------------------------------------------------------

    [Fact]
    public async Task ListTrash_ShowsTopLevelOnly_WithDaysLeft()
    {
        var s = BuildSut();
        var deletedAt = DateTime.UtcNow.AddDays(-10.5);
        var folder = MakeFolder(s.TenantId, s.UserId);
        folder.IsDeleted = true;
        folder.DeletedAt = deletedAt;
        var hiddenChild = MakeFolder(s.TenantId, s.UserId, folder.Id, "Hidden");
        hiddenChild.IsDeleted = true;
        hiddenChild.DeletedAt = deletedAt;
        hiddenChild.TrashedWithFolderId = folder.Id; // should NOT appear in list

        s.Db.Folders.AddRange(folder, hiddenChild);
        await s.Db.SaveChangesAsync(default);

        var now = DateTime.UtcNow;
        var items = await s.Service.ListAsync(DriveKind.Personal, s.UserId, now, default);

        items.Should().HaveCount(1);
        items[0].Id.Should().Be(folder.Id);
        items[0].DaysLeft.Should().Be(20); // 30 - floor(10.5) = 30 - 10 = 20
    }

    // -----------------------------------------------------------------------
    //  EmptyTrash test
    // -----------------------------------------------------------------------

    [Fact]
    public async Task EmptyTrash_PurgesAllTopLevelItems()
    {
        var s = BuildSut();
        var f1 = MakeFolder(s.TenantId, s.UserId);
        f1.IsDeleted = true; f1.DeletedAt = DateTime.UtcNow;
        var f2 = MakeFolder(s.TenantId, s.UserId);
        f2.IsDeleted = true; f2.DeletedAt = DateTime.UtcNow;
        var child = MakeFolder(s.TenantId, s.UserId, f1.Id);
        child.IsDeleted = true; child.DeletedAt = DateTime.UtcNow;
        child.TrashedWithFolderId = f1.Id;
        s.Db.Folders.AddRange(f1, f2, child);
        await s.Db.SaveChangesAsync(default);

        // Call purge on each top-level item (as EmptyTrashCommandHandler does)
        var topFolderIds = await s.Db.Folders.IgnoreQueryFilters()
            .Where(f => f.DriveKind == DriveKind.Personal && f.DriveOwnerId == s.UserId
                        && f.IsDeleted && f.TrashedWithFolderId == null)
            .Select(f => f.Id).ToListAsync();

        foreach (var id in topFolderIds)
            await s.Service.PurgeFolderAsync(id, default);

        var remaining = await s.Db.Folders.IgnoreQueryFilters().CountAsync();
        remaining.Should().Be(0);
    }

    // -----------------------------------------------------------------------
    //  Purge quota release tests
    // -----------------------------------------------------------------------

    [Fact]
    public async Task PurgeFile_WithoutAllocation_CallsReleaseOnce()
    {
        var s = BuildSut();
        var file = MakeFile(s.TenantId, s.UserId);
        file.Lifecycle = FileLifecycle.Binned;
        file.IsDeleted = true;
        // Không gán QuotaAllocationId để kiểm tra đường file cũ
        s.Db.FileEntries.Add(file);
        await s.Db.SaveChangesAsync(default);

        await s.Service.PurgeFileAsync(file.Id, default);

        s.QuotaMock.Verify(q => q.ReleaseAsync(It.IsAny<FileEntry>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task PurgeFolder_NestedFiles_ReleasesEachFileOnce()
    {
        var s = BuildSut();
        var root = MakeFolder(s.TenantId, s.UserId);
        root.IsDeleted = true;
        root.DeletedAt = DateTime.UtcNow.AddDays(-5);
        var child = MakeFolder(s.TenantId, s.UserId, root.Id, "Sub");
        child.IsDeleted = true;
        child.DeletedAt = DateTime.UtcNow.AddDays(-5);
        child.TrashedWithFolderId = root.Id;

        var file1 = MakeFile(s.TenantId, s.UserId, root.Id);
        file1.Lifecycle = FileLifecycle.Binned;
        file1.IsDeleted = true;
        file1.TrashedWithFolderId = root.Id;

        var file2 = MakeFile(s.TenantId, s.UserId, child.Id);
        file2.Lifecycle = FileLifecycle.Binned;
        file2.IsDeleted = true;
        file2.TrashedWithFolderId = root.Id;

        var file3 = MakeFile(s.TenantId, s.UserId, child.Id);
        file3.Lifecycle = FileLifecycle.Binned;
        file3.IsDeleted = true;
        file3.TrashedWithFolderId = root.Id;

        s.Db.Folders.AddRange(root, child);
        s.Db.FileEntries.AddRange(file1, file2, file3);
        await s.Db.SaveChangesAsync(default);

        await s.Service.PurgeFolderAsync(root.Id, default);

        // 3 file binned cùng folder → ReleaseAsync gọi đúng 3 lần
        s.QuotaMock.Verify(q => q.ReleaseAsync(It.IsAny<FileEntry>(), It.IsAny<CancellationToken>()), Times.Exactly(3));
    }

    [Fact]
    public async Task PurgeFolder_RetryAfterRelease_DoesNotReleaseTwice()
    {
        var s = BuildSut();
        var folder = MakeFolder(s.TenantId, s.UserId);
        folder.IsDeleted = true;
        folder.DeletedAt = DateTime.UtcNow.AddDays(-5);
        var file = MakeFile(s.TenantId, s.UserId, folder.Id);
        file.Lifecycle = FileLifecycle.Binned;
        file.IsDeleted = true;
        file.TrashedWithFolderId = folder.Id;
        s.Db.Folders.Add(folder);
        s.Db.FileEntries.Add(file);
        await s.Db.SaveChangesAsync(default);

        // Lần 1: thành công
        await s.Service.PurgeFolderAsync(folder.Id, default);

        // Lần 2: folder đã bị xoá → ném ngoại lệ
        var act = async () => await s.Service.PurgeFolderAsync(folder.Id, default);
        await act.Should().ThrowAsync<Exception>();

        // Tổng số lần ReleaseAsync vẫn bằng số file (1 lần)
        s.QuotaMock.Verify(q => q.ReleaseAsync(It.IsAny<FileEntry>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    // -----------------------------------------------------------------------
    //  Access denied test
    // -----------------------------------------------------------------------

    [Fact]
    public async Task TrashOps_OnOtherUsersDrive_Denied()
    {
        var db = TestDbContextFactory.Create();
        var userId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();

        var user = MakeUser(userId, tenantId, null, "Employee");
        db.Users.Add(user);
        db.SaveChanges();

        var currentUserMock = new Mock<ICurrentUserService>();
        currentUserMock.Setup(s => s.IsAuthenticated).Returns(true);
        currentUserMock.Setup(s => s.UserId).Returns(userId);

        var driveAccess = new DriveAccessService(currentUserMock.Object, db, new Mock<IDepartmentAuthority>().Object);

        // Attempt to manage other user's drive should throw DriveAccessDeniedException
        var act = async () => await driveAccess.EnsureCanManageAsync(DriveKind.Personal, otherUserId, default);
        await act.Should().ThrowAsync<DriveAccessDeniedException>();
    }

    // -----------------------------------------------------------------------
    //  Hien trang thai xoa tren cloud
    //
    //  Bam xoa vinh vien chuyen file sang Lifecycle=Purging, nhung truoc day Purging bi loai
    //  khoi danh sach nen file BIEN MAT ngay — nguoi dung tin la xong, trong khi file van chiem
    //  dung luong that tren cloud den khi worker xoa duoc. Hai file ket o Purging 29 tieng da
    //  khong ai phat hien duoc dung vi vay. Chi khi Purged moi duoc bien mat.
    // -----------------------------------------------------------------------

    private static FileEntry MakeTrashedFile(Guid tenantId, Guid ownerId, FileLifecycle lifecycle)
    {
        var file = MakeFile(tenantId, ownerId);
        file.Lifecycle = lifecycle;
        file.IsDeleted = true;
        file.DeletedAt = DateTime.UtcNow.AddHours(-2);
        file.TrashedWithFolderId = null;
        return file;
    }

    [Fact]
    public async Task ListTrash_FileDangPurging_VanHienKemCoDangXoaTrenCloud()
    {
        var s = BuildSut();
        s.Db.FileEntries.Add(MakeTrashedFile(s.TenantId, s.UserId, FileLifecycle.Purging));
        await s.Db.SaveChangesAsync(default);

        var items = await s.Service.ListAsync(DriveKind.Personal, s.UserId, DateTime.UtcNow, default);

        var item = items.Should().ContainSingle().Subject;
        item.Kind.Should().Be(TrashItemKind.File);
        item.CloudDeletePending.Should().BeTrue();
    }

    [Fact]
    public async Task ListTrash_FileBinned_ThiKhongCoCoDangXoa()
    {
        var s = BuildSut();
        s.Db.FileEntries.Add(MakeTrashedFile(s.TenantId, s.UserId, FileLifecycle.Binned));
        await s.Db.SaveChangesAsync(default);

        var items = await s.Service.ListAsync(DriveKind.Personal, s.UserId, DateTime.UtcNow, default);

        items.Should().ContainSingle().Which.CloudDeletePending.Should().BeFalse();
    }

    [Fact]
    public async Task ListTrash_FileDaPurged_ThiKhongConTrongThungRac()
    {
        var s = BuildSut();
        s.Db.FileEntries.Add(MakeTrashedFile(s.TenantId, s.UserId, FileLifecycle.Purged));
        await s.Db.SaveChangesAsync(default);

        var items = await s.Service.ListAsync(DriveKind.Personal, s.UserId, DateTime.UtcNow, default);

        items.Should().BeEmpty();
    }

    [Fact]
    public async Task ListTrash_BinnedVaPurging_HienCaHai_PhanBietDungCo()
    {
        var s = BuildSut();
        s.Db.FileEntries.AddRange(
            MakeTrashedFile(s.TenantId, s.UserId, FileLifecycle.Binned),
            MakeTrashedFile(s.TenantId, s.UserId, FileLifecycle.Purging),
            MakeTrashedFile(s.TenantId, s.UserId, FileLifecycle.Purged));
        await s.Db.SaveChangesAsync(default);

        var items = await s.Service.ListAsync(DriveKind.Personal, s.UserId, DateTime.UtcNow, default);

        items.Should().HaveCount(2);
        items.Should().ContainSingle(x => x.CloudDeletePending);
        items.Should().ContainSingle(x => !x.CloudDeletePending);
    }
}
