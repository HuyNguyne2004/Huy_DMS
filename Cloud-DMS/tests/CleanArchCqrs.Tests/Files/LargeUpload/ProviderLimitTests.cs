using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Files.LargeUpload;

public class ProviderLimitTests
{
    private static (AppDbContext ctx, LargeUploadTestHarness harness,
        Mock<IProviderLimitDetector> limitDetectorMock, IMemoryCache cache)
        BuildHarness()
    {
        var ctx = TestDbContextFactory.Create();
        var harness = new LargeUploadTestHarness();
        var limitDetectorMock = new Mock<IProviderLimitDetector>();
        var cache = new MemoryCache(new MemoryCacheOptions());
        return (ctx, harness, limitDetectorMock, cache);
    }

    private static MultipartUploadService BuildServiceWithLimitDetector(
        AppDbContext context,
        LargeUploadTestHarness harness,
        Mock<IProviderLimitDetector> limitDetectorMock,
        IMemoryCache cache)
    {
        // Uses reflection to construct the service via its primary constructor that now has
        // optional IProviderLimitDetector and IMemoryCache parameters.
        var driveAccess = new CleanArchCqrs.Application.Features.Drive.Services.DriveAccessService(
            harness.CurrentUserMock.Object, context,
            new Mock<CleanArchCqrs.Application.Features.Departments.Services.IDepartmentAuthority>().Object);
        var security = new FileReadFixture(context, harness.CurrentUserMock);
        var uploadAuth = new CleanArchCqrs.Application.Features.Files.Commands.UploadFile.UploadAuthorization(
            context, security.Resolver, security.Snapshots,
            new CleanArchCqrs.Infrastructure.Security.FileAclQuery(context),
            security.Access,
            new CleanArchCqrs.Application.Common.Authorization.AccessPolicyEvaluator(), driveAccess);
        var quota = new CleanArchCqrs.Application.Features.Files.Commands.UploadFile.UploadQuota(context);

        var coordinatorMock = new Mock<IAuthorizationMutationCoordinator>();

        return new MultipartUploadService(
            context, uploadAuth, quota, harness.StorageFactoryMock.Object,
            coordinatorMock.Object, harness.Configuration, driveAccess,
            new CleanArchCqrs.Application.Features.Quota.Allocation.QuotaPlacementService(context),
            new CleanArchCqrs.Application.Features.Drive.Services.ExternalFolderService(context),
            lockGuard: null,
            largeUploadOptions: null,
            providerLimitDetector: limitDetectorMock.Object,
            memoryCache: cache);
    }

    private const long UploadSize = 200_000_000L; // 200 MB > LargeFileThresholdBytes (100 MB)

    // Helper: seed with enough capacity at all quota levels for the test upload
    private static (StorageProvider provider, Tenant tenant, Department dept, User user, QuotaAllocation alloc)
        SeedWithCapacity(AppDbContext ctx,
            StorageProviderType providerType = StorageProviderType.GoogleDrive)
    {
        const long large = 2_000_000_000L; // 2 GB

        var (provider, tenant, dept, user, alloc) = LargeUploadTestHarness.Seed(ctx,
            allocGranted: large, providerType: providerType);

        // Provider physical capacity
        provider.TotalCapacityBytes = large;

        // Department and tenant quota must also accommodate the upload
        dept.QuotaBytes = large;
        tenant.StorageQuotaBytes = large;

        ctx.SaveChanges();
        return (provider, tenant, dept, user, alloc);
    }

