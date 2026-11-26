using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Files.LargeUpload;

public class UploadHardeningTests
{
    private const long TwoHundredMb = 200_000_000L;

    /// <summary>
    /// Seeds a scenario with quota large enough to handle 200 MB uploads.
    /// Returns (provider, tenant, dept, user, alloc).
    /// </summary>
    private static (StorageProvider provider, Tenant tenant, Department dept, User user, QuotaAllocation alloc)
        SeedLarge(CleanArchCqrs.Infrastructure.Persistence.AppDbContext ctx,
            StorageProviderType providerType = StorageProviderType.GoogleDrive)
    {
        const long large = 1_000_000_000L; // 1 GB quota
        var provider = new StorageProvider
        {
            Id = Guid.NewGuid(),
            Name = providerType + "-" + Guid.NewGuid().ToString("N")[..4],
            Type = providerType,
            TotalCapacityBytes = large,
            IsActive = true,
            ConfigEncrypted = string.Empty
        };
        var tenant = new Tenant
        {
            Id = Guid.NewGuid(), Name = "BigOrg", Code = "BIG" + Guid.NewGuid().ToString("N")[..3],
            StorageQuotaBytes = large
        };
        var dept = new Department
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "IT", Code = "IT" + Guid.NewGuid().ToString("N")[..3],
            QuotaBytes = large, IsActive = true
        };
        var user = new User(tenant.Id, dept.Id, $"u-{Guid.NewGuid():N}@test.example", "An", "Nguyen", null);
        var role = new Role { Id = Guid.NewGuid(), Name = "Employee" };
        var allocId = Guid.NewGuid();
        var alloc = new QuotaAllocation
        {
            Id = allocId, TenantId = tenant.Id,
            OwnerKind = QuotaOwnerKind.User, OwnerId = user.Id,
            StorageProviderId = provider.Id,
            RootAllocationId = allocId,
            GrantedBytes = large, UsedBytes = 0
        };
        var userQuota = new UserStorageQuota { UserId = user.Id, QuotaBytes = large, UsedBytes = 0 };
        ctx.StorageProviders.Add(provider);
        ctx.Tenants.Add(tenant);
        ctx.Departments.Add(dept);
        ctx.Users.Add(user);
        ctx.Roles.Add(role);
        ctx.UserRoles.Add(new UserRole { Id = Guid.NewGuid(), UserId = user.Id, RoleId = role.Id });
        ctx.QuotaAllocations.Add(alloc);
        ctx.UserStorageQuotas.Add(userQuota);
        ctx.ExternalFolders.Add(new ExternalFolder
        {
            Id = Guid.NewGuid(), TenantId = tenant.Id, StorageProviderId = provider.Id,
            NodeKind = ExternalFolderNodeKind.UserRoot, NodeId = user.Id,
            ExternalFolderId = "ext-folder-root"
        });
        return (provider, tenant, dept, user, alloc);
    }

    // ────────────────────────────────────────────────────────────────────────
    // Test 1: Google Drive BeginAsync is called with the declared size
    // ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task GoogleBegin_SendsDeclaredLength()
    {
        using var ctx = TestDbContextFactory.Create();
        var harness = new LargeUploadTestHarness();

        var (provider, tenant, dept, user, alloc) = SeedLarge(ctx, StorageProviderType.GoogleDrive);
        await ctx.SaveChangesAsync();

        harness.SetupCurrentUser(user, tenant, dept);

        // Capture sizeBytes passed to BeginAsync
        long capturedSizeBytes = -1;
        var storageMock = new Mock<IStorageService>();
        storageMock.As<IRangeObjectStorage>();
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.BeginAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string?>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, string?, long, CancellationToken>(
                (_, _, _, size, _) => capturedSizeBytes = size)
            .ReturnsAsync("https://upload.googleapis.com/resumable/fake-session");
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.InspectAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MultipartObjectInfo(TwoHundredMb, "application/octet-stream"));
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.AbortAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.GetProgressAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UploadProgress(TwoHundredMb, Array.Empty<MultipartPart>(), true));
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.ResolveCompletedAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ResolvedObject("resolved-key", TwoHundredMb, "application/octet-stream", null));
        harness.StorageFactoryMock.Setup(f => f.CreateService(It.IsAny<StorageProvider>()))
            .Returns(storageMock.Object);

        var svc = harness.BuildService(ctx);
        await svc.BeginAsync(new BeginMultipartUploadCommand("bigfile.bin", TwoHundredMb, null, null,
            Guid.NewGuid().ToString("N"), DriveKind.Personal), CancellationToken.None);

        // Verify BeginAsync was called with sizeBytes = 200_000_000
        storageMock.As<IMultipartObjectStorage>().Verify(
            s => s.BeginAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string?>(), TwoHundredMb, It.IsAny<CancellationToken>()),
            Times.Once);
        capturedSizeBytes.Should().Be(TwoHundredMb);
    }

    // ────────────────────────────────────────────────────────────────────────
    // Test 2: Raw upload with blocked extension is rejected before BeginAsync
    // ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RawBegin_BlockedExtension_Rejected()
    {
        using var ctx = TestDbContextFactory.Create();
        var harness = new LargeUploadTestHarness();

        var (provider, tenant, dept, user, alloc) = SeedLarge(ctx, StorageProviderType.GoogleDrive);
        await ctx.SaveChangesAsync();

        harness.SetupCurrentUser(user, tenant, dept);
        var storageMock = new Mock<IStorageService>();
        storageMock.As<IRangeObjectStorage>();
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.BeginAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string?>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("upload-id-should-not-be-called");
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.AbortAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        harness.StorageFactoryMock.Setup(f => f.CreateService(It.IsAny<StorageProvider>()))
            .Returns(storageMock.Object);

        var svc = harness.BuildService(ctx);
        var beginCmd = new BeginMultipartUploadCommand("setup.EXE", TwoHundredMb, null, null,
            Guid.NewGuid().ToString("N"), DriveKind.Personal, ArchiveKind: null);

        var act = () => svc.BeginAsync(beginCmd, CancellationToken.None);

        await act.Should().ThrowAsync<BlockedExtensionException>();

        // BeginAsync on the storage must NOT have been called
        storageMock.As<IMultipartObjectStorage>().Verify(
            s => s.BeginAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string?>(), It.IsAny<long>(), It.IsAny<CancellationToken>()),
            Times.Never);

        // No upload session should have been created (quota not reserved)
        var sessions = await ctx.FileUploadSessions.IgnoreQueryFilters().ToListAsync();
        sessions.Should().BeEmpty();
    }

    // ────────────────────────────────────────────────────────────────────────
    // Test 3: Raw complete where actual size differs by one byte is rejected
    // ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RawComplete_SizeOffByOne_Rejected()
    {
        using var ctx = TestDbContextFactory.Create();
        var harness = new LargeUploadTestHarness();

        var (provider, tenant, dept, user, alloc) = SeedLarge(ctx, StorageProviderType.GoogleDrive);
        await ctx.SaveChangesAsync();

        harness.SetupCurrentUser(user, tenant, dept);

        // Resolved size is one byte less than declared
        const long actualSize = TwoHundredMb - 1; // 199_999_999

        var storageMock = new Mock<IStorageService>();
        storageMock.As<IRangeObjectStorage>();
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.BeginAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string?>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("https://upload.googleapis.com/resumable/fake-session-2");
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.InspectAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MultipartObjectInfo(actualSize, "application/octet-stream"));
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.AbortAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.GetProgressAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UploadProgress(actualSize, Array.Empty<MultipartPart>(), true));
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.ResolveCompletedAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ResolvedObject("resolved-key-2", actualSize, "application/octet-stream", null));
        harness.StorageFactoryMock.Setup(f => f.CreateService(It.IsAny<StorageProvider>()))
            .Returns(storageMock.Object);

        var svc = harness.BuildService(ctx);
        var session = await svc.BeginAsync(new BeginMultipartUploadCommand("bigfile.bin", TwoHundredMb, null, null,
            Guid.NewGuid().ToString("N"), DriveKind.Personal, ArchiveKind: null), CancellationToken.None);

        var sessionObj = await ctx.FileUploadSessions.IgnoreQueryFilters()
            .SingleAsync(s => s.Id == session.SessionId);

        // Use S3-style parts completion to avoid key-mismatch interference
        var act = () => svc.CompleteAsync(
            new CompleteMultipartUploadCommand(session.SessionId, new[] { new MultipartPart(1, "etag-1") }, null),
            CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*199999999*");

        // No FileEntry should have been created
        var fileEntry = await ctx.FileEntries.IgnoreQueryFilters()
            .FirstOrDefaultAsync(f => f.Id == session.FileId);
        fileEntry.Should().BeNull();
    }
}
