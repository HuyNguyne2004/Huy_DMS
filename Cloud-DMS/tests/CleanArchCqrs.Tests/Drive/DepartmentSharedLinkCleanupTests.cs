using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Drive;
using CleanArchCqrs.Application.Features.Drive.Commands.TrashFolder;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace CleanArchCqrs.Tests.Drive;

public class DepartmentSharedLinkCleanupTests
{
    // -----------------------------------------------------------------------
    //  Helpers
    // -----------------------------------------------------------------------

    private static User MakeUser(Guid id, Guid tenantId, Guid? deptId, string roleName = "Employee")
    {
        var user = new User(tenantId, deptId, $"{id}@test.com", "A", "B", null) { Id = id };
        var role = new Role(Guid.NewGuid(), roleName, null);
        var userRole = new UserRole(Guid.NewGuid(), id, role.Id) { Role = role };
        user.UserRoles = new List<UserRole> { userRole };
        return user;
    }

    private static FileEntry MakePersonalFile(Guid tenantId, Guid ownerId, Guid? folderId = null)
        => new FileEntry
        {
            Id = Guid.NewGuid(),
            Name = "file.txt",
            SizeBytes = 100,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = ownerId,
            TenantId = tenantId,
            FolderId = folderId,
        };

    private static Folder MakePersonalFolder(Guid tenantId, Guid ownerId, Guid? parentId = null)
        => new Folder
        {
            Id = Guid.NewGuid(),
            Name = "Folder",
            DriveKind = DriveKind.Personal,
            DriveOwnerId = ownerId,
            TenantId = tenantId,
            ParentFolderId = parentId,
        };

    private static Folder MakeDeptSharedFolder(Guid tenantId, Guid deptId, Guid? parentId = null)
        => new Folder
        {
            Id = Guid.NewGuid(),
            Name = "Shared",
            DriveKind = DriveKind.DepartmentShared,
            DriveOwnerId = deptId,
            TenantId = tenantId,
            ParentFolderId = parentId,
        };

    private static DepartmentSharedLink MakeLink(Guid tenantId, Guid deptId, Guid fileId, Guid sharedByUserId, Guid? targetFolderId = null)
        => new DepartmentSharedLink
        {
            TenantId = tenantId,
            DepartmentId = deptId,
            FileEntryId = fileId,
            SharedByUserId = sharedByUserId,
            TargetFolderId = targetFolderId,
        };

