using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;
using CleanArchCqrs.Application.Features.Files.LargeUpload;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Xunit;

namespace CleanArchCqrs.Tests.Files.LargeUpload;

/// <summary>
/// Tests for large-file session opening (spec 5.8 Task 5).
/// </summary>
public sealed class LargeUploadBeginTests
{
    // ── Helpers ───────────────────────────────────────────────────────────────

    private static (StorageProvider provider, Tenant tenant, Department dept, User user, QuotaAllocation alloc)
        SeedLarge(CleanArchCqrs.Infrastructure.Persistence.AppDbContext ctx,
            StorageProviderType providerType, long capacity = 10_000_000_000L)
    {
        var provider = new StorageProvider
        {
            Id = Guid.NewGuid(),
            Name = providerType + "-" + Guid.NewGuid().ToString("N")[..4],
            Type = providerType,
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
            Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "IT", Code = "IT" + Guid.NewGuid().ToString("N")[..3],
            QuotaBytes = capacity, IsActive = true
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
            GrantedBytes = capacity, UsedBytes = 0
        };
        var userQuota = new UserStorageQuota { UserId = user.Id, QuotaBytes = capacity, UsedBytes = 0 };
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

    // ── OneDrive >250 GiB rejected ────────────────────────────────────────────

    [Fact]
    public async Task Begin_OneDrive_Over250GiB_Rejected()
    {
        using var ctx = TestDbContextFactory.Create();
        const long oneDriveMax = 268_435_456_000L; // 250 GiB
        long tooLarge = oneDriveMax + 1;

        // We seed with enough quota
        var (provider, tenant, dept, user, _) = SeedLarge(ctx, StorageProviderType.OneDrive, tooLarge + 1_000_000);
        await ctx.SaveChangesAsync();

        var harness = new LargeUploadTestHarness();
        harness.SetupCurrentUser(user, tenant, dept);
        harness.SetupStorage(resolvedSizeBytes: tooLarge);

        var svc = harness.BuildService(ctx);

        // tooLarge > 100 MiB so archiveKind=null; but it exceeds OneDrive limit → ArgumentException
        await Assert.ThrowsAsync<ArgumentException>(() =>
            svc.BeginAsync(new BeginMultipartUploadCommand("huge.bin", tooLarge, null, null,
                Guid.NewGuid().ToString("N"), DriveKind.Personal),
                CancellationToken.None));
    }

    // ── Fourth active large session rejected ──────────────────────────────────

    [Fact]
    public async Task Begin_FourthActiveLargeSession_Rejected()
    {
        using var ctx = TestDbContextFactory.Create();
        const long largeSize = 200_000_000L; // 200 MB

        var (provider, tenant, dept, user, alloc) = SeedLarge(ctx, StorageProviderType.GoogleDrive, 10_000_000_000L);
        await ctx.SaveChangesAsync();

        // Add 3 existing Pending large sessions
        for (var i = 0; i < 3; i++)
        {
            ctx.FileUploadSessions.Add(new FileUploadSession
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.Id,
                UserId = user.Id,
                QuotaUserId = user.Id,
                FileId = Guid.NewGuid(),
                DocumentVersion = 1,
                ProviderId = provider.Id,
                ObjectKey = $"objects/fake/{i}",
                MultipartUploadId = $"upload-id-{i}",
                FileName = $"large-{i}.bin",
                IsLargeFile = true,
                Status = FileUploadStatus.Pending,
                ReservedBytes = largeSize,
                IdempotencyKey = Guid.NewGuid().ToString("N"),
                RequestHash = Guid.NewGuid().ToString("N"),
                ExpiresAt = DateTimeOffset.UtcNow.AddHours(24),
                AbsoluteExpiresAt = DateTimeOffset.UtcNow.AddDays(7),
                LastActivityAt = DateTimeOffset.UtcNow,
                QuotaAllocationId = alloc.Id,
            });
        }
        await ctx.SaveChangesAsync();

        var harness = new LargeUploadTestHarness();
        harness.SetupCurrentUser(user, tenant, dept);
        harness.SetupStorage(resolvedSizeBytes: largeSize);

        var svc = harness.BuildService(ctx);

        var ex = await Assert.ThrowsAsync<TooManyActiveUploadsException>(() =>
            svc.BeginAsync(new BeginMultipartUploadCommand("another-large.bin", largeSize, null, null,
                Guid.NewGuid().ToString("N"), DriveKind.Personal),
                CancellationToken.None));

        ex.Message.Should().Be("Bạn đang có quá nhiều tệp lớn upload dở. Hãy hoàn tất hoặc huỷ bớt.");
    }

