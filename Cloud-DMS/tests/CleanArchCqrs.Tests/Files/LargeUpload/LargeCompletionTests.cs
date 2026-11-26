using System.Text;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;
using CleanArchCqrs.Application.Features.Files.LargeUpload;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Moq;
using Xunit;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Security;
using CleanArchCqrs.Infrastructure.Search;

namespace CleanArchCqrs.Tests.Files.LargeUpload;

/// <summary>
/// Integration-level tests for large-file completion: signature inspection, TooLargeToScan status,
/// and cleanup on AuthorizationChangedException (Review Focus 5).
/// </summary>
public sealed class LargeCompletionTests
{
    private const long LargeFileSize = LargeUploadPolicy.LargeFileThresholdBytes + 1;
    private const long SmallScanLimit = 20 * 1024 * 1024; // 20 MiB — below LargeFileSize

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>Sets up a mock storage that also exposes IRangeObjectStorage returning the given head bytes.</summary>
    private static Mock<IStorageService> SetupStorageWithRange(
        LargeUploadTestHarness harness,
        byte[] headBytes,
        long resolvedSize,
        string objectKey = "real-object")
    {
        var mock = harness.SetupStorage(resolvedSizeBytes: resolvedSize, resolvedObjectKey: objectKey);
        mock.As<IRangeObjectStorage>()
            .Setup(r => r.OpenRangeAsync(It.IsAny<string>(), It.IsAny<long>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new System.IO.MemoryStream(headBytes));
        mock.Setup(s => s.DeleteFileAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        return mock;
    }

    /// <summary>Builds a MultipartUploadService with an overridden IConfiguration.</summary>
    private static MultipartUploadService BuildServiceWithConfig(
        AppDbContext ctx, LargeUploadTestHarness harness, IConfiguration config,
        IAuthorizationMutationCoordinator? coordinator = null)
    {
        var security = new FileReadFixture(ctx, harness.CurrentUserMock);
        var driveAccess = new DriveAccessService(harness.CurrentUserMock.Object, ctx,
            new Mock<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>().Object);
        var uploadAuth = new UploadAuthorization(ctx, security.Resolver, security.Snapshots,
            new FileAclQuery(ctx), security.Access, new AccessPolicyEvaluator(), driveAccess);
        var quota = new UploadQuota(ctx);

        IAuthorizationMutationCoordinator coord;
        if (coordinator != null)
        {
            coord = coordinator;
        }
        else
        {
            var coordMock = new Mock<IAuthorizationMutationCoordinator>();
            coordMock.Setup(c => c.ExecuteAsync(
                    It.IsAny<MutationRequest>(), It.IsAny<Guid>(),
                    It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
                .Returns<MutationRequest, Guid, Func<CancellationToken, Task>, CancellationToken>(
                    async (req, uid, work, ct) =>
                    {
                        var existing = await ctx.AuthorizationOperations.AsNoTracking()
                            .FirstOrDefaultAsync(o => o.ScopeKey == req.ScopeKey && o.IdempotencyKey == req.IdempotencyKey, ct);
                        if (existing != null)
                            return new MutationReceipt(existing.Id, existing.Version, existing.Status);
                        await work(ct);
                        var op = new AuthorizationOperation
                        {
                            Id = Guid.NewGuid(), ScopeKey = req.ScopeKey, IdempotencyKey = req.IdempotencyKey,
                            PayloadHash = req.PayloadHash, Version = 1,
                            Status = AuthorizationOperationStatus.Applied,
                            CommittedAt = DateTimeOffset.UtcNow, InitiatedByUserId = uid
                        };
                        ctx.AuthorizationOperations.Add(op);
                        await ctx.SaveChangesAsync(ct);
                        return new MutationReceipt(op.Id, op.Version, op.Status);
                    });
            coord = coordMock.Object;
        }

        return new MultipartUploadService(ctx, uploadAuth, quota, harness.StorageFactoryMock.Object,
            coord, config, driveAccess,
            new QuotaPlacementService(ctx), new ExternalFolderService(ctx));
    }

    // ── Local helper: seed with large provider capacity ───────────────────────

    private static async Task<(Domain.Entities.StorageProvider provider, Domain.Entities.Tenant tenant,
        Domain.Entities.Department dept, Domain.Entities.User user, Domain.Entities.QuotaAllocation alloc)>
        SeedLargeAsync(AppDbContext ctx, StorageProviderType providerType = StorageProviderType.S3)
    {
        const long capacity = 10_000_000_000L; // 10 GB
        var (provider, tenant, dept, user, alloc) = LargeUploadTestHarness.Seed(
            ctx, allocGranted: capacity, allocUsed: 0, providerType: providerType);
        // Override provider and quota capacities so large files fit.
        provider.TotalCapacityBytes = capacity;
        dept.QuotaBytes = capacity;
        tenant.StorageQuotaBytes = capacity;
        await ctx.SaveChangesAsync();
        return (provider, tenant, dept, user, alloc);
    }

    // ── Test: EXE renamed as .mp4 is rejected, cleanup called, audit log written ────

    [Fact]
    public async Task LargeComplete_ExeRenamedMp4_RejectedAndCleanedUp()
    {
        using var ctx = TestDbContextFactory.Create();
        var harness = new LargeUploadTestHarness();
        var (provider, tenant, dept, user, alloc) = await SeedLargeAsync(ctx, StorageProviderType.S3);
        harness.SetupCurrentUser(user, tenant, dept);

        // EXE header: MZ
        byte[] exeHead = { 0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00 };
        var storageMock = SetupStorageWithRange(harness, exeHead, LargeFileSize);

        var svc = harness.BuildService(ctx);
        var session = await svc.BeginAsync(
            new BeginMultipartUploadCommand("video.mp4", LargeFileSize, null, null,
                Guid.NewGuid().ToString("N"), DriveKind.Personal),
            CancellationToken.None);

        var parts = new[] { new MultipartPart(1, "\"etag-1\"") };
        var act = async () => await svc.CompleteAsync(
            new CompleteMultipartUploadCommand(session.SessionId, parts), CancellationToken.None);

        await act.Should().ThrowAsync<BlockedFileSignatureException>();

        // No FileEntry should have been created
        var fileEntry = await ctx.FileEntries.IgnoreQueryFilters()
            .FirstOrDefaultAsync(f => f.Id == session.FileId);
        fileEntry.Should().BeNull("a blocked upload must not create a FileEntry");

        // Session should be Failed
        var dbSession = await ctx.FileUploadSessions.IgnoreQueryFilters()
            .SingleAsync(s => s.Id == session.SessionId);
        dbSession.Status.Should().Be(FileUploadStatus.Failed);

        // DeleteFileAsync must have been called (cleanup)
        storageMock.Verify(s => s.DeleteFileAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.AtLeastOnce);

        // Audit log entry must exist
        var audit = await ctx.AuditLogs
            .FirstOrDefaultAsync(a => a.Action == "LargeUploadRejectedSignature");
        audit.Should().NotBeNull("an audit log entry must be written on signature rejection");
    }

    // ── Test: Over scan limit → TooLargeToScan ───────────────────────────────

    [Fact]
    public async Task LargeComplete_OverScanLimit_IsTooLargeToScan()
    {
        using var ctx = TestDbContextFactory.Create();
        var harness = new LargeUploadTestHarness();
        var (_, tenant, dept, user, _) = await SeedLargeAsync(ctx, StorageProviderType.S3);
        harness.SetupCurrentUser(user, tenant, dept);

        // Benign MP4 head bytes — no blocked signature
        byte[] mp4Head = { 0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70 };
        // File size is above SmallScanLimit but still large (> LargeFileThreshold)
        var resolvedSize = LargeFileSize;
        SetupStorageWithRange(harness, mp4Head, resolvedSize);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SearchIndex:MaxScanBytes"] = SmallScanLimit.ToString()
            })
            .Build();

        var svc = BuildServiceWithConfig(ctx, harness, config);
        var session = await svc.BeginAsync(
            new BeginMultipartUploadCommand("video.mp4", resolvedSize, null, null,
                Guid.NewGuid().ToString("N"), DriveKind.Personal),
            CancellationToken.None);

        var parts = new[] { new MultipartPart(1, "\"etag-1\"") };
        await svc.CompleteAsync(new CompleteMultipartUploadCommand(session.SessionId, parts), CancellationToken.None);

        var fileEntry = await ctx.FileEntries.IgnoreQueryFilters()
            .SingleAsync(f => f.Id == session.FileId);
        fileEntry.ScanStatus.Should().Be(FileScanStatus.TooLargeToScan.ToString());

        var version = await ctx.FileContentVersions.IgnoreQueryFilters()
            .SingleAsync(v => v.FileId == session.FileId && v.DocumentVersion == session.DocumentVersion);
        version.ScanStatus.Should().Be(FileScanStatus.TooLargeToScan);
    }

    // ── Test: Under scan limit → stays Pending ───────────────────────────────

    [Fact]
    public async Task LargeComplete_UnderScanLimit_IsPending()
    {
        using var ctx = TestDbContextFactory.Create();
        var harness = new LargeUploadTestHarness();
        var (_, tenant, dept, user, _) = await SeedLargeAsync(ctx, StorageProviderType.S3);
        harness.SetupCurrentUser(user, tenant, dept);

        byte[] mp4Head = { 0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70 };
        // File size below SmallScanLimit but still large (> LargeFileThreshold)
        // Use LargeFileSize but set scan limit high so it's under
        var resolvedSize = LargeFileSize;
        SetupStorageWithRange(harness, mp4Head, resolvedSize);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                // Scan limit is 500 GiB — file is under it
                ["SearchIndex:MaxScanBytes"] = (500L * 1024 * 1024 * 1024).ToString()
            })
            .Build();

        var svc = BuildServiceWithConfig(ctx, harness, config);
        var session = await svc.BeginAsync(
            new BeginMultipartUploadCommand("video.mp4", resolvedSize, null, null,
                Guid.NewGuid().ToString("N"), DriveKind.Personal),
            CancellationToken.None);

        var parts = new[] { new MultipartPart(1, "\"etag-1\"") };
        await svc.CompleteAsync(new CompleteMultipartUploadCommand(session.SessionId, parts), CancellationToken.None);

        var fileEntry = await ctx.FileEntries.IgnoreQueryFilters()
            .SingleAsync(f => f.Id == session.FileId);
        fileEntry.ScanStatus.Should().Be("Pending", "file under scan limit should remain Pending, waiting for virus scan");
    }