    // Build TrashFolderCommandHandler with real cleaner and a mock IDriveTrashService that calls SaveChanges
    private static (TrashFolderCommandHandler Handler, DepartmentSharedLinkCleaner Cleaner) BuildTrashHandler(
        AppDbContext db, DriveKind folderKind, Guid folderOwnerId, Guid userId, Guid tenantId, Guid? deptId = null)
    {
        var cleaner = new DepartmentSharedLinkCleaner(db);

        var driveAccessMock = new Mock<IDriveAccessService>();
        driveAccessMock
            .Setup(d => d.EnsureCanManageAsync(It.IsAny<DriveKind>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DriveRef(folderKind, folderOwnerId, tenantId, deptId));

        var deptAuthMock = new Mock<IDepartmentAuthority>();
        deptAuthMock
            .Setup(d => d.EnsureCanActAsLeadAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CleanArchCqrs.Application.Features.Departments.Services.DepartmentActingRole.Lead);
        deptAuthMock
            .Setup(d => d.AddInterimAuditIfNeeded(It.IsAny<CleanArchCqrs.Application.Features.Departments.Services.DepartmentActingRole>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>()));

        // Real DriveTrashService that calls db.SaveChangesAsync
        var moveMock = new Mock<IPhysicalMoveService>();
        moveMock.Setup(m => m.MoveAsync(It.IsAny<StorageNode>(), It.IsAny<StorageNode?>(), It.IsAny<DriveRef>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var quotaMock = new Mock<IQuotaReleaseWriter>();
        quotaMock.Setup(q => q.ReleaseAsync(It.IsAny<FileEntry>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var storageMock = new Mock<IStorageService>();
        storageMock.Setup(s => s.DeleteFolderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var factoryMock = new Mock<IStorageServiceFactory>();
        factoryMock.Setup(f => f.CreateService(It.IsAny<StorageProvider>())).Returns(storageMock.Object);

        var trashSvc = new DriveTrashService(db, moveMock.Object, quotaMock.Object, factoryMock.Object,
            Mock.Of<CleanArchCqrs.Application.Features.SystemAdmin.Services.IStorageProviderAlertMonitor>(),
            Mock.Of<CleanArchCqrs.Application.Features.Quota.Locking.IQuotaLockMonitor>(),
            NullLogger<DriveTrashService>.Instance);

        var currentUserMock = new Mock<ICurrentUserService>();
        currentUserMock.Setup(s => s.UserId).Returns(userId);

        var lockGuardMock = new Mock<IHandoverLockGuard>();
        lockGuardMock.Setup(g => g.EnsureNotLockedAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var handler = new TrashFolderCommandHandler(
            db, driveAccessMock.Object, deptAuthMock.Object, trashSvc, currentUserMock.Object, lockGuardMock.Object, cleaner);

        return (handler, cleaner);
    }

    // -----------------------------------------------------------------------
    //  Tests
    // -----------------------------------------------------------------------

    [Fact]
    public async Task TrashFile_RemovesLink()
    {
        using var db = TestDbContextFactory.Create();
        var cleaner = new DepartmentSharedLinkCleaner(db);
        var f = new FileMutationFixture(db, linkCleaner: cleaner);

        var deptId = Guid.NewGuid();
        var file = new FileEntry
        {
            TenantId = f.User.TenantId!.Value,
            OwnerId = f.User.Id,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = f.User.Id,
        };
        db.FileEntries.Add(file);
        var link = MakeLink(f.User.TenantId.Value, deptId, file.Id, f.User.Id);
        db.DepartmentSharedLinks.Add(link);
        await db.SaveChangesAsync();

        await f.Service.ChangeLifecycleAsync(file.Id, FileLifecycle.Binned, $"trash-{file.Id:N}", default);

        db.DepartmentSharedLinks.Any(l => l.FileEntryId == file.Id).Should().BeFalse("link must be removed when file is binned");
        var binned = await db.FileEntries.IgnoreQueryFilters().SingleAsync(e => e.Id == file.Id);
        binned.Lifecycle.Should().Be(FileLifecycle.Binned, "file should be in bin");
    }

    [Fact]
    public async Task RestoreFile_DoesNotRecreateLink()
    {
        using var db = TestDbContextFactory.Create();
        var cleaner = new DepartmentSharedLinkCleaner(db);
        var f = new FileMutationFixture(db, linkCleaner: cleaner);

        var deptId = Guid.NewGuid();
        var file = new FileEntry
        {
            TenantId = f.User.TenantId!.Value,
            OwnerId = f.User.Id,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = f.User.Id,
        };
        db.FileEntries.Add(file);
        var link = MakeLink(f.User.TenantId.Value, deptId, file.Id, f.User.Id);
        db.DepartmentSharedLinks.Add(link);
        await db.SaveChangesAsync();

        // Trash the file (removes link)
        await f.Service.ChangeLifecycleAsync(file.Id, FileLifecycle.Binned, $"trash-{file.Id:N}", default);
        db.DepartmentSharedLinks.Any(l => l.FileEntryId == file.Id).Should().BeFalse();

        // Restore the file - link should NOT be recreated
        await f.Service.ChangeLifecycleAsync(file.Id, FileLifecycle.Active, $"restore-{file.Id:N}", default);

        db.DepartmentSharedLinks.Any(l => l.FileEntryId == file.Id).Should().BeFalse("restoring must not recreate the link");
        var restored = await db.FileEntries.IgnoreQueryFilters().SingleAsync(e => e.Id == file.Id);
        restored.Lifecycle.Should().Be(FileLifecycle.Active);
    }

    [Fact]
    public async Task TrashPersonalFolder_RemovesLinksOfFilesInside()
    {
        using var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var user = MakeUser(userId, tenantId, deptId);
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var folder = MakePersonalFolder(tenantId, userId);
        db.Folders.Add(folder);
        var file = MakePersonalFile(tenantId, userId, folder.Id);
        db.FileEntries.Add(file);
        var link = MakeLink(tenantId, deptId, file.Id, userId);
        db.DepartmentSharedLinks.Add(link);
        await db.SaveChangesAsync();

        var (handler, _) = BuildTrashHandler(db, DriveKind.Personal, userId, userId, tenantId);
        var result = await handler.Handle(new TrashFolderCommand(folder.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        db.DepartmentSharedLinks.Any(l => l.FileEntryId == file.Id).Should().BeFalse("link must be removed when personal folder is trashed");
        var softDeleted = await db.Folders.IgnoreQueryFilters().SingleAsync(fo => fo.Id == folder.Id);
        softDeleted.IsDeleted.Should().BeTrue();
    }

    [Fact]
    public async Task TrashSharedFolder_RemovesLinksTargetingSubtree_FilesUntouched()
    {
        using var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var user = MakeUser(userId, tenantId, deptId);
        db.Users.Add(user);
        await db.SaveChangesAsync();

        // Shared folder tree: parent → child
        var parentFolder = MakeDeptSharedFolder(tenantId, deptId);
        var childFolder = MakeDeptSharedFolder(tenantId, deptId, parentFolder.Id);
        db.Folders.Add(parentFolder);
        db.Folders.Add(childFolder);

        // A personal file (unrelated drive), link targets the child folder
        var personalFile = MakePersonalFile(tenantId, userId);
        db.FileEntries.Add(personalFile);
        var link = MakeLink(tenantId, deptId, personalFile.Id, userId, targetFolderId: childFolder.Id);
        db.DepartmentSharedLinks.Add(link);
        await db.SaveChangesAsync();

        var (handler, _) = BuildTrashHandler(db, DriveKind.DepartmentShared, deptId, userId, tenantId, deptId);
        var result = await handler.Handle(new TrashFolderCommand(parentFolder.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        db.DepartmentSharedLinks.Any(l => l.TargetFolderId == childFolder.Id).Should().BeFalse("link targeting sub-folder must be removed");
        // Personal file must NOT be deleted
        var pf = await db.FileEntries.IgnoreQueryFilters().SingleAsync(e => e.Id == personalFile.Id);
        pf.IsDeleted.Should().BeFalse("personal file must not be touched when shared folder is trashed");
    }

    [Fact]
    public async Task PermanentDelete_RemovesLink()
    {
        using var db = TestDbContextFactory.Create();
        var cleaner = new DepartmentSharedLinkCleaner(db);
        var f = new FileMutationFixture(db, linkCleaner: cleaner);

        var deptId = Guid.NewGuid();
        var file = new FileEntry
        {
            TenantId = f.User.TenantId!.Value,
            OwnerId = f.User.Id,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = f.User.Id,
            Lifecycle = FileLifecycle.Binned,
            IsDeleted = true,
        };
        db.FileEntries.Add(file);
        var link = MakeLink(f.User.TenantId.Value, deptId, file.Id, f.User.Id);
        db.DepartmentSharedLinks.Add(link);
        await db.SaveChangesAsync();

        await f.Service.ChangeLifecycleAsync(file.Id, FileLifecycle.Purging, $"purge-{file.Id:N}", default);

        db.DepartmentSharedLinks.Any(l => l.FileEntryId == file.Id).Should().BeFalse("link must be removed on permanent delete");
        var purged = await db.FileEntries.IgnoreQueryFilters().SingleAsync(e => e.Id == file.Id);
        purged.Lifecycle.Should().Be(FileLifecycle.Purging);
    }
}