    [Fact]
    public async Task GoogleRateLimit_MapsTo503WithRetryAfter()
    {
        // Arrange
        var (ctx, harness, limitDetectorMock, cache) = BuildHarness();
        var (provider, tenant, dept, user, _) = SeedWithCapacity(ctx,
            providerType: StorageProviderType.GoogleDrive);
        harness.SetupCurrentUser(user, tenant, dept);

        var storageException = new System.Net.Http.HttpRequestException(
            "Rate limit exceeded", null, System.Net.HttpStatusCode.TooManyRequests);
        var storageMock = new Mock<IStorageService>();
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.BeginAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string?>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(storageException);
        harness.StorageFactoryMock.Setup(f => f.CreateService(It.IsAny<StorageProvider>()))
            .Returns(storageMock.Object);

        var retryAfter = TimeSpan.FromSeconds(30);
        limitDetectorMock.Setup(d => d.TryDetect(storageException))
            .Returns((true, (TimeSpan?)retryAfter));

        var service = BuildServiceWithLimitDetector(ctx, harness, limitDetectorMock, cache);

        // Act
        var act = async () => await service.BeginAsync(
            new BeginMultipartUploadCommand(
                "big-file.bin", UploadSize, null, null,
                Guid.NewGuid().ToString("N"), DriveKind.Personal),
            CancellationToken.None);

        // Assert
        var ex = await act.Should().ThrowAsync<ProviderUploadLimitedException>();
        ex.Which.RetryAfter.Should().Be(retryAfter);
    }

    [Fact]
    public async Task ProviderLimitAudit_IsThrottledPerHour()
    {
        // Arrange
        var (ctx, harness, limitDetectorMock, cache) = BuildHarness();
        var (provider, tenant, dept, user, _) = SeedWithCapacity(ctx,
            providerType: StorageProviderType.GoogleDrive);
        harness.SetupCurrentUser(user, tenant, dept);

        var storageException = new System.Net.Http.HttpRequestException(
            "Rate limit", null, System.Net.HttpStatusCode.TooManyRequests);
        var storageMock = new Mock<IStorageService>();
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.BeginAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string?>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(storageException);
        harness.StorageFactoryMock.Setup(f => f.CreateService(It.IsAny<StorageProvider>()))
            .Returns(storageMock.Object);

        limitDetectorMock.Setup(d => d.TryDetect(storageException))
            .Returns((true, (TimeSpan?)null));

        var service = BuildServiceWithLimitDetector(ctx, harness, limitDetectorMock, cache);

        // Act: call BeginAsync twice — both fail with provider limit
        for (int i = 0; i < 2; i++)
        {
            try
            {
                await service.BeginAsync(
                    new BeginMultipartUploadCommand(
                        $"big-file-{i}.bin", UploadSize, null, null,
                        Guid.NewGuid().ToString("N"), DriveKind.Personal),
                    CancellationToken.None);
            }
            catch (ProviderUploadLimitedException) { }
        }

        // Assert: only ONE audit log written (throttle prevents second)
        var auditCount = await ctx.AuditLogs
            .CountAsync(a => a.TenantId == tenant.Id && a.Action == "StorageProviderUploadLimited");
        auditCount.Should().Be(1);
    }

    [Fact]
    public async Task NonLimitException_IsNotMappedToProviderLimited()
    {
        // Arrange
        var (ctx, harness, limitDetectorMock, cache) = BuildHarness();
        var (provider, tenant, dept, user, _) = SeedWithCapacity(ctx,
            providerType: StorageProviderType.GoogleDrive);
        harness.SetupCurrentUser(user, tenant, dept);

        var storageException = new InvalidOperationException("Some unrelated error");
        var storageMock = new Mock<IStorageService>();
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.BeginAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string?>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(storageException);
        harness.StorageFactoryMock.Setup(f => f.CreateService(It.IsAny<StorageProvider>()))
            .Returns(storageMock.Object);

        // LimitDetector: returns false
        limitDetectorMock.Setup(d => d.TryDetect(It.IsAny<Exception>()))
            .Returns((false, (TimeSpan?)null));

        var service = BuildServiceWithLimitDetector(ctx, harness, limitDetectorMock, cache);

        // Act
        var act = async () => await service.BeginAsync(
            new BeginMultipartUploadCommand(
                "big-file.bin", UploadSize, null, null,
                Guid.NewGuid().ToString("N"), DriveKind.Personal),
            CancellationToken.None);

        // Assert: original exception propagates
        await act.Should().ThrowAsync<InvalidOperationException>();
    }
}
