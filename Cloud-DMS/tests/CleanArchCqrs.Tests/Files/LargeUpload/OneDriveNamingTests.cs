using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Commands.RenameFile;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.LargeUpload;
using CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Security;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Files.LargeUpload;

/// <summary>
/// Tests for Task 12: OneDrive real-name support for large files and rename synchronization.
/// </summary>
public sealed class OneDriveNamingTests
{
    // ══════════════════════════════════════════════════════════════════════════
    // OneDriveNameSanitizer unit tests
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public void Sanitize_RemovesForbiddenChars()
    {
        // "Báo cáo: Q3?.mp4" → "Báo cáo_ Q3_.mp4"
        var result = OneDriveNameSanitizer.Sanitize("Báo cáo: Q3?.mp4", 255);
        result.Should().Be("Báo cáo_ Q3_.mp4");
    }

    [Fact]
    public void Sanitize_TrimsTrailingDotsAndSpaces()
    {
        var result = OneDriveNameSanitizer.Sanitize("MyFile   ...", 255);
        result.Should().Be("MyFile");
    }

    [Fact]
    public void Sanitize_TruncatesKeepingExtension()
    {
        // 300-char name with .mp4 extension → ≤ 255 chars, still ends with .mp4
        var longStem = new string('a', 296);
        var input = longStem + ".mp4"; // 300 chars total
        var result = OneDriveNameSanitizer.Sanitize(input, 255);
        result.Length.Should().BeLessOrEqualTo(255);
        result.Should().EndWith(".mp4");
    }

    [Fact]
    public void Sanitize_ReplacesSlashAndBackslash()
    {
        var result = OneDriveNameSanitizer.Sanitize("path/to\\file.docx", 255);
        result.Should().Be("path_to_file.docx");
    }

    [Fact]
    public void Sanitize_EmptyInput_ReturnsFallback()
    {
        OneDriveNameSanitizer.Sanitize("", 255).Should().Be("_");
    }

    // ══════════════════════════════════════════════════════════════════════════
    // Begin_OneDriveLarge_KeyEndsWithSanitizedName
    // ══════════════════════════════════════════════════════════════════════════