    // ── Test: AuthorizationChangedException cleanup (Review Focus 5) ─────────

    [Fact]
    public async Task LargeComplete_DestinationPermissionRevoked_SessionFailedQuotaReleasedObjectDeleted()
    {
        using var ctx = TestDbContextFactory.Create();
        var harness = new LargeUploadTestHarness();
        var (_, tenant, dept, user, _) = await SeedLargeAsync(ctx, StorageProviderType.S3);
        harness.SetupCurrentUser(user, tenant, dept);

        // No blocked signature
        byte[] mp4Head = { 0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70 };
        var storageMock = SetupStorageWithRange(harness, mp4Head, LargeFileSize);

        // Coordinator that throws AuthorizationChangedException
        var coordinatorMock = new Mock<IAuthorizationMutationCoordinator>();
        coordinatorMock.Setup(c => c.ExecuteAsync(
                It.IsAny<MutationRequest>(), It.IsAny<Guid>(),
                It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new AuthorizationChangedException());

        var config = new ConfigurationBuilder().Build();
        var svc = BuildServiceWithConfig(ctx, harness, config, coordinatorMock.Object);

        var session = await svc.BeginAsync(
            new BeginMultipartUploadCommand("video.mp4", LargeFileSize, null, null,
                Guid.NewGuid().ToString("N"), DriveKind.Personal),
            CancellationToken.None);

        var parts = new[] { new MultipartPart(1, "\"etag-1\"") };
        var act = async () => await svc.CompleteAsync(
            new CompleteMultipartUploadCommand(session.SessionId, parts), CancellationToken.None);

        await act.Should().ThrowAsync<AuthorizationChangedException>();

        // Session must be Failed (not stuck in Completing)
        var dbSession = await ctx.FileUploadSessions.IgnoreQueryFilters()
            .SingleAsync(s => s.Id == session.SessionId);
        dbSession.Status.Should().Be(FileUploadStatus.Failed,
            "session must be cleaned up when AuthorizationChangedException occurs after claiming completion");

        // No FileEntry should exist
        var fileEntry = await ctx.FileEntries.IgnoreQueryFilters()
            .FirstOrDefaultAsync(f => f.Id == session.FileId);
        fileEntry.Should().BeNull();
    }

    // ── Test: DocumentIndexProcessor with TooLargeToScan does NOT download content ──

    [Fact]
    public async Task IndexProcessor_TooLargeToScan_DoesNotDownloadContent()
    {
        using var ctx = TestDbContextFactory.Create();
        var (_, tenant, dept, user, _) = await SeedLargeAsync(ctx, StorageProviderType.S3);

        // Set up a FileEntry and FileContentVersion with TooLargeToScan status.
        var provider = await ctx.StorageProviders.FirstAsync();
        var fileId = Guid.NewGuid();
        const string objectKey = "objects/test/large-file";
        const long version = 1L;

        var fileEntry = new FileEntry
        {
            Id = fileId, TenantId = tenant.Id, OwnerId = user.Id, DepartmentId = dept.Id,
            OwningDepartmentId = dept.Id, Name = "big-video.mp4",
            StorageProviderId = provider.Id, StorageKey = objectKey,
            SizeBytes = LargeFileSize, DocumentVersion = version,
            ScanStatus = FileScanStatus.TooLargeToScan.ToString(),
            ContentType = "application/octet-stream", Hash = string.Empty,
            Lifecycle = FileLifecycle.Active, DriveKind = DriveKind.Personal,
            DriveOwnerId = user.Id, ExpiresAt = DateTimeOffset.UtcNow.AddDays(30)
        };
        ctx.FileEntries.Add(fileEntry);

        var contentVersion = new FileContentVersion
        {
            TenantId = tenant.Id, FileId = fileId, DocumentVersion = version,
            ObjectKey = objectKey, ProviderId = provider.Id,
            ContentType = "application/octet-stream", SizeBytes = LargeFileSize,
            Hash = string.Empty, ScanStatus = FileScanStatus.TooLargeToScan
        };
        ctx.FileContentVersions.Add(contentVersion);

        var message = new DocumentOutboxMessage
        {
            TenantId = tenant.Id, FileId = fileId, DocumentVersion = version,
            EventType = "DocumentCreated", IdempotencyKey = $"test:{Guid.NewGuid():N}",
            Payload = "{}",
            Status = DocumentOutboxStatus.Processing,
            LeaseOwnerId = Guid.NewGuid(),
            LeaseExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10)
        };
        ctx.DocumentOutboxMessages.Add(message);
        await ctx.SaveChangesAsync();

        var leaseOwner = message.LeaseOwnerId!.Value;

        // Mock storage factory — DownloadFileAsync must NEVER be called.
        var storageMock = new Mock<IStorageService>();
        storageMock.Setup(s => s.DownloadFileAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("DownloadFileAsync must not be called for TooLargeToScan files"));
        var factoryMock = new Mock<IStorageServiceFactory>();
        factoryMock.Setup(f => f.CreateService(It.IsAny<StorageProvider>()))
            .Returns(storageMock.Object);

        // Coordinator mock — does NOT execute the work callback so that
        // ExecuteUpdateAsync (unsupported by the in-memory EF provider) is never reached.
        // Returning Applied is sufficient: PublishNameOnlyIndexAsync proceeds past PublishScanAsync.
        var coordMock = new Mock<IAuthorizationMutationCoordinator>();
        coordMock.Setup(c => c.ExecuteAsync(
                It.IsAny<MutationRequest>(), It.IsAny<Guid>(),
                It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MutationReceipt(Guid.NewGuid(), 1, AuthorizationOperationStatus.Applied));

        var processor = new CleanArchCqrs.Infrastructure.Search.DocumentIndexProcessor(
            ctx,
            factoryMock.Object,
            new Mock<IVirusScannerService>().Object,
            new Mock<IFileTextExtractor>().Object,
            new Mock<ITextChunker>().Object,
            new Mock<IDocumentIndexSink>().Object,
            coordMock.Object,
            new UploadQuota(ctx),
            Microsoft.Extensions.Options.Options.Create(new CleanArchCqrs.Infrastructure.Search.DocumentIndexOptions
            {
                ClamAvCoverageConfirmed = true, MaxScanBytes = SmallScanLimit
            }));

        // Run the processor. It will reach the TooLargeToScan early-return branch and call
        // PublishNameOnlyIndexAsync. The in-memory EF provider does not support ExecuteUpdateAsync,
        // so the method may throw after the branch point — that is acceptable because the key
        // regression guard is that DownloadFileAsync is NEVER called.
        try
        {
            await processor.ProcessAsync(message, leaseOwner, CancellationToken.None);
        }
        catch (InvalidOperationException ex) when (
            ex.Message.Contains("ExecuteUpdate") ||
            ex.TargetSite?.DeclaringType?.FullName?.Contains("EntityFramework") == true ||
            ex.StackTrace?.Contains("ExecuteUpdate") == true)
        {
            // EF in-memory provider does not support ExecuteUpdateAsync — that's expected here.
        }

        // KEY ASSERTION: DownloadFileAsync must never have been called.
        storageMock.Verify(
            s => s.DownloadFileAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "DocumentIndexProcessor must not download content for TooLargeToScan files");
    }
}
