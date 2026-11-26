using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Files.LargeUpload;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Security;
using CleanArchCqrs.Tests.Common;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Files.LargeUpload;

/// <summary>
/// Unit tests for UploadSessionLifecycle.ComputeExpiresAt, HeartbeatAsync, and PresignAsync activity.
/// </summary>
public sealed class UploadSessionLifecycleTests
{
    private static LargeUploadOptions DefaultOptions() => new()
    {
        Upload = new LargeUploadOptions.UploadSettings
        {
            SessionIdleTimeout = TimeSpan.FromHours(24),
            SessionMaxLifetime = TimeSpan.FromDays(7),
            MaxStorageBytes = 268_435_456_000L,
            MaxStagingBytesPerProvider = 1_099_511_627_776L
        }
    };

    // ─────────────────────────────────────────────────────────────────────────
    // ComputeExpiresAt: min(idle, absolute, provider)
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Expiry_IsMinOfIdleAbsoluteProvider_IdleIsSmallest()
    {
        var now = DateTimeOffset.UtcNow;
        var opts = DefaultOptions();
        var session = new FileUploadSession
        {
            LastActivityAt = now.AddHours(-23), // idle expires in 1h
            AbsoluteExpiresAt = now.AddDays(5),
            ProviderSessionExpiresAt = now.AddDays(3)
        };

        var result = UploadSessionLifecycle.ComputeExpiresAt(session, opts);

        // Idle = lastActivity + 24h = now - 23h + 24h = now + 1h (smallest)
        var expected = session.LastActivityAt + opts.Upload.SessionIdleTimeout;
        Assert.Equal(expected, result);
    }

    [Fact]
    public void Expiry_IsMinOfIdleAbsoluteProvider_AbsoluteIsSmallest()
    {
        var now = DateTimeOffset.UtcNow;
        var opts = DefaultOptions();
        var session = new FileUploadSession
        {
            LastActivityAt = now, // idle expires in 24h
            AbsoluteExpiresAt = now.AddHours(2), // smallest
            ProviderSessionExpiresAt = now.AddHours(12)
        };

        var result = UploadSessionLifecycle.ComputeExpiresAt(session, opts);

        Assert.Equal(session.AbsoluteExpiresAt, result);
    }