    // Local helper: seeds for OneDrive with enough provider capacity for large files
    private static async Task<(StorageProvider provider, Tenant tenant, Department dept, User user)>
        SeedOneDriveLargeAsync(AppDbContext ctx, long capacity = 10_000_000_000L)
    {
        var provider = new StorageProvider
        {
            Id = Guid.NewGuid(),
            Name = "OneDrive-" + Guid.NewGuid().ToString("N")[..4],
            Type = StorageProviderType.OneDrive,
            TotalCapacityBytes = capacity,
            IsActive = true,
            ConfigEncrypted = string.Empty
        };
        var tenant = new Tenant
        {
            Id = Guid.NewGuid(), Name = "BigOrg", Code = "BIG" + Guid.NewGuid().ToString("N")[..3],
            StorageQuotaBytes = capacity
        };
        var dept = new Department
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "IT",
            Code = "IT" + Guid.NewGuid().ToString("N")[..3],
            QuotaBytes = capacity, IsActive = true
        };
        var user = new User(tenant.Id, dept.Id, $"u-{Guid.NewGuid():N}@test.example", "An", "Nguyen", null);
        var role = new Role { Id = Guid.NewGuid(), Name = "Employee" };
        var allocId = Guid.NewGuid();
        var alloc = new QuotaAllocation
        {
            Id = allocId, TenantId = tenant.Id,
            OwnerKind = QuotaOwnerKind.User, OwnerId = user.Id,
            StorageProviderId = provider.Id, RootAllocationId = allocId,
            GrantedBytes = capacity, UsedBytes = 0
        };
        ctx.StorageProviders.Add(provider);
        ctx.Tenants.Add(tenant);
        ctx.Departments.Add(dept);
        ctx.Users.Add(user);
        ctx.Roles.Add(role);
        ctx.UserRoles.Add(new UserRole { Id = Guid.NewGuid(), UserId = user.Id, RoleId = role.Id });
        ctx.QuotaAllocations.Add(alloc);
        ctx.UserStorageQuotas.Add(new UserStorageQuota { UserId = user.Id, QuotaBytes = capacity, UsedBytes = 0 });
        ctx.ExternalFolders.Add(new ExternalFolder
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, StorageProviderId = provider.Id,
            NodeKind = ExternalFolderNodeKind.UserRoot, NodeId = user.Id,
            ExternalFolderId = "ext-folder-root"
        });
        await ctx.SaveChangesAsync();
        return (provider, tenant, dept, user);
    }

    [Fact]
    public async Task Begin_OneDriveLarge_KeyEndsWithSanitizedName()
    {
        using var ctx = TestDbContextFactory.Create();
        const long largeSize = LargeUploadPolicy.LargeFileThresholdBytes + 1;

        var (provider, tenant, dept, user) = await SeedOneDriveLargeAsync(ctx);

        var harness = new LargeUploadTestHarness();
        harness.SetupCurrentUser(user, tenant, dept);

        // Capture the key passed to BeginAsync
        string? capturedKey = null;
        var storageMock = new Mock<IStorageService>();
        storageMock.As<IRangeObjectStorage>();
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.BeginAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string?>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, string?, long, CancellationToken>(
                (key, _, _, _, _) => capturedKey = key)
            .ReturnsAsync("upload-url");
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.InspectAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MultipartObjectInfo(largeSize, "application/octet-stream"));
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.AbortAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        harness.StorageFactoryMock.Setup(f => f.CreateService(It.IsAny<StorageProvider>()))
            .Returns(storageMock.Object);

        var svc = harness.BuildService(ctx);
        const string fileName = "Báo cáo: Q3?.mp4";
        var sanitized = OneDriveNameSanitizer.Sanitize(fileName, 255);

        await svc.BeginAsync(new BeginMultipartUploadCommand(
            fileName, largeSize, null, null, Guid.NewGuid().ToString("N"), DriveKind.Personal),
            CancellationToken.None);

        capturedKey.Should().NotBeNull();
        capturedKey!.Should().EndWith("/" + sanitized);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // Rename_ProviderFails_SetsOutOfSyncAndRenameStillSucceeds
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Rename_ProviderFails_SetsOutOfSyncAndRenameStillSucceeds()
    {
        using var ctx = TestDbContextFactory.Create();

        var (provider, tenant, dept, user, _) = LargeUploadTestHarness.Seed(ctx,
            allocGranted: 10_000_000_000L, providerType: StorageProviderType.OneDrive);
        await ctx.SaveChangesAsync();

        var file = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            OwnerId = user.Id,
            DriveOwnerId = user.Id,
            DriveKind = DriveKind.Personal,
            Name = "original.mp4",
            ContentType = "application/octet-stream",
            SizeBytes = LargeUploadPolicy.LargeFileThresholdBytes + 1,
            Lifecycle = FileLifecycle.Active,
            ScanStatus = "Clean",
            StorageProviderId = provider.Id,
            StorageKey = "onedrive-item-id-abc123",
            DocumentVersion = 1,
            ProviderNameOutOfSync = false
        };
        ctx.FileEntries.Add(file);
        await ctx.SaveChangesAsync();

        // Storage mock that throws on RenameItemAsync
        var currentUserMock = new Mock<ICurrentUserService>();
        currentUserMock.Setup(x => x.UserId).Returns(user.Id);
        currentUserMock.Setup(x => x.TenantId).Returns(tenant.Id);
        currentUserMock.Setup(x => x.DepartmentId).Returns(dept.Id);
        currentUserMock.Setup(x => x.Role).Returns("Employee");
        currentUserMock.Setup(x => x.IsAuthenticated).Returns(true);

        var storageMock = new Mock<IStorageService>();
        storageMock.As<IItemRenameStorage>()
            .Setup(s => s.RenameItemAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("OneDrive unavailable"));
        var storageFactory = new Mock<IStorageServiceFactory>();
        storageFactory.Setup(f => f.CreateService(It.IsAny<StorageProvider>()))
            .Returns(storageMock.Object);

        var driveAccess = new DriveAccessService(currentUserMock.Object, ctx,
            new Mock<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>().Object);
        var lockGuard = new Mock<IHandoverLockGuard>();
        lockGuard.Setup(l => l.EnsureNotLockedAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var deptAuth = new Mock<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>();

        var renameLogger = new Mock<Microsoft.Extensions.Logging.ILogger<RenameFileCommandHandler>>();
        var handler = new RenameFileCommandHandler(ctx, driveAccess, deptAuth.Object, lockGuard.Object, storageFactory.Object, renameLogger.Object);

        var result = await handler.Handle(new RenameFileCommand(file.Id, "new name.mp4"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var updated = await ctx.FileEntries.FindAsync(file.Id);
        updated!.Name.Should().Be("new name.mp4");
        updated.ProviderNameOutOfSync.Should().BeTrue();
    }

    // ══════════════════════════════════════════════════════════════════════════
    // Link_OutOfSync_IsProxied — Task 11's CreateDownloadLinkHandler must force
    // proxied mode when ProviderNameOutOfSync=true (covered by Task 11; verified here)
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Link_OutOfSync_IsProxied()
    {
        // This delegates to the DownloadLinkTests infrastructure to verify the Task 11 integration.
        // A file with ProviderNameOutOfSync=true on OneDrive should use proxied mode.
        var ctx = TestDbContextFactory.Create();
        var currentUserMock = new Mock<ICurrentUserService>();

        var (provider, tenant, _, user, _) = LargeUploadTestHarness.Seed(ctx,
            providerType: StorageProviderType.OneDrive);
        tenant.AllowUnscannedLargeFileDownload = true;
        await ctx.SaveChangesAsync();

        currentUserMock.Setup(x => x.UserId).Returns(user.Id);
        currentUserMock.Setup(x => x.TenantId).Returns(tenant.Id);
        currentUserMock.Setup(x => x.Role).Returns("Employee");
        currentUserMock.Setup(x => x.IsAuthenticated).Returns(true);

        var file = new FileEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            OwnerId = user.Id,
            DriveOwnerId = user.Id,
            DriveKind = DriveKind.Personal,
            Name = "file.mp4",
            ContentType = "application/octet-stream",
            SizeBytes = LargeUploadPolicy.LargeFileThresholdBytes + 1,
            Lifecycle = FileLifecycle.Active,
            ScanStatus = "Clean",
            StorageProviderId = provider.Id,
            StorageKey = "onedrive-item-id-xyz",
            DocumentVersion = 1,
            ProviderNameOutOfSync = true   // <-- out of sync flag set
        };
        ctx.FileEntries.Add(file);
        var content = new FileContentVersion
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            FileId = file.Id,
            DocumentVersion = 1,
            ObjectKey = file.StorageKey,
            ProviderId = provider.Id,
            ContentType = "application/octet-stream",
            SizeBytes = file.SizeBytes,
            ScanStatus = FileScanStatus.Clean
        };
        ctx.FileContentVersions.Add(content);
        await ctx.SaveChangesAsync();

        var fixture = new FileReadFixture(ctx, currentUserMock);
        var storageFactory = new Mock<IStorageServiceFactory>();
        // OneDrive implements IDirectDownloadStorage — but ProviderNameOutOfSync forces proxied
        var storageMock = new Mock<IStorageService>();
        storageMock.As<IDirectDownloadStorage>()
            .Setup(s => s.CreateDownloadUrlAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CleanArchCqrs.Application.Common.Models.Files.ObjectReadAccess(
                new Uri("https://onedrive.example.test/dl"),
                DateTimeOffset.UtcNow.AddMinutes(55), true));
        storageFactory.Setup(f => f.CreateService(It.IsAny<StorageProvider>()))
            .Returns(storageMock.Object);

        var ticketStore = new CleanArchCqrs.Infrastructure.Services.Downloads.DownloadTicketStore(
            new Microsoft.Extensions.Caching.Memory.MemoryCache(
                new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()));
        var opts = Microsoft.Extensions.Options.Options.Create(new LargeUploadOptions());
        var httpCtxAccessor = new Mock<Microsoft.AspNetCore.Http.IHttpContextAccessor>();
        httpCtxAccessor.Setup(x => x.HttpContext).Returns((Microsoft.AspNetCore.Http.HttpContext?)null);

        var handler = new CleanArchCqrs.Application.Features.Files.Downloads.CreateDownloadLinkHandler(
            ctx, fixture.Resolver, fixture.Access, currentUserMock.Object,
            storageFactory.Object, ticketStore, opts, httpCtxAccessor.Object);

        var dto = await handler.Handle(
            new CleanArchCqrs.Application.Features.Files.Downloads.CreateDownloadLinkCommand(file.Id, false),
            CancellationToken.None);

        // ProviderNameOutOfSync=true → must be proxied regardless of IDirectDownloadStorage
        dto.Mode.Should().Be("proxied");
    }
}
