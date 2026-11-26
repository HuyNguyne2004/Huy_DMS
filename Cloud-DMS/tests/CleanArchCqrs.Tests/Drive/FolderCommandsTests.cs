using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Drive.Commands.CreateFolder;
using CleanArchCqrs.Application.Features.Drive.Commands.MoveFile;
using CleanArchCqrs.Application.Features.Drive.Commands.MoveFolder;
using CleanArchCqrs.Application.Features.Drive.Commands.RenameFolder;
using CleanArchCqrs.Application.Features.Drive.Queries.GetDriveChildren;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.Commands.ManageAccess;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace CleanArchCqrs.Tests.Drive;

public class FolderCommandsTests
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

    private static (CreateFolderCommandHandler handler, AppDbContext db, Guid userId, DriveRef drive)
        BuildCreateSut(string roleName = "Employee", Guid? deptId = null)
    {
        var db = TestDbContextFactory.Create();
        var userId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var user = MakeUser(userId, tenantId, deptId, roleName);
        db.Users.Add(user);
        db.SaveChanges();

        var currentUserMock = new Mock<ICurrentUserService>();
        currentUserMock.Setup(s => s.IsAuthenticated).Returns(true);
        currentUserMock.Setup(s => s.UserId).Returns(userId);

        var driveAccessService = new DriveAccessService(currentUserMock.Object, db, new Mock<IDepartmentAuthority>().Object);
        var handler = new CreateFolderCommandHandler(db, driveAccessService, currentUserMock.Object, new Mock<IDepartmentAuthority>().Object, new Mock<IHandoverLockGuard>().Object);
        var drive = new DriveRef(DriveKind.Personal, userId, tenantId, deptId);
        return (handler, db, userId, drive);
    }

    private static (MoveFolderCommandHandler handler, AppDbContext db, Guid userId, Guid tenantId)
        BuildMoveSut(string roleName = "Employee")
    {
        var db = TestDbContextFactory.Create();
        var userId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var user = MakeUser(userId, tenantId, null, roleName);
        db.Users.Add(user);
        db.SaveChanges();

        var currentUserMock = new Mock<ICurrentUserService>();
        currentUserMock.Setup(s => s.IsAuthenticated).Returns(true);
        currentUserMock.Setup(s => s.UserId).Returns(userId);

        var driveAccessService = new DriveAccessService(currentUserMock.Object, db, new Mock<IDepartmentAuthority>().Object);

        var physicalMoveMock = new Mock<IPhysicalMoveService>();
        physicalMoveMock.Setup(s => s.MoveAsync(It.IsAny<StorageNode>(), It.IsAny<StorageNode?>(), It.IsAny<DriveRef>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var handler = new MoveFolderCommandHandler(db, driveAccessService, new Mock<IDepartmentAuthority>().Object, physicalMoveMock.Object, NullLogger<MoveFolderCommandHandler>.Instance, new Mock<IHandoverLockGuard>().Object);
        return (handler, db, userId, tenantId);
    }

    // -----------------------------------------------------------------------
    //  CreateFolder tests
    // -----------------------------------------------------------------------

    [Fact]
    public async Task CreateFolder_AtPersonalRoot_SetsDriveFields_NoProviderCall()
    {
        var (handler, db, userId, drive) = BuildCreateSut();
        var cmd = new CreateFolderCommand("MyFolder", null, DriveKind.Personal, null);

        var result = await handler.Handle(cmd, default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.DriveKind.Should().Be(DriveKind.Personal);
        result.Value.DriveOwnerId.Should().Be(userId);
        result.Value.Name.Should().Be("MyFolder");
    }

    [Fact]
    public async Task CreateFolder_SetsOwnerIdToCaller()
    {
        var (handler, db, userId, _) = BuildCreateSut();
        var cmd = new CreateFolderCommand("F1", null, DriveKind.Personal, null);

        await handler.Handle(cmd, default);

        var folder = await db.Folders.FirstAsync();
        folder.OwnerId.Should().Be(userId);
    }

    [Fact]
    public async Task CreateFolder_DuplicateSiblingName_Rejected()
    {
        var (handler, db, userId, drive) = BuildCreateSut();
        var tenantId = drive.TenantId;

        db.Folders.Add(new Folder
        {
            Id = Guid.NewGuid(), TenantId = tenantId, Name = "DupFolder",
            DriveKind = DriveKind.Personal, DriveOwnerId = userId,
            IsDeleted = false, OwnerId = userId
        });
        db.SaveChanges();

        var cmd = new CreateFolderCommand("DupFolder", null, DriveKind.Personal, null);
        var result = await handler.Handle(cmd, default);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be("Đã có thư mục cùng tên trong thư mục này.");
    }

    [Fact]
    public async Task CreateFolder_SameNameAsTrashedSibling_Allowed()
    {
        var (handler, db, userId, drive) = BuildCreateSut();
        var tenantId = drive.TenantId;

        db.Folders.Add(new Folder
        {
            Id = Guid.NewGuid(), TenantId = tenantId, Name = "TrashedFolder",
            DriveKind = DriveKind.Personal, DriveOwnerId = userId,
            IsDeleted = true, OwnerId = userId
        });
        db.SaveChanges();

        var cmd = new CreateFolderCommand("TrashedFolder", null, DriveKind.Personal, null);
        var result = await handler.Handle(cmd, default);

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task CreateFolder_InSharedDrive_ByEmployee_Denied()
    {
        var (handler, _, _, _) = BuildCreateSut(roleName: "Employee");
        var cmd = new CreateFolderCommand("SharedFolder", null, DriveKind.DepartmentShared, Guid.NewGuid());

        var act = () => handler.Handle(cmd, default);
        await act.Should().ThrowAsync<DriveAccessDeniedException>();
    }

    [Fact]
    public async Task CreateFolder_InTrashedParent_Rejected()
    {
        var (handler, db, userId, drive) = BuildCreateSut();
        var tenantId = drive.TenantId;

        var parentId = Guid.NewGuid();
        db.Folders.Add(new Folder
        {
            Id = parentId, TenantId = tenantId, Name = "Parent",
            DriveKind = DriveKind.Personal, DriveOwnerId = userId,
            IsDeleted = true, OwnerId = userId
        });
        db.SaveChanges();

        var cmd = new CreateFolderCommand("Child", parentId, DriveKind.Personal, null);
        var result = await handler.Handle(cmd, default);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be("Thư mục cha không tồn tại hoặc đã bị xoá.");
    }

    // -----------------------------------------------------------------------
    //  LegacyManageAccess_MoveFolder_Rejected
    // -----------------------------------------------------------------------

    [Fact]
    public async Task LegacyManageAccess_MoveFolder_Rejected()
    {
        // Behavioral test: calling ManageAsync with AccessMutationKind.MoveFolder
        // must throw BusinessRuleException with the prescribed message.
        var db = TestDbContextFactory.Create();
        var fixture = new CleanArchCqrs.Tests.Common.FileMutationFixture(db);
        // Exercise the retired move route as an eligible drive owner, not the fixture's excluded TenantAdmin.
        fixture.Roles.Clear();
        fixture.Roles.Add("Employee");

        var folderId = Guid.NewGuid();
        db.Folders.Add(new Folder
        {
            Id = folderId, TenantId = fixture.User.TenantId!.Value,
            Name = "F", DriveKind = DriveKind.Personal, DriveOwnerId = fixture.User.Id,
            OwnerId = fixture.User.Id
        });
        db.SaveChanges();

        var cmd = new ManageAccessCommand(
            AccessMutationKind.MoveFolder, folderId, Guid.Empty,
            PrincipalKind.User, ResourceRole.Viewer, null, null, "idkey-move-test-1");

        var act = () => fixture.Service.ManageAsync(cmd, default);
        await act.Should().ThrowAsync<BusinessRuleException>()
            .WithMessage("Hãy dùng chức năng di chuyển thư mục mới.");
    }

    // -----------------------------------------------------------------------
    //  RenameFolder tests
    // -----------------------------------------------------------------------

    [Fact]
    public async Task RenameFolder_OnlyChangesDb()
    {
        var db = TestDbContextFactory.Create();
        var userId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var user = MakeUser(userId, tenantId, null, "Employee");
        db.Users.Add(user);

        var folderId = Guid.NewGuid();
        db.Folders.Add(new Folder
        {
            Id = folderId, TenantId = tenantId, Name = "OldName",
            DriveKind = DriveKind.Personal, DriveOwnerId = userId,
            IsDeleted = false, OwnerId = userId
        });
        db.SaveChanges();

        var currentUserMock = new Mock<ICurrentUserService>();
        currentUserMock.Setup(s => s.IsAuthenticated).Returns(true);
        currentUserMock.Setup(s => s.UserId).Returns(userId);

        var driveAccessService = new DriveAccessService(currentUserMock.Object, db, new Mock<IDepartmentAuthority>().Object);
        var handler = new RenameFolderCommandHandler(db, driveAccessService, new Mock<IDepartmentAuthority>().Object, new Mock<IHandoverLockGuard>().Object);

        var result = await handler.Handle(new RenameFolderCommand(folderId, "NewName"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Name.Should().Be("NewName");

        var folder = await db.Folders.FindAsync(folderId);
        folder!.Name.Should().Be("NewName");
    }

    // -----------------------------------------------------------------------
    //  MoveFolder tests
    // -----------------------------------------------------------------------

    [Fact]
    public async Task MoveFolder_IntoOwnDescendant_Rejected()
    {
        var (handler, db, userId, tenantId) = BuildMoveSut();

        var parentId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        db.Folders.AddRange(
            new Folder { Id = parentId, TenantId = tenantId, Name = "Parent", DriveKind = DriveKind.Personal, DriveOwnerId = userId, OwnerId = userId },
            new Folder { Id = childId, TenantId = tenantId, Name = "Child", ParentFolderId = parentId, DriveKind = DriveKind.Personal, DriveOwnerId = userId, OwnerId = userId }
        );
        db.SaveChanges();

        var result = await handler.Handle(new MoveFolderCommand(parentId, childId), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be("Không thể di chuyển thư mục vào chính nó hoặc thư mục con của nó.");
    }

    [Fact]
    public async Task MoveFolder_IntoTrashedFolder_Rejected()
    {
        var (handler, db, userId, tenantId) = BuildMoveSut();

        var srcId = Guid.NewGuid();
        var destId = Guid.NewGuid();
        db.Folders.AddRange(
            new Folder { Id = srcId, TenantId = tenantId, Name = "Src", DriveKind = DriveKind.Personal, DriveOwnerId = userId, OwnerId = userId },
            new Folder { Id = destId, TenantId = tenantId, Name = "Dest", DriveKind = DriveKind.Personal, DriveOwnerId = userId, OwnerId = userId, IsDeleted = true }
        );
        db.SaveChanges();

        var result = await handler.Handle(new MoveFolderCommand(srcId, destId), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be("Thư mục đích không tồn tại hoặc đã bị xoá.");
    }

    [Fact]
    public async Task MoveFolder_AcrossDrives_Rejected()
    {
        var (handler, db, userId, tenantId) = BuildMoveSut();

        // Need a DepartmentAdmin user who owns a shared drive
        var deptId = Guid.NewGuid();
        var srcId = Guid.NewGuid();
        var destId = Guid.NewGuid();
        db.Folders.AddRange(
            new Folder { Id = srcId, TenantId = tenantId, Name = "Src", DriveKind = DriveKind.Personal, DriveOwnerId = userId, OwnerId = userId },
            new Folder { Id = destId, TenantId = tenantId, Name = "Dest", DriveKind = DriveKind.DepartmentShared, DriveOwnerId = deptId, OwnerId = userId }
        );
        db.SaveChanges();

        var result = await handler.Handle(new MoveFolderCommand(srcId, destId), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be("Không thể di chuyển thư mục sang Drive khác.");
    }

    [Fact]
    public async Task MoveFolder_NameClash_GetsSuffix()
    {
        var (handler, db, userId, tenantId) = BuildMoveSut();

        var destId = Guid.NewGuid();
        var srcId = Guid.NewGuid();
        var existingConflictId = Guid.NewGuid();

        db.Folders.AddRange(
            new Folder { Id = srcId, TenantId = tenantId, Name = "Folder", DriveKind = DriveKind.Personal, DriveOwnerId = userId, OwnerId = userId },
            new Folder { Id = destId, TenantId = tenantId, Name = "Dest", DriveKind = DriveKind.Personal, DriveOwnerId = userId, OwnerId = userId },
            new Folder { Id = existingConflictId, TenantId = tenantId, Name = "Folder", ParentFolderId = destId, DriveKind = DriveKind.Personal, DriveOwnerId = userId, OwnerId = userId }
        );
        db.SaveChanges();

        var result = await handler.Handle(new MoveFolderCommand(srcId, destId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Name.Should().Be("Folder (2)");
    }

    [Fact]
    public async Task MoveFolder_BumpsAuthorizationVersionOfDescendantFiles_AndWritesPermissionsChangedOutbox()
    {
        var (handler, db, userId, tenantId) = BuildMoveSut();

        var folderId = Guid.NewGuid();
        var childFolderId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var destId = Guid.NewGuid();

        db.Folders.AddRange(
            new Folder { Id = folderId, TenantId = tenantId, Name = "Folder", DriveKind = DriveKind.Personal, DriveOwnerId = userId, OwnerId = userId },
            new Folder { Id = childFolderId, TenantId = tenantId, Name = "Child", ParentFolderId = folderId, DriveKind = DriveKind.Personal, DriveOwnerId = userId, OwnerId = userId },
            new Folder { Id = destId, TenantId = tenantId, Name = "Dest", DriveKind = DriveKind.Personal, DriveOwnerId = userId, OwnerId = userId }
        );
        db.FileEntries.Add(new FileEntry
        {
            Id = fileId, TenantId = tenantId, Name = "file.txt", FolderId = childFolderId,
            OwnerId = userId, StorageKey = "key", ContentType = "text/plain",
            DriveKind = DriveKind.Personal, DriveOwnerId = userId,
            AuthorizationVersion = 1, IsDeleted = false
        });
        db.SaveChanges();

        await handler.Handle(new MoveFolderCommand(folderId, destId), default);

        var file = await db.FileEntries.FindAsync(fileId);
        file!.AuthorizationVersion.Should().Be(2);

        var outbox = await db.DocumentOutboxMessages.Where(o => o.FileId == fileId).ToListAsync();
        outbox.Should().HaveCount(1);
        outbox[0].EventType.Should().Be("DocumentPermissionsChanged");
    }

    // -----------------------------------------------------------------------
    //  MoveFile tests
    // -----------------------------------------------------------------------

    [Fact]
    public async Task MoveFile_IntoTrashedFolder_Rejected()
    {
        var db = TestDbContextFactory.Create();
        var userId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var user = MakeUser(userId, tenantId, null, "Employee");
        db.Users.Add(user);

        var fileId = Guid.NewGuid();
        var destId = Guid.NewGuid();
        db.Folders.Add(new Folder { Id = destId, TenantId = tenantId, Name = "Dest", DriveKind = DriveKind.Personal, DriveOwnerId = userId, OwnerId = userId, IsDeleted = true });
        db.FileEntries.Add(new FileEntry
        {
            Id = fileId, TenantId = tenantId, Name = "f.txt", OwnerId = userId,
            StorageKey = "k", ContentType = "text/plain",
            DriveKind = DriveKind.Personal, DriveOwnerId = userId,
            AuthorizationVersion = 1, IsDeleted = false
        });
        db.SaveChanges();

        var currentUserMock = new Mock<ICurrentUserService>();
        currentUserMock.Setup(s => s.IsAuthenticated).Returns(true);
        currentUserMock.Setup(s => s.UserId).Returns(userId);
        var driveAccessService = new DriveAccessService(currentUserMock.Object, db, new Mock<IDepartmentAuthority>().Object);
        var handler = new MoveFileCommandHandler(db, driveAccessService, new Mock<IDepartmentAuthority>().Object, new Mock<IHandoverLockGuard>().Object);

        var result = await handler.Handle(new MoveFileCommand(fileId, destId), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be("Thư mục đích không tồn tại hoặc đã bị xoá.");
    }

    // -----------------------------------------------------------------------
    //  GetDriveChildren tests
    // -----------------------------------------------------------------------

    [Fact]
    public async Task GetDriveChildren_ReturnsBreadcrumbFoldersFiles_ExcludesTrashed()
    {
        var db = TestDbContextFactory.Create();
        var userId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var user = MakeUser(userId, tenantId, null, "Employee");
        db.Users.Add(user);

        var rootFolderId = Guid.NewGuid();
        var childFolderId = Guid.NewGuid();
        var trashedFolderId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var trashedFileId = Guid.NewGuid();

        db.Folders.AddRange(
            new Folder { Id = rootFolderId, TenantId = tenantId, Name = "Root", DriveKind = DriveKind.Personal, DriveOwnerId = userId, OwnerId = userId },
            new Folder { Id = childFolderId, TenantId = tenantId, Name = "Child", ParentFolderId = rootFolderId, DriveKind = DriveKind.Personal, DriveOwnerId = userId, OwnerId = userId },
            new Folder { Id = trashedFolderId, TenantId = tenantId, Name = "Trashed", ParentFolderId = rootFolderId, DriveKind = DriveKind.Personal, DriveOwnerId = userId, OwnerId = userId, IsDeleted = true }
        );
        db.FileEntries.AddRange(
            new FileEntry { Id = fileId, TenantId = tenantId, Name = "active.txt", FolderId = rootFolderId, OwnerId = userId, StorageKey = "k1", ContentType = "text/plain", DriveKind = DriveKind.Personal, DriveOwnerId = userId, IsDeleted = false },
            new FileEntry { Id = trashedFileId, TenantId = tenantId, Name = "trashed.txt", FolderId = rootFolderId, OwnerId = userId, StorageKey = "k2", ContentType = "text/plain", DriveKind = DriveKind.Personal, DriveOwnerId = userId, IsDeleted = true }
        );
        db.SaveChanges();

        var currentUserMock = new Mock<ICurrentUserService>();
        currentUserMock.Setup(s => s.IsAuthenticated).Returns(true);
        currentUserMock.Setup(s => s.UserId).Returns(userId);
        var driveAccessService = new DriveAccessService(currentUserMock.Object, db, new Mock<IDepartmentAuthority>().Object);
        var handler = new GetDriveChildrenQueryHandler(driveAccessService, new DriveChildrenReader(db));

        var result = await handler.Handle(new GetDriveChildrenQuery(DriveKind.Personal, null, rootFolderId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Folders.Should().HaveCount(1);
        result.Value.Folders[0].Id.Should().Be(childFolderId);
        result.Value.Files.Should().HaveCount(1);
        result.Value.Files[0].Id.Should().Be(fileId);

        // Breadcrumb: from root to current folder (rootFolderId itself)
        result.Value.Breadcrumb.Should().HaveCount(1);
        result.Value.Breadcrumb[0].Id.Should().Be(rootFolderId);
    }
}