    [Fact]
    public void Expiry_IsMinOfIdleAbsoluteProvider_ProviderIsSmallest()
    {
        var now = DateTimeOffset.UtcNow;
        var opts = DefaultOptions();
        var session = new FileUploadSession
        {
            LastActivityAt = now, // idle = now + 24h
            AbsoluteExpiresAt = now.AddDays(7),
            ProviderSessionExpiresAt = now.AddHours(6) // smallest
        };

        var result = UploadSessionLifecycle.ComputeExpiresAt(session, opts);

        Assert.Equal(session.ProviderSessionExpiresAt!.Value, result);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // HeartbeatAsync: extends idle window but never past absolute
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Heartbeat_ExtendsIdleButNeverPastAbsolute()
    {
        using var ctx = TestDbContextFactory.Create();
        var now = DateTimeOffset.UtcNow;

        // Session last active 20h ago — would expire in 4h under idle,
        // but absolute expires in 2h. Expected heartbeat result = absolute (2h from now).
        var (provider, tenant, dept, user, alloc) = LargeUploadTestHarness.Seed(ctx,
            allocGranted: 10_000_000_000L, providerType: StorageProviderType.GoogleDrive);
        await ctx.SaveChangesAsync();

        var sessionId = Guid.NewGuid();
        ctx.FileUploadSessions.Add(new FileUploadSession
        {
            Id = sessionId,
            TenantId = tenant.Id,
            UserId = user.Id,
            QuotaUserId = user.Id,
            DepartmentId = dept.Id,
            FileId = Guid.NewGuid(),
            DocumentVersion = 1,
            ProviderId = provider.Id,
            ObjectKey = "objects/fake/heartbeat",
            MultipartUploadId = "upload-id-hb",
            FileName = "big.bin",
            IsLargeFile = true,
            Status = FileUploadStatus.Pending,
            ReservedBytes = 200_000_000,
            IdempotencyKey = Guid.NewGuid().ToString("N"),
            RequestHash = Guid.NewGuid().ToString("N"),
            LastActivityAt = now.AddHours(-20),
            AbsoluteExpiresAt = now.AddHours(2),
            ExpiresAt = now.AddHours(4), // old idle-based expiry
            QuotaAllocationId = alloc.Id
        });
        await ctx.SaveChangesAsync();

        var opts = DefaultOptions();
        var harness = new LargeUploadTestHarness();
        harness.SetupCurrentUser(user, tenant, dept);
        harness.SetupStorage();
        var svc = harness.BuildService(ctx);

        // Inject options via reflection workaround: rebuild service with options
        var optionsMock = new Mock<IOptions<LargeUploadOptions>>();
        optionsMock.Setup(o => o.Value).Returns(opts);
        var svcWithOpts = new MultipartUploadService(ctx,
            BuildUploadAuth(ctx, harness),
            new UploadQuota(ctx),
            harness.StorageFactoryMock.Object,
            BuildCoordinatorMock(ctx).Object,
            harness.Configuration,
            BuildDriveAccess(ctx, harness),
            new QuotaPlacementService(ctx),
            new ExternalFolderService(ctx),
            largeUploadOptions: optionsMock.Object);

        var result = await svcWithOpts.HeartbeatAsync(sessionId, 0, CancellationToken.None);

        // After heartbeat (activity = now), idle = now + 24h, but absolute = now + 2h → min = now + 2h
        Assert.True(result.ExpiresAt <= now.AddHours(2).AddSeconds(1),
            "ExpiresAt must not exceed AbsoluteExpiresAt");
        Assert.True(result.ExpiresAt > now.AddHours(1),
            "ExpiresAt should be close to AbsoluteExpiresAt (2h from now)");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Heartbeat on already-expired session → throws UploadSessionExpiredException
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Heartbeat_OnExpiredSession_Throws410()
    {
        using var ctx = TestDbContextFactory.Create();
        var now = DateTimeOffset.UtcNow;

        var (provider, tenant, dept, user, alloc) = LargeUploadTestHarness.Seed(ctx,
            allocGranted: 10_000_000_000L, providerType: StorageProviderType.GoogleDrive);
        await ctx.SaveChangesAsync();

        var sessionId = Guid.NewGuid();
        ctx.FileUploadSessions.Add(new FileUploadSession
        {
            Id = sessionId,
            TenantId = tenant.Id,
            UserId = user.Id,
            QuotaUserId = user.Id,
            DepartmentId = dept.Id,
            FileId = Guid.NewGuid(),
            DocumentVersion = 1,
            ProviderId = provider.Id,
            ObjectKey = "objects/fake/expired",
            MultipartUploadId = "upload-id-exp",
            FileName = "expired.bin",
            IsLargeFile = true,
            Status = FileUploadStatus.Pending,
            ReservedBytes = 200_000_000,
            IdempotencyKey = Guid.NewGuid().ToString("N"),
            RequestHash = Guid.NewGuid().ToString("N"),
            // Both idle and absolute are in the past
            LastActivityAt = now.AddDays(-8),
            AbsoluteExpiresAt = now.AddDays(-1),
            ExpiresAt = now.AddDays(-1),
            QuotaAllocationId = alloc.Id
        });
        await ctx.SaveChangesAsync();

        var opts = DefaultOptions();
        var harness = new LargeUploadTestHarness();
        harness.SetupCurrentUser(user, tenant, dept);
        harness.SetupStorage();

        var optionsMock = new Mock<IOptions<LargeUploadOptions>>();
        optionsMock.Setup(o => o.Value).Returns(opts);
        var svcWithOpts = new MultipartUploadService(ctx,
            BuildUploadAuth(ctx, harness),
            new UploadQuota(ctx),
            harness.StorageFactoryMock.Object,
            BuildCoordinatorMock(ctx).Object,
            harness.Configuration,
            BuildDriveAccess(ctx, harness),
            new QuotaPlacementService(ctx),
            new ExternalFolderService(ctx),
            largeUploadOptions: optionsMock.Object);

        await Assert.ThrowsAsync<UploadSessionExpiredException>(
            () => svcWithOpts.HeartbeatAsync(sessionId, 0, CancellationToken.None));
    }

    // ─────────────────────────────────────────────────────────────────────────
    // PresignAsync counts as activity
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Presign_CountsAsActivity()
    {
        using var ctx = TestDbContextFactory.Create();
        var now = DateTimeOffset.UtcNow;

        var (provider, tenant, dept, user, alloc) = LargeUploadTestHarness.Seed(ctx,
            allocGranted: 10_000_000_000L, providerType: StorageProviderType.S3);
        await ctx.SaveChangesAsync();

        var sessionId = Guid.NewGuid();
        var oldLastActivity = now.AddHours(-20);
        ctx.FileUploadSessions.Add(new FileUploadSession
        {
            Id = sessionId,
            TenantId = tenant.Id,
            UserId = user.Id,
            QuotaUserId = user.Id,
            DepartmentId = dept.Id,
            FileId = Guid.NewGuid(),
            DocumentVersion = 1,
            ProviderId = provider.Id,
            ObjectKey = "objects/fake/presign",
            MultipartUploadId = "upload-id-ps",
            FileName = "file.bin",
            IsLargeFile = true,
            Status = FileUploadStatus.Pending,
            ReservedBytes = 200_000_000,
            PartSizeBytes = 8 * 1024 * 1024,
            TotalParts = 25,
            IdempotencyKey = Guid.NewGuid().ToString("N"),
            RequestHash = Guid.NewGuid().ToString("N"),
            LastActivityAt = oldLastActivity,
            AbsoluteExpiresAt = now.AddDays(7),
            ExpiresAt = oldLastActivity.AddHours(24), // old expiry
            QuotaAllocationId = alloc.Id
        });
        await ctx.SaveChangesAsync();

        var opts = DefaultOptions();
        var harness = new LargeUploadTestHarness();
        harness.SetupCurrentUser(user, tenant, dept);
        harness.SetupStorage();

        // Set up S3 presign URL mock
        harness.StorageFactoryMock.Setup(f => f.CreateService(It.IsAny<StorageProvider>()))
            .Returns(() =>
            {
                var m = new Mock<IStorageService>();
                m.As<IMultipartObjectStorage>()
                    .Setup(s => s.PresignPartAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(),
                        It.IsAny<TimeSpan>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new Uri("https://s3.example.test/presigned"));
                return m.Object;
            });

        var optionsMock = new Mock<IOptions<LargeUploadOptions>>();
        optionsMock.Setup(o => o.Value).Returns(opts);
        var svcWithOpts = new MultipartUploadService(ctx,
            BuildUploadAuth(ctx, harness),
            new UploadQuota(ctx),
            harness.StorageFactoryMock.Object,
            BuildCoordinatorMock(ctx).Object,
            harness.Configuration,
            BuildDriveAccess(ctx, harness),
            new QuotaPlacementService(ctx),
            new ExternalFolderService(ctx),
            largeUploadOptions: optionsMock.Object);

        await svcWithOpts.PresignAsync(new PresignMultipartPartCommand(sessionId, 1), CancellationToken.None);

        // After presign, LastActivityAt should be updated (much more recent than oldLastActivity)
        var updated = await ctx.FileUploadSessions.FindAsync(sessionId);
        Assert.True(updated!.LastActivityAt > oldLastActivity.AddHours(19),
            "LastActivityAt should have been refreshed by PresignAsync");
        // New ExpiresAt should be significantly greater than old one
        Assert.True(updated.ExpiresAt > oldLastActivity.AddHours(24),
            "ExpiresAt should be extended after presign activity");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Helpers shared across tests
    // ─────────────────────────────────────────────────────────────────────────

    private static UploadAuthorization BuildUploadAuth(AppDbContext ctx, LargeUploadTestHarness harness)
    {
        var security = new FileReadFixture(ctx, harness.CurrentUserMock);
        var driveAccess = new DriveAccessService(
            harness.CurrentUserMock.Object, ctx,
            new Mock<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>().Object);
        return new UploadAuthorization(
            ctx, security.Resolver, security.Snapshots,
            new FileAclQuery(ctx), security.Access,
            new AccessPolicyEvaluator(), driveAccess);
    }

    private static DriveAccessService BuildDriveAccess(AppDbContext ctx, LargeUploadTestHarness harness)
    {
        return new DriveAccessService(harness.CurrentUserMock.Object, ctx,
            new Mock<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>().Object);
    }

    private static Mock<IAuthorizationMutationCoordinator> BuildCoordinatorMock(AppDbContext ctx)
    {
        var m = new Mock<IAuthorizationMutationCoordinator>();
        m.Setup(c => c.ExecuteAsync(It.IsAny<MutationRequest>(), It.IsAny<Guid>(),
                It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns<MutationRequest, Guid, Func<CancellationToken, Task>, CancellationToken>(
                async (req, uid, work, ct) =>
                {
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
        return m;
    }
}