    // ── Large session returns correct DTO fields ──────────────────────────────

    [Theory]
    [InlineData(StorageProviderType.S3, 4)]
    [InlineData(StorageProviderType.GoogleDrive, 1)]
    [InlineData(StorageProviderType.OneDrive, 1)]
    public async Task Begin_Large_ReturnsPartSizeAndExpiries(StorageProviderType providerType, int expectedConcurrency)
    {
        using var ctx = TestDbContextFactory.Create();
        const long largeSize = 200_000_000L; // 200 MB > 100 MiB

        var (provider, tenant, dept, user, _) = SeedLarge(ctx, providerType, 10_000_000_000L);
        await ctx.SaveChangesAsync();

        var harness = new LargeUploadTestHarness();
        harness.SetupCurrentUser(user, tenant, dept);
        harness.SetupStorage(resolvedSizeBytes: largeSize);

        var before = DateTimeOffset.UtcNow;
        var svc = harness.BuildService(ctx);

        var dto = await svc.BeginAsync(new BeginMultipartUploadCommand("large.bin", largeSize, null, null,
            Guid.NewGuid().ToString("N"), DriveKind.Personal),
            CancellationToken.None);

        dto.IsLargeFile.Should().BeTrue();
        dto.MaxConcurrency.Should().Be(expectedConcurrency);

        // IdleExpiresAt ≈ now + 24h
        dto.IdleExpiresAt.Should().BeCloseTo(before.AddHours(24), TimeSpan.FromMinutes(2));

        // AbsoluteExpiresAt ≈ now + 7d
        dto.AbsoluteExpiresAt.Should().BeCloseTo(before.AddDays(7), TimeSpan.FromMinutes(2));

        dto.PartSizeBytes.Should().BeGreaterThan(0);
    }

    // ── Controller: small file without archiveKind → 400 (UPLOAD_ROUTE_MISMATCH) ──

    /// <summary>
    /// "Review Focus 1": a small file (≤ 100 MiB) with no archiveKind must be rejected.
    /// Here we test that the service throws UploadRouteMismatchException, which the
    /// controller maps to HTTP 400 { code: "UPLOAD_ROUTE_MISMATCH" }.
    /// </summary>
    [Fact]
    public async Task Controller_MissingArchiveKind_SmallFile_Returns400()
    {
        using var ctx = TestDbContextFactory.Create();
        const long smallSize = 1024L; // well under 100 MiB

        var (provider, tenant, dept, user, _) = SeedLarge(ctx, StorageProviderType.GoogleDrive, 1_000_000);
        await ctx.SaveChangesAsync();

        var harness = new LargeUploadTestHarness();
        harness.SetupCurrentUser(user, tenant, dept);
        harness.SetupStorage(resolvedSizeBytes: smallSize);

        var svc = harness.BuildService(ctx);

        // archiveKind=null for small file → UploadRouteMismatchException (controller returns 400)
        await Assert.ThrowsAsync<UploadRouteMismatchException>(() =>
            svc.BeginAsync(new BeginMultipartUploadCommand("small.bin", smallSize, null, null,
                Guid.NewGuid().ToString("N"), DriveKind.Personal, null, null),
                CancellationToken.None));
    }
}
