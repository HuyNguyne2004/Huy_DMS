using System;
using System.Linq;
using System.Threading.Tasks;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using DomainFileShare = CleanArchCqrs.Domain.Entities.FileShare;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Services;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CleanArchCqrs.Tests.UserLifecycle;

public class DataHandoverEngineTransferTests
{
    private static DataHandoverEngine CreateEngine(AppDbContext context) =>
        new(context, NullLogger<DataHandoverEngine>.Instance);

    private static (Tenant tenant, Department dept, User sourceUser, User targetUser) SeedBaseHierarchy(AppDbContext context)
    {
        var tenant = new Tenant(Guid.NewGuid(), "Acme Corp", "ACME", 100L * 1024 * 1024 * 1024);
        context.Tenants.Add(tenant);

        var dept = new Department(Guid.NewGuid(), tenant.Id, "Phòng Kỹ Thuật", "TECH");
        context.Departments.Add(dept);

        var sourceUser = new User(tenant.Id, dept.Id, "source@acme.com", "Tuấn", "Lê", "0901111111");
        var targetUser = new User(tenant.Id, dept.Id, "target@acme.com", "Hùng", "Nguyễn", "0902222222");
        context.Users.AddRange(sourceUser, targetUser);

        context.SaveChanges();
        return (tenant, dept, sourceUser, targetUser);
    }

    [Fact]
    public async Task Transfer_Should_CreateContainer_And_RelocateRoots_InSharedDrive()
    {
        // Arrange (EARS-06, 07, 08, 09, 10 - Kho chung phòng ban)
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, sourceUser, _) = SeedBaseHierarchy(context);

