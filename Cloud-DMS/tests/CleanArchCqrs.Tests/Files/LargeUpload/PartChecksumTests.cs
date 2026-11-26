using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;
using CleanArchCqrs.Application.Features.Files.LargeUpload;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Quota;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Security;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Files.LargeUpload;

/// <summary>
/// Unit tests for per-part SHA-256 checksum enforcement (spec 5.8 Task 8).
/// </summary>
public sealed class PartChecksumTests
{
    // ── helpers ─────────────────────────────────────────────────────────────

    private static FileUploadSession MakeS3LargeSession(Tenant tenant, User user,
        StorageProvider provider, QuotaAllocation alloc, bool withChecksum = true)
    {
        return new FileUploadSession
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            UserId = user.Id,
            QuotaUserId = user.Id,
            FileId = Guid.NewGuid(),
            DocumentVersion = 1,
            ProviderId = provider.Id,
            ObjectKey = "objects/fake/checksum-test",
            MultipartUploadId = "upload-id-chk",
            FileName = "bigfile.bin",
            ContentType = "application/octet-stream",
            IsLargeFile = true,
            Status = FileUploadStatus.Pending,
            ReservedBytes = 200_000_000,
            PartSizeBytes = 8 * 1024 * 1024,
            TotalParts = 25,
            IdempotencyKey = Guid.NewGuid().ToString("N"),
            RequestHash = Guid.NewGuid().ToString("N"),
            LastActivityAt = DateTimeOffset.UtcNow,
            AbsoluteExpiresAt = DateTimeOffset.UtcNow.AddDays(7),
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(24),
            QuotaAllocationId = alloc.Id,
            ChecksumAlgorithm = withChecksum ? "SHA256" : null,
        };
    }

    private static MultipartUploadService BuildPresignService(
        AppDbContext ctx, LargeUploadTestHarness harness,
        Mock<IMultipartObjectStorage>? storageMock = null)
    {
        var opts = new LargeUploadOptions();
        opts.Upload.SessionIdleTimeout = TimeSpan.FromHours(24);
        opts.Upload.SessionMaxLifetime = TimeSpan.FromDays(7);
        opts.Upload.S3PartConcurrency = 4;

        var optionsMock = new Mock<IOptions<LargeUploadOptions>>();
        optionsMock.Setup(o => o.Value).Returns(opts);

        if (storageMock is not null)
        {
            var svcMock = new Mock<IStorageService>();
            svcMock.As<IMultipartObjectStorage>()
                .Setup(s => s.PresignPartAsync(It.IsAny<string>(), It.IsAny<string>(),
                    It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .Returns<string, string, int, TimeSpan, string?, CancellationToken>(
                    (key, uid, num, life, chk, ct) =>
                        storageMock.Object.PresignPartAsync(key, uid, num, life, chk, ct));
            harness.StorageFactoryMock.Setup(f => f.CreateService(It.IsAny<StorageProvider>()))
                .Returns(svcMock.Object);
        }

        var security = new FileReadFixture(ctx, harness.CurrentUserMock);
        var driveAccess = new DriveAccessService(harness.CurrentUserMock.Object, ctx,
            new Mock<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>().Object);
        var uploadAuth = new UploadAuthorization(ctx, security.Resolver, security.Snapshots,
            new FileAclQuery(ctx), security.Access, new AccessPolicyEvaluator(), driveAccess);
        var coordinatorMock = new Mock<IAuthorizationMutationCoordinator>();

        return new MultipartUploadService(ctx, uploadAuth,
            new UploadQuota(ctx),
            harness.StorageFactoryMock.Object, coordinatorMock.Object,
            new ConfigurationBuilder().AddInMemoryCollection().Build(),
            driveAccess, new QuotaPlacementService(ctx), new ExternalFolderService(ctx),
            largeUploadOptions: optionsMock.Object);
    }

    // ── Test 1: checksum is forwarded to storage ──────────────────────────────

    [Fact]
    public async Task Presign_S3_PassesChecksumToStorage()
    {
        using var ctx = TestDbContextFactory.Create();
        var (provider, tenant, dept, user, alloc) =
            LargeUploadTestHarness.Seed(ctx, 10_000_000_000L, providerType: StorageProviderType.S3);
        await ctx.SaveChangesAsync();

        var session = MakeS3LargeSession(tenant, user, provider, alloc, withChecksum: true);
        ctx.FileUploadSessions.Add(session);
        await ctx.SaveChangesAsync();

        var harness = new LargeUploadTestHarness();
        harness.SetupCurrentUser(user, tenant, dept);

        // Capture what checksum was passed to PresignPartAsync
        string? capturedChecksum = null;
        var storageMock = new Mock<IMultipartObjectStorage>();
        storageMock
            .Setup(s => s.PresignPartAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(),
                It.IsAny<TimeSpan>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, int, TimeSpan, string?, CancellationToken>(
                (_, _, _, _, chk, _) => capturedChecksum = chk)
            .ReturnsAsync(new Uri("https://s3.example.test/presigned"));

        var svc = BuildPresignService(ctx, harness, storageMock);

        const string checksum = "abc123sha256base64==";
        await svc.PresignAsync(new PresignMultipartPartCommand(session.Id, 1, checksum), CancellationToken.None);

        capturedChecksum.Should().Be(checksum);
    }

    // ── Test 2: large S3 session rejects presign without checksum ─────────────

    [Fact]
    public async Task Presign_S3_LargeSession_WithoutChecksum_Succeeds()
    {
        // After C3: SHA-256 checksum enforcement removed from presign (SDK cannot sign the header).
        // Large S3 sessions accept optional checksum; no checksum is also valid.
        using var ctx = TestDbContextFactory.Create();
        var (provider, tenant, dept, user, alloc) =
            LargeUploadTestHarness.Seed(ctx, 10_000_000_000L, providerType: StorageProviderType.S3);
        await ctx.SaveChangesAsync();

        var session = MakeS3LargeSession(tenant, user, provider, alloc, withChecksum: false);
        ctx.FileUploadSessions.Add(session);
        await ctx.SaveChangesAsync();

        var harness = new LargeUploadTestHarness();
        harness.SetupCurrentUser(user, tenant, dept);
        harness.SetupStorage();

        var svc = BuildPresignService(ctx, harness);

        // No checksum supplied → should succeed
        var result = await svc.PresignAsync(new PresignMultipartPartCommand(session.Id, 1, null), CancellationToken.None);
        result.Should().NotBeNull();
    }

    // ── Test 3: zip (non-S3) sessions do not require checksum ─────────────────

    [Fact]
    public async Task Presign_ZipSession_ChecksumOptional()
    {
        using var ctx = TestDbContextFactory.Create();
        // Use Google Drive — no ChecksumAlgorithm set
        var (provider, tenant, dept, user, alloc) =
            LargeUploadTestHarness.Seed(ctx, 10_000_000_000L, providerType: StorageProviderType.GoogleDrive);
        await ctx.SaveChangesAsync();

        var resumableUri = "https://googleapis.example.test/resumable/upload";
        var session = new FileUploadSession
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            UserId = user.Id,
            QuotaUserId = user.Id,
            FileId = Guid.NewGuid(),
            DocumentVersion = 1,
            ProviderId = provider.Id,
            ObjectKey = "objects/fake/zip-session",
            MultipartUploadId = resumableUri,
            FileName = "archive.zip",
            ContentType = "application/x-clouddms-zip-folder",
            IsLargeFile = true,
            Status = FileUploadStatus.Pending,
            ReservedBytes = 200_000_000,
            PartSizeBytes = 0,
            TotalParts = 0,
            IdempotencyKey = Guid.NewGuid().ToString("N"),
            RequestHash = Guid.NewGuid().ToString("N"),
            LastActivityAt = DateTimeOffset.UtcNow,
            AbsoluteExpiresAt = DateTimeOffset.UtcNow.AddDays(7),
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(24),
            QuotaAllocationId = alloc.Id,
            ChecksumAlgorithm = null, // no checksum for non-S3
        };
        ctx.FileUploadSessions.Add(session);
        await ctx.SaveChangesAsync();

        var harness = new LargeUploadTestHarness();
        harness.SetupCurrentUser(user, tenant, dept);
        harness.SetupStorage();

        var svc = BuildPresignService(ctx, harness);

        // No checksum → should succeed for Google Drive session
        var result = await svc.PresignAsync(
            new PresignMultipartPartCommand(session.Id, 0, null), CancellationToken.None);

        // Google Drive returns the upload URL as the presigned URI
        result.Url.ToString().Should().Be(resumableUri);
    }
}