        // 1 root folder, 1 sub folder
        var rootFolder = new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            OwnerId = sourceUser.Id,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = sourceUser.Id,
            Name = "Dự án A",
            ParentFolderId = null
        };
        var subFolder = new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            OwnerId = sourceUser.Id,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = sourceUser.Id,
            Name = "Tài liệu thiết kế",
            ParentFolderId = rootFolder.Id
        };
        context.Folders.AddRange(rootFolder, subFolder);
        await context.SaveChangesAsync();

        var engine = CreateEngine(context);
        var request = new TransferAssetsRequest(
            TenantId: tenant.Id,
            SourceUserId: sourceUser.Id,
            SourceUserFullName: sourceUser.FullName,
            DestinationDriveKind: DriveKind.DepartmentShared,
            DestinationDriveOwnerId: dept.Id,
            OwningDepartmentId: dept.Id
        );

        // Act
        var result = await engine.TransferUserAssetsAsync(request, autoSaveChanges: true);

        // Assert
        result.Should().NotBeNull();
        result.TransferredFoldersCount.Should().Be(2);

        var handoverFolder = await context.Folders.FindAsync(result.HandoverFolderId);
        handoverFolder.Should().NotBeNull();
        handoverFolder!.DriveKind.Should().Be(DriveKind.DepartmentShared);
        handoverFolder.DriveOwnerId.Should().Be(dept.Id);
        handoverFolder.Name.Should().Contain("[Bàn giao] Tuấn Lê");

        // Root folder phải trỏ vào handoverFolder
        var rootInDb = await context.Folders.FindAsync(rootFolder.Id);
        rootInDb!.ParentFolderId.Should().Be(handoverFolder.Id);
        rootInDb.DriveKind.Should().Be(DriveKind.DepartmentShared);
        rootInDb.DriveOwnerId.Should().Be(dept.Id);

        // Sub folder phải giữ nguyên ParentFolderId trỏ vào rootFolder
        var subInDb = await context.Folders.FindAsync(subFolder.Id);
        subInDb!.ParentFolderId.Should().Be(rootFolder.Id);
        subInDb.DriveKind.Should().Be(DriveKind.DepartmentShared);
        subInDb.DriveOwnerId.Should().Be(dept.Id);
    }

    [Fact]
    public async Task Transfer_Should_CreateContainer_And_RelocateRoots_InPersonalDrive()
    {
        // Arrange (EARS-06, 07, 08 - Kho cá nhân người nhận)
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, sourceUser, targetUser) = SeedBaseHierarchy(context);

        var personalFolder = new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            OwnerId = sourceUser.Id,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = sourceUser.Id,
            Name = "Báo cáo nội bộ",
            ParentFolderId = null
        };
        context.Folders.Add(personalFolder);
        await context.SaveChangesAsync();

        var engine = CreateEngine(context);
        var request = new TransferAssetsRequest(
            TenantId: tenant.Id,
            SourceUserId: sourceUser.Id,
            SourceUserFullName: sourceUser.FullName,
            DestinationDriveKind: DriveKind.Personal,
            DestinationDriveOwnerId: targetUser.Id,
            OwningDepartmentId: dept.Id
        );

        // Act
        var result = await engine.TransferUserAssetsAsync(request, autoSaveChanges: true);

        // Assert
        var handoverFolder = await context.Folders.FindAsync(result.HandoverFolderId);
        handoverFolder.Should().NotBeNull();
        handoverFolder!.DriveKind.Should().Be(DriveKind.Personal);
        handoverFolder.DriveOwnerId.Should().Be(targetUser.Id);

        var folderInDb = await context.Folders.FindAsync(personalFolder.Id);
        folderInDb!.ParentFolderId.Should().Be(handoverFolder.Id);
        folderInDb.DriveKind.Should().Be(DriveKind.Personal);
        folderInDb.DriveOwnerId.Should().Be(targetUser.Id);
    }

    [Fact]
    public async Task Transfer_Should_RelocateLooseFiles_And_PreserveChildFiles()
    {
        // Arrange (EARS-10 - File rời rạc và file con)
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, sourceUser, targetUser) = SeedBaseHierarchy(context);

        var folder = new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            OwnerId = sourceUser.Id,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = sourceUser.Id,
            Name = "Thư mục chứa file"
        };
        context.Folders.Add(folder);

        // File 1: Nằm trong folder
        var childFile = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            OwningDepartmentId = dept.Id,
            OwnerId = sourceUser.Id,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = sourceUser.Id,
            FolderId = folder.Id,
            Name = "Child.pdf",
            SizeBytes = 2048,
            StorageKey = "key_child"
        };

        // File 2: Rời rạc ở root
        var looseFile = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            OwningDepartmentId = dept.Id,
            OwnerId = sourceUser.Id,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = sourceUser.Id,
            FolderId = null,
            Name = "Root.txt",
            SizeBytes = 1024,
            StorageKey = "key_root"
        };
        context.FileEntries.AddRange(childFile, looseFile);
        await context.SaveChangesAsync();

        var engine = CreateEngine(context);
        var request = new TransferAssetsRequest(
            TenantId: tenant.Id,
            SourceUserId: sourceUser.Id,
            SourceUserFullName: sourceUser.FullName,
            DestinationDriveKind: DriveKind.Personal,
            DestinationDriveOwnerId: targetUser.Id,
            OwningDepartmentId: dept.Id
        );

        // Act
        var result = await engine.TransferUserAssetsAsync(request, autoSaveChanges: true);

        // Assert
        result.TransferredFilesCount.Should().Be(2);
        result.TransferredBytes.Should().Be(3072);
        result.LooseFilesToMove.Should().ContainSingle(f => f.Id == looseFile.Id);

        var childInDb = await context.FileEntries.FindAsync(childFile.Id);
        childInDb!.FolderId.Should().Be(folder.Id, "File trong thư mục phải giữ nguyên phân cấp con");
        childInDb.DriveOwnerId.Should().Be(targetUser.Id);

        var looseInDb = await context.FileEntries.FindAsync(looseFile.Id);
        looseInDb!.FolderId.Should().Be(result.HandoverFolderId, "Loose file phải được re-parent vào thư mục bàn giao container");
        looseInDb.DriveOwnerId.Should().Be(targetUser.Id);
    }

    [Fact]
    public async Task Transfer_Should_PreserveOwnerId_ForAuditTrail()
    {
        // Arrange (EARS-11 - Bảo toàn OwnerId)
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, sourceUser, targetUser) = SeedBaseHierarchy(context);

        var file = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            OwningDepartmentId = dept.Id,
            OwnerId = sourceUser.Id,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = sourceUser.Id,
            FolderId = null,
            Name = "AuditTest.doc",
            SizeBytes = 500,
            StorageKey = "key_audit"
        };
        context.FileEntries.Add(file);
        await context.SaveChangesAsync();

        var engine = CreateEngine(context);
        var request = new TransferAssetsRequest(
            TenantId: tenant.Id,
            SourceUserId: sourceUser.Id,
            SourceUserFullName: sourceUser.FullName,
            DestinationDriveKind: DriveKind.Personal,
            DestinationDriveOwnerId: targetUser.Id,
            OwningDepartmentId: dept.Id
        );

        // Act
        await engine.TransferUserAssetsAsync(request, autoSaveChanges: true);

        // Assert
        var fileInDb = await context.FileEntries.FindAsync(file.Id);
        fileInDb!.OwnerId.Should().Be(sourceUser.Id, "OwnerId bắt buộc phải giữ nguyên để bảo tồn lịch sử tác giả ban đầu");
        fileInDb.DriveOwnerId.Should().Be(targetUser.Id);
    }

    [Fact]
    public async Task Transfer_Should_UpdateDriveKind_ForTrashedItems_WithoutReparenting()
    {
        // Arrange (EARS-12 - Thùng rác)
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, sourceUser, targetUser) = SeedBaseHierarchy(context);

        var trashedFolder = new Folder
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            OwnerId = sourceUser.Id,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = sourceUser.Id,
            Name = "Thư mục đã xóa",
            ParentFolderId = null,
            IsDeleted = true
        };
        var trashedFile = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            OwningDepartmentId = dept.Id,
            OwnerId = sourceUser.Id,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = sourceUser.Id,
            FolderId = null,
            Name = "Deleted.txt",
            SizeBytes = 100,
            StorageKey = "key_deleted",
            IsDeleted = true
        };
        context.Folders.Add(trashedFolder);
        context.FileEntries.Add(trashedFile);
        await context.SaveChangesAsync();

        var engine = CreateEngine(context);
        var request = new TransferAssetsRequest(
            TenantId: tenant.Id,
            SourceUserId: sourceUser.Id,
            SourceUserFullName: sourceUser.FullName,
            DestinationDriveKind: DriveKind.Personal,
            DestinationDriveOwnerId: targetUser.Id,
            OwningDepartmentId: dept.Id
        );

        // Act
        var result = await engine.TransferUserAssetsAsync(request, autoSaveChanges: true);

        // Assert
        var folderInDb = await context.Folders.IgnoreQueryFilters().FirstAsync(f => f.Id == trashedFolder.Id);
        folderInDb.DriveKind.Should().Be(DriveKind.Personal);
        folderInDb.DriveOwnerId.Should().Be(targetUser.Id);
        folderInDb.ParentFolderId.Should().BeNull("Thư mục đã xóa KHÔNG được re-parent vào container");

        var fileInDb = await context.FileEntries.IgnoreQueryFilters().FirstAsync(f => f.Id == trashedFile.Id);
        fileInDb.DriveKind.Should().Be(DriveKind.Personal);
        fileInDb.DriveOwnerId.Should().Be(targetUser.Id);
        fileInDb.FolderId.Should().BeNull("File đã xóa KHÔNG được re-parent vào container");

        result.TransferredFilesCount.Should().Be(0, "Không tính file đã xóa vào thống kê active files");
    }

    [Fact]
    public async Task Transfer_Should_PreserveOutgoingShares_And_RemoveIncomingShares()
    {
        // Arrange (EARS-13, 14 - Chia sẻ FileShare)
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, sourceUser, targetUser) = SeedBaseHierarchy(context);

        var otherUser = new User(tenant.Id, dept.Id, "colleague@acme.com", "Lan", "Phạm", null);
        context.Users.Add(otherUser);

        var file = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            OwningDepartmentId = dept.Id,
            OwnerId = sourceUser.Id,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = sourceUser.Id,
            Name = "SharedFile.pdf",
            SizeBytes = 100,
            StorageKey = "key_share"
        };
        context.FileEntries.Add(file);

        // 1. Outgoing share: file được share cho otherUser (bảo lưu)
        var outgoingShare = new DomainFileShare
        {
            Id = Guid.NewGuid(),
            FileEntryId = file.Id,
            SharedWithUserId = otherUser.Id,
            CanRead = true
        };

        // 2. Incoming share: file share cho sourceUser (thu hồi)
        var incomingShare = new DomainFileShare
        {
            Id = Guid.NewGuid(),
            FileEntryId = file.Id,
            SharedWithUserId = sourceUser.Id,
            CanRead = true
        };
        context.FileShares.AddRange(outgoingShare, incomingShare);
        await context.SaveChangesAsync();

        var engine = CreateEngine(context);
        var request = new TransferAssetsRequest(
            TenantId: tenant.Id,
            SourceUserId: sourceUser.Id,
            SourceUserFullName: sourceUser.FullName,
            DestinationDriveKind: DriveKind.Personal,
            DestinationDriveOwnerId: targetUser.Id,
            OwningDepartmentId: dept.Id
        );

        // Act
        await engine.TransferUserAssetsAsync(request, autoSaveChanges: true);

        // Assert
        var remainingShares = await context.FileShares.ToListAsync();
        remainingShares.Should().ContainSingle(s => s.Id == outgoingShare.Id, "Phải bảo lưu outgoing share");
        remainingShares.Should().NotContain(s => s.Id == incomingShare.Id, "Phải thu hồi incoming share của người nghỉ việc");
    }

    [Fact]
    public async Task Transfer_Should_GenerateOutboxMessages_ForDownstreamSync()
    {
        // Arrange (EARS-15 - Outbox messages)
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, sourceUser, targetUser) = SeedBaseHierarchy(context);

        var file = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            OwningDepartmentId = dept.Id,
            OwnerId = sourceUser.Id,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = sourceUser.Id,
            Name = "Sync.docx",
            SizeBytes = 500,
            StorageKey = "key_sync",
            DocumentVersion = 3
        };
        context.FileEntries.Add(file);
        await context.SaveChangesAsync();

        var engine = CreateEngine(context);
        var request = new TransferAssetsRequest(
            TenantId: tenant.Id,
            SourceUserId: sourceUser.Id,
            SourceUserFullName: sourceUser.FullName,
            DestinationDriveKind: DriveKind.Personal,
            DestinationDriveOwnerId: targetUser.Id,
            OwningDepartmentId: dept.Id
        );

        // Act
        await engine.TransferUserAssetsAsync(request, autoSaveChanges: true);

        // Assert
        var outbox = await context.DocumentOutboxMessages.FirstOrDefaultAsync(m => m.FileId == file.Id);
        outbox.Should().NotBeNull();
        outbox!.EventType.Should().Be("DocumentPermissionsChanged");
        outbox.Status.Should().Be(DocumentOutboxStatus.Pending);
        outbox.DocumentVersion.Should().Be(file.DocumentVersion);
        outbox.IdempotencyKey.Should().Be($"handover-{sourceUser.Id}-{file.Id}");
    }

    [Fact]
    public async Task Transfer_WhenInvalidInput_Should_ThrowArgumentException()
    {
        // Arrange (EARS-17, 18 - Exception handling)
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, sourceUser, _) = SeedBaseHierarchy(context);
        var engine = CreateEngine(context);

        // Case 1: SourceUser không tồn tại
        var nonExistentUserRequest = new TransferAssetsRequest(
            TenantId: tenant.Id,
            SourceUserId: Guid.NewGuid(),
            SourceUserFullName: "Ghost",
            DestinationDriveKind: DriveKind.DepartmentShared,
            DestinationDriveOwnerId: dept.Id,
            OwningDepartmentId: dept.Id
        );
        var act1 = async () => await engine.TransferUserAssetsAsync(nonExistentUserRequest);
        await act1.Should().ThrowAsync<ArgumentException>().WithMessage("*không tồn tại trong tổ chức*");

        // Case 2: Tự bàn giao cho chính mình trong chế độ Personal
        var selfTransferRequest = new TransferAssetsRequest(
            TenantId: tenant.Id,
            SourceUserId: sourceUser.Id,
            SourceUserFullName: sourceUser.FullName,
            DestinationDriveKind: DriveKind.Personal,
            DestinationDriveOwnerId: sourceUser.Id, // Self-transfer
            OwningDepartmentId: dept.Id
        );
        var act2 = async () => await engine.TransferUserAssetsAsync(selfTransferRequest);
        await act2.Should().ThrowAsync<ArgumentException>().WithMessage("*Không thể tự bàn giao dữ liệu cho chính người đang nghỉ việc*");
    }

    [Fact]
    public async Task Transfer_Should_Preserve5LevelsDeepHierarchy_WithoutFlatteningTree()
    {
        // Arrange (Edge Case 1: Cây thư mục 5 tầng sâu)
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, sourceUser, targetUser) = SeedBaseHierarchy(context);

        // Tạo 5 tầng: Root -> L1 -> L2 -> L3 -> L4
        var root = new Folder { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, Name = "Root", ParentFolderId = null };
        var l1 = new Folder { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, Name = "L1", ParentFolderId = root.Id };
        var l2 = new Folder { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, Name = "L2", ParentFolderId = l1.Id };
        var l3 = new Folder { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, Name = "L3", ParentFolderId = l2.Id };
        var l4 = new Folder { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, Name = "L4", ParentFolderId = l3.Id };
        context.Folders.AddRange(root, l1, l2, l3, l4);

        // Mỗi tầng 1 file
        var fRoot = new FileEntry { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwningDepartmentId = dept.Id, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, FolderId = root.Id, Name = "FRoot.txt", SizeBytes = 100, StorageKey = "k_root" };
        var fL4 = new FileEntry { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwningDepartmentId = dept.Id, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, FolderId = l4.Id, Name = "FL4.txt", SizeBytes = 400, StorageKey = "k_l4" };
        context.FileEntries.AddRange(fRoot, fL4);
        await context.SaveChangesAsync();

        var engine = CreateEngine(context);
        var request = new TransferAssetsRequest(
            TenantId: tenant.Id,
            SourceUserId: sourceUser.Id,
            SourceUserFullName: sourceUser.FullName,
            DestinationDriveKind: DriveKind.DepartmentShared,
            DestinationDriveOwnerId: dept.Id,
            OwningDepartmentId: dept.Id
        );

        // Act
        var result = await engine.TransferUserAssetsAsync(request, autoSaveChanges: true);

        // Assert
        result.TransferredFoldersCount.Should().Be(5);
        result.TransferredFilesCount.Should().Be(2);

        // CHỈ CÓ Root mới được gắn vào HandoverFolder
        var rootDb = await context.Folders.FindAsync(root.Id);
        rootDb!.ParentFolderId.Should().Be(result.HandoverFolderId);

        // Các tầng con L1..L4 phải giữ nguyên cha ban đầu (KHÔNG BỊ LÀM PHẲNG)
        var l1Db = await context.Folders.FindAsync(l1.Id);
        l1Db!.ParentFolderId.Should().Be(root.Id);

        var l2Db = await context.Folders.FindAsync(l2.Id);
        l2Db!.ParentFolderId.Should().Be(l1.Id);

        var l3Db = await context.Folders.FindAsync(l3.Id);
        l3Db!.ParentFolderId.Should().Be(l2.Id);

        var l4Db = await context.Folders.FindAsync(l4.Id);
        l4Db!.ParentFolderId.Should().Be(l3.Id);

        // File ở L4 phải giữ nguyên FolderId là L4
        var fL4Db = await context.FileEntries.FindAsync(fL4.Id);
        fL4Db!.FolderId.Should().Be(l4.Id);
        fL4Db.DriveKind.Should().Be(DriveKind.DepartmentShared);
    }

    [Fact]
    public async Task Transfer_WhenSourceUserHasNoAssets_Should_SucceedWithZeroCounts()
    {
        // Arrange (Edge Case 2: User không có bất kỳ file/folder nào)
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, sourceUser, _) = SeedBaseHierarchy(context);
        var engine = CreateEngine(context);

        var request = new TransferAssetsRequest(
            TenantId: tenant.Id,
            SourceUserId: sourceUser.Id,
            SourceUserFullName: sourceUser.FullName,
            DestinationDriveKind: DriveKind.DepartmentShared,
            DestinationDriveOwnerId: dept.Id,
            OwningDepartmentId: dept.Id
        );

        // Act
        var result = await engine.TransferUserAssetsAsync(request, autoSaveChanges: true);

        // Assert
        result.Should().NotBeNull();
        result.TransferredFilesCount.Should().Be(0);
        result.TransferredBytes.Should().Be(0);
        result.TransferredFoldersCount.Should().Be(0);
        result.RootFoldersToMove.Should().BeEmpty();
        result.LooseFilesToMove.Should().BeEmpty();

        var handoverFolder = await context.Folders.FindAsync(result.HandoverFolderId);
        handoverFolder.Should().NotBeNull("Vẫn phải tạo thư mục bàn giao container rỗng");
    }

    [Fact]
    public async Task Transfer_WhenAllItemsAreTrashed_Should_UpdateDriveKind_WithoutMovingAnythingToContainer()
    {
        // Arrange (Edge Case 3: Toàn bộ files và folders đều nằm trong thùng rác)
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, sourceUser, targetUser) = SeedBaseHierarchy(context);

        var trashedFolder1 = new Folder { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, Name = "TrashF1", ParentFolderId = null, IsDeleted = true };
        var trashedFolder2 = new Folder { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, Name = "TrashF2", ParentFolderId = trashedFolder1.Id, IsDeleted = true };
        var trashedFile = new FileEntry { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwningDepartmentId = dept.Id, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, FolderId = trashedFolder1.Id, Name = "TrashFile.doc", SizeBytes = 500, StorageKey = "k_trash", IsDeleted = true };

        context.Folders.AddRange(trashedFolder1, trashedFolder2);
        context.FileEntries.Add(trashedFile);
        await context.SaveChangesAsync();

        var engine = CreateEngine(context);
        var request = new TransferAssetsRequest(
            TenantId: tenant.Id,
            SourceUserId: sourceUser.Id,
            SourceUserFullName: sourceUser.FullName,
            DestinationDriveKind: DriveKind.Personal,
            DestinationDriveOwnerId: targetUser.Id,
            OwningDepartmentId: dept.Id
        );

        // Act
        var result = await engine.TransferUserAssetsAsync(request, autoSaveChanges: true);

        // Assert
        result.TransferredFilesCount.Should().Be(0, "Không có active file nào");
        result.TransferredFoldersCount.Should().Be(2, "Vẫn cập nhật DriveKind cho 2 folder rác");
        result.RootFoldersToMove.Should().BeEmpty("Không có active folder nào cần physical move");
        result.LooseFilesToMove.Should().BeEmpty();

        var f1Db = await context.Folders.IgnoreQueryFilters().FirstAsync(f => f.Id == trashedFolder1.Id);
        f1Db.ParentFolderId.Should().BeNull("Folder rác không được chuyển vào container");
        f1Db.DriveOwnerId.Should().Be(targetUser.Id);

        var fileDb = await context.FileEntries.IgnoreQueryFilters().FirstAsync(f => f.Id == trashedFile.Id);
        fileDb.FolderId.Should().Be(trashedFolder1.Id, "File rác giữ nguyên liên kết thư mục cha cũ");
        fileDb.DriveOwnerId.Should().Be(targetUser.Id);
    }

    [Fact]
    public async Task Transfer_Should_StrictlyEnforceMultiTenantIsolation_And_IgnoreOtherTenantsFiles()
    {
        // Arrange (Security Case: Phòng thủ chiều sâu Multi-Tenant)
        using var context = TestDbContextFactory.Create();
        var (tenant1, dept1, sourceUser, targetUser) = SeedBaseHierarchy(context);

        var tenant2 = new Tenant(Guid.NewGuid(), "Evil Corp", "EVIL", 50L * 1024 * 1024 * 1024);
        context.Tenants.Add(tenant2);

        // Folder thuộc Tenant 1 (hợp lệ)
        var folderT1 = new Folder { Id = Guid.NewGuid(), TenantId = tenant1.Id, DepartmentId = dept1.Id, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, Name = "FolderT1" };
        
        // Folder bất thường: TenantId = Tenant2 nhưng DriveOwnerId = sourceUser.Id (Cross-tenant breach simulation)
        var folderT2 = new Folder { Id = Guid.NewGuid(), TenantId = tenant2.Id, DepartmentId = null, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, Name = "FolderT2" };
        
        context.Folders.AddRange(folderT1, folderT2);
        await context.SaveChangesAsync();

        var engine = CreateEngine(context);
        var request = new TransferAssetsRequest(
            TenantId: tenant1.Id,
            SourceUserId: sourceUser.Id,
            SourceUserFullName: sourceUser.FullName,
            DestinationDriveKind: DriveKind.Personal,
            DestinationDriveOwnerId: targetUser.Id,
            OwningDepartmentId: dept1.Id
        );

        // Act
        var result = await engine.TransferUserAssetsAsync(request, autoSaveChanges: true);

        // Assert
        result.TransferredFoldersCount.Should().Be(1, "CHỈ được chuyển 1 folder thuộc đúng Tenant1");

        var folderT1Db = await context.Folders.FindAsync(folderT1.Id);
        folderT1Db!.DriveOwnerId.Should().Be(targetUser.Id);

        var folderT2Db = await context.Folders.IgnoreQueryFilters().FirstAsync(f => f.Id == folderT2.Id);
        folderT2Db.DriveOwnerId.Should().Be(sourceUser.Id, "Folder thuộc Tenant2 TUYỆT ĐỐI KHÔNG BỊ CHUYỂN");
        folderT2Db.ParentFolderId.Should().BeNull();
    }

    [Fact]
    public async Task Transfer_WithLargeFileBatch_Should_ProcessChunkedOutboxMessagesCorrectly()
    {
        // Arrange (Performance Case: 250 files vượt qua ngưỡng chunk 200)
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, sourceUser, targetUser) = SeedBaseHierarchy(context);

        var files = Enumerable.Range(1, 250).Select(i => new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            DepartmentId = dept.Id,
            OwningDepartmentId = dept.Id,
            OwnerId = sourceUser.Id,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = sourceUser.Id,
            FolderId = null,
            Name = $"BatchFile_{i}.dat",
            SizeBytes = 1000,
            StorageKey = $"key_{i}",
            DocumentVersion = 1
        }).ToList();

        context.FileEntries.AddRange(files);
        await context.SaveChangesAsync();

        var engine = CreateEngine(context);
        var request = new TransferAssetsRequest(
            TenantId: tenant.Id,
            SourceUserId: sourceUser.Id,
            SourceUserFullName: sourceUser.FullName,
            DestinationDriveKind: DriveKind.Personal,
            DestinationDriveOwnerId: targetUser.Id,
            OwningDepartmentId: dept.Id
        );

        // Act
        var result = await engine.TransferUserAssetsAsync(request, autoSaveChanges: true);

        // Assert
        result.TransferredFilesCount.Should().Be(250);
        result.TransferredBytes.Should().Be(250_000);

        var outboxCount = await context.DocumentOutboxMessages.CountAsync(m => m.TenantId == tenant.Id);
        outboxCount.Should().Be(250, "Cả 2 chunks (200 + 50) phải được ghi nhận đầy đủ vào bảng DocumentOutboxMessages");
    }

    // =========================================================================
    // TASK 3: TransferSharedFilesToDepartmentAsync
    // =========================================================================

    [Fact]
    public async Task TransferSharedFiles_KeepsParentPath_RemovesPersonalShares()
    {
        // Arrange: cây "An" theo spec mục 6.1
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, sourceUser, _) = SeedBaseHierarchy(context);

        var baoCaoFolder = new Folder { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, Name = "Báo cáo" };
        var hopDongFolder = new Folder { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, Name = "Hợp đồng" };
        context.Folders.AddRange(baoCaoFolder, hopDongFolder);

        var q1 = new FileEntry { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwningDepartmentId = dept.Id, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, FolderId = baoCaoFolder.Id, Name = "Q1.xlsx", SizeBytes = 1000, StorageKey = "k_q1" };
        var q2 = new FileEntry { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwningDepartmentId = dept.Id, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, FolderId = baoCaoFolder.Id, Name = "Q2.xlsx", SizeBytes = 2000, StorageKey = "k_q2" };
        var hd01 = new FileEntry { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwningDepartmentId = dept.Id, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, FolderId = hopDongFolder.Id, Name = "HD-01.pdf", SizeBytes = 3000, StorageKey = "k_hd01" };
        var ghiChu = new FileEntry { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwningDepartmentId = dept.Id, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, FolderId = null, Name = "Ghi chú.docx", SizeBytes = 500, StorageKey = "k_ghichu" };
        context.FileEntries.AddRange(q1, q2, hd01, ghiChu);

        // Q1 có FileShare và ResourceGrant File
        var otherUser = new User(tenant.Id, dept.Id, "binh@acme.com", "Bình", "Trần", null);
        context.Users.Add(otherUser);
        var shareQ1 = new DomainFileShare { Id = Guid.NewGuid(), FileEntryId = q1.Id, SharedWithUserId = otherUser.Id, CanRead = true };
        var grantQ1 = new ResourceGrant { Id = Guid.NewGuid(), TenantId = tenant.Id, ResourceKind = ResourceKind.File, ResourceId = q1.Id, PrincipalKind = PrincipalKind.User, PrincipalId = otherUser.Id };

        // HD-01 có FileShare cho Chi
        var chiUser = new User(tenant.Id, dept.Id, "chi@acme.com", "Chi", "Lê", null);
        context.Users.Add(chiUser);
        var shareHd = new DomainFileShare { Id = Guid.NewGuid(), FileEntryId = hd01.Id, SharedWithUserId = chiUser.Id, CanRead = true };

        context.FileShares.AddRange(shareQ1, shareHd);
        context.ResourceGrants.Add(grantQ1);
        await context.SaveChangesAsync();

        var engine = CreateEngine(context);

        // Act
        var result = await engine.TransferSharedFilesToDepartmentAsync(
            tenant.Id, sourceUser.Id, "An X", dept.Id, autoSaveChanges: true);

        // Assert
        result.ContainerFolderId.Should().NotBeNull();
        result.ContainerFolderName.Should().StartWith("[Chia sẻ từ] An X -");
        result.FileIds.Should().HaveCount(2);
        result.FileIds.Should().Contain(q1.Id);
        result.FileIds.Should().Contain(hd01.Id);
        result.TransferredBytes.Should().Be(1000 + 3000);

        // Container ở gốc Kho chung
        var container = await context.Folders.FindAsync(result.ContainerFolderId!.Value);
        container!.DriveKind.Should().Be(DriveKind.DepartmentShared);
        container.DriveOwnerId.Should().Be(dept.Id);
        container.ParentFolderId.Should().BeNull();

        // Q1 vào subfolder "Báo cáo" dưới container
        var q1Db = await context.FileEntries.FindAsync(q1.Id);
        q1Db!.DriveKind.Should().Be(DriveKind.DepartmentShared);
        q1Db.DriveOwnerId.Should().Be(dept.Id);
        q1Db.OwningDepartmentId.Should().Be(dept.Id);

        // HD-01 vào subfolder "Hợp đồng" dưới container
        var hd01Db = await context.FileEntries.FindAsync(hd01.Id);
        hd01Db!.DriveKind.Should().Be(DriveKind.DepartmentShared);

        // Q2 và Ghi chú KHÔNG được chuyển
        var q2Db = await context.FileEntries.FindAsync(q2.Id);
        q2Db!.DriveKind.Should().Be(DriveKind.Personal);

        var ghiChuDb = await context.FileEntries.FindAsync(ghiChu.Id);
        ghiChuDb!.DriveKind.Should().Be(DriveKind.Personal);

        // ResourceGrant Folder trên thư mục cá nhân phải bị xóa
        var remainingFolderGrants = await context.ResourceGrants
            .Where(rg => rg.ResourceKind == ResourceKind.Folder)
            .ToListAsync();
        remainingFolderGrants.Should().BeEmpty("Tất cả ResourceGrant Folder trên thư mục cá nhân phải bị xóa");

        // FileShare và ResourceGrant File của Q1 và HD-01 phải bị xóa (Gap 1 + Gap 2 fix)
        var sharedFileIds = new[] { q1.Id, hd01.Id };
        context.FileShares.Where(fs => sharedFileIds.Contains(fs.FileEntryId)).ToList()
            .Should().BeEmpty("FileShares của file đã chuyển sang Kho chung phải bị xóa");
        context.ResourceGrants.Where(rg => rg.ResourceKind == ResourceKind.File && sharedFileIds.Contains(rg.ResourceId)).ToList()
            .Should().BeEmpty("ResourceGrant File của file đã chuyển sang Kho chung phải bị xóa");
    }

    [Fact]
    public async Task TransferSharedFiles_ExpiredShareOrTrashedFile_NotShared()
    {
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, sourceUser, _) = SeedBaseHierarchy(context);

        var otherUser = new User(tenant.Id, dept.Id, "other@acme.com", "Other", "User", null);
        context.Users.Add(otherUser);

        // File có FileShare đã hết hạn
        var expiredFile = new FileEntry { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwningDepartmentId = dept.Id, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, Name = "Expired.docx", SizeBytes = 500, StorageKey = "k_exp" };
        context.FileEntries.Add(expiredFile);
        var expiredShare = new DomainFileShare { Id = Guid.NewGuid(), FileEntryId = expiredFile.Id, SharedWithUserId = otherUser.Id, CanRead = true, ExpiresAt = DateTime.UtcNow.AddDays(-1) };
        context.FileShares.Add(expiredShare);

        // File IsDeleted có share còn hạn
        var deletedFile = new FileEntry { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwningDepartmentId = dept.Id, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, Name = "Deleted.pdf", SizeBytes = 1000, StorageKey = "k_del", IsDeleted = true };
        context.FileEntries.Add(deletedFile);
        var activeShareOnDeleted = new DomainFileShare { Id = Guid.NewGuid(), FileEntryId = deletedFile.Id, SharedWithUserId = otherUser.Id, CanRead = true };
        context.FileShares.Add(activeShareOnDeleted);

        await context.SaveChangesAsync();

        var engine = CreateEngine(context);
        var result = await engine.TransferSharedFilesToDepartmentAsync(
            tenant.Id, sourceUser.Id, "An X", dept.Id, autoSaveChanges: true);

        result.ContainerFolderId.Should().BeNull("Không có file đủ điều kiện chia sẻ");
        result.FileIds.Should().BeEmpty();
    }

    [Fact]
    public async Task TransferSharedFiles_FolderGrantOnAncestor_CountsAsShared()
    {
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, sourceUser, _) = SeedBaseHierarchy(context);

        var otherUser = new User(tenant.Id, dept.Id, "other@acme.com", "Other", "User", null);
        context.Users.Add(otherUser);

        var folder = new Folder { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, Name = "Thư mục được cấp quyền" };
        context.Folders.Add(folder);

        var fileInFolder = new FileEntry { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwningDepartmentId = dept.Id, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, FolderId = folder.Id, Name = "File trong folder.docx", SizeBytes = 2000, StorageKey = "k_inf" };
        context.FileEntries.Add(fileInFolder);

        // ResourceGrant trên thư mục (Folder grant)
        var folderGrant = new ResourceGrant { Id = Guid.NewGuid(), TenantId = tenant.Id, ResourceKind = ResourceKind.Folder, ResourceId = folder.Id, PrincipalKind = PrincipalKind.User, PrincipalId = otherUser.Id };
        context.ResourceGrants.Add(folderGrant);

        await context.SaveChangesAsync();

        var engine = CreateEngine(context);
        var result = await engine.TransferSharedFilesToDepartmentAsync(
            tenant.Id, sourceUser.Id, "An X", dept.Id, autoSaveChanges: true);

        result.FileIds.Should().ContainSingle(id => id == fileInFolder.Id, "File trong folder được cấp quyền phải tính là đã chia sẻ");
        result.TransferredBytes.Should().Be(2000);
    }

    [Fact]
    public async Task TransferSharedFiles_NothingShared_ReturnsNullContainer()
    {
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, sourceUser, _) = SeedBaseHierarchy(context);

        // File không có share nào
        var file = new FileEntry { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwningDepartmentId = dept.Id, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, Name = "Private.docx", SizeBytes = 500, StorageKey = "k_priv" };
        context.FileEntries.Add(file);
        await context.SaveChangesAsync();

        var engine = CreateEngine(context);
        var result = await engine.TransferSharedFilesToDepartmentAsync(
            tenant.Id, sourceUser.Id, "An X", dept.Id, autoSaveChanges: true);

        result.ContainerFolderId.Should().BeNull();
        result.ContainerFolderName.Should().BeNull();
        result.FileIds.Should().BeEmpty();
        result.TransferredBytes.Should().Be(0);
        result.CreatedFolderIds.Should().BeEmpty();

        // Không có thư mục nào được tạo trong Kho chung
        var sharedFolders = await context.Folders
            .Where(f => f.DriveKind == DriveKind.DepartmentShared)
            .ToListAsync();
        sharedFolders.Should().BeEmpty();
    }

    [Fact]
    public async Task TransferUserAssets_ToPersonalPending_AfterShared_LeavesEmptyFolder()
    {
        // Arrange: cây "An" theo spec
        using var context = TestDbContextFactory.Create();
        var (tenant, dept, sourceUser, targetUser) = SeedBaseHierarchy(context);

        var baoCaoFolder = new Folder { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, Name = "Báo cáo" };
        var hopDongFolder = new Folder { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, Name = "Hợp đồng" };
        context.Folders.AddRange(baoCaoFolder, hopDongFolder);

        var q1 = new FileEntry { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwningDepartmentId = dept.Id, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, FolderId = baoCaoFolder.Id, Name = "Q1.xlsx", SizeBytes = 1000, StorageKey = "k_q1" };
        var q2 = new FileEntry { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwningDepartmentId = dept.Id, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, FolderId = baoCaoFolder.Id, Name = "Q2.xlsx", SizeBytes = 2000, StorageKey = "k_q2" };
        var hd01 = new FileEntry { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwningDepartmentId = dept.Id, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, FolderId = hopDongFolder.Id, Name = "HD-01.pdf", SizeBytes = 3000, StorageKey = "k_hd01" };
        var ghiChu = new FileEntry { Id = Guid.NewGuid(), TenantId = tenant.Id, DepartmentId = dept.Id, OwningDepartmentId = dept.Id, OwnerId = sourceUser.Id, DriveKind = DriveKind.Personal, DriveOwnerId = sourceUser.Id, FolderId = null, Name = "Ghi chú.docx", SizeBytes = 500, StorageKey = "k_ghichu" };
        context.FileEntries.AddRange(q1, q2, hd01, ghiChu);

        var otherUser = new User(tenant.Id, dept.Id, "binh@acme.com", "Bình", "Trần", null);
        context.Users.Add(otherUser);
        var shareQ1 = new DomainFileShare { Id = Guid.NewGuid(), FileEntryId = q1.Id, SharedWithUserId = otherUser.Id, CanRead = true };
        var shareHd = new DomainFileShare { Id = Guid.NewGuid(), FileEntryId = hd01.Id, SharedWithUserId = otherUser.Id, CanRead = true };
        context.FileShares.AddRange(shareQ1, shareHd);

        await context.SaveChangesAsync();

        var engine = CreateEngine(context);

        // Act: gọi shared trước
        await engine.TransferSharedFilesToDepartmentAsync(
            tenant.Id, sourceUser.Id, "An X", dept.Id, autoSaveChanges: true);

        // Rồi TransferUserAssetsAsync với MarkPendingHandover = true
        var request = new TransferAssetsRequest(
            TenantId: tenant.Id,
            SourceUserId: sourceUser.Id,
            SourceUserFullName: sourceUser.FullName,
            DestinationDriveKind: DriveKind.Personal,
            DestinationDriveOwnerId: targetUser.Id,
            OwningDepartmentId: dept.Id,
            MarkPendingHandover: true
        );
        var result = await engine.TransferUserAssetsAsync(request, autoSaveChanges: true);

        // Assert: [Bàn giao] có IsPendingHandover == true
        var handoverFolder = await context.Folders.FindAsync(result.HandoverFolderId);
        handoverFolder!.IsPendingHandover.Should().BeTrue();

        // [Bàn giao] chứa Q2, Hợp đồng (rỗng), Ghi chú.docx
        // Q2 vẫn trong personal drive (chưa bị chuyển sang Kho chung), nên phải được di chuyển vào [Bàn giao]
        var q2Db = await context.FileEntries.FindAsync(q2.Id);
        q2Db!.DriveKind.Should().Be(DriveKind.Personal);
        q2Db.DriveOwnerId.Should().Be(targetUser.Id);

        var ghiChuDb = await context.FileEntries.FindAsync(ghiChu.Id);
        ghiChuDb!.DriveOwnerId.Should().Be(targetUser.Id);
    }
}

