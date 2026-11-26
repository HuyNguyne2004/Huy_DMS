using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CloudDms.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace CloudDms.IntegrationTests.Quota;

[CollectionDefinition("QuotaRehome MySQL", DisableParallelization = true)]
public sealed class QuotaRehomeMySqlCollection : ICollectionFixture<MySqlFixture> { }

/// <summary>
/// Kiểm tra race condition khi hai task song song cùng TryRehomeAsync cho 1GB cuối cùng còn lại.
/// Kết quả: đúng một kết quả khác null; Dept OneDrive AllocatedToChildren == Granted.
/// </summary>
[Collection("QuotaRehome MySQL")]
public sealed class QuotaRehomeConcurrencyIntegrationTests(MySqlFixture mysql, ITestOutputHelper output)
{
    private const long GB = 1024L * 1024 * 1024;

    private sealed record Seeded(
        Guid TenantId,
        Guid GoogleProviderId,
        Guid OneDriveProviderId,
        Guid DeptId,
        Guid UserAId,
        Guid UserCId,
        Guid DeptOneDriveAllocId);

    private async Task<Seeded> SeedAsync()
    {
        await using var db = mysql.CreateDbContext();

        var tenantId       = Guid.NewGuid();
        var googleId       = Guid.NewGuid();
        var oneDriveId     = Guid.NewGuid();
        var deptId         = Guid.NewGuid();
        var userAId        = Guid.NewGuid();
        var userCId        = Guid.NewGuid();
        var suffix         = Guid.NewGuid().ToString("N")[..6];

        db.StorageProviders.AddRange(
            new StorageProvider
            {
                Id = googleId, Name = "Google-" + suffix,
                TotalCapacityBytes = 50 * GB, IsActive = true,
                ConfigEncrypted = string.Empty
            },
            new StorageProvider
            {
                Id = oneDriveId, Name = "OneDrive-" + suffix,
                TotalCapacityBytes = 50 * GB, IsActive = true,
                ConfigEncrypted = string.Empty
            });

        db.Tenants.Add(new Tenant(tenantId, "RehomeTenant-" + suffix, "RH" + suffix, 0));

        db.Departments.Add(new Department(deptId, tenantId, "Dept-" + suffix, "D" + suffix));

        // Tenant allocs
        var tGoogleId = Guid.NewGuid();
        var tGoogle = new QuotaAllocation
        {
            Id = tGoogleId, TenantId = tenantId,
            OwnerKind = QuotaOwnerKind.Tenant, OwnerId = tenantId,
            StorageProviderId = googleId,
            RootAllocationId = tGoogleId,
            GrantedBytes = 20 * GB, AllocatedToChildrenBytes = 20 * GB, Version = 0
        };

        var tOneDriveId = Guid.NewGuid();
        var tOneDrive = new QuotaAllocation
        {
            Id = tOneDriveId, TenantId = tenantId,
            OwnerKind = QuotaOwnerKind.Tenant, OwnerId = tenantId,
            StorageProviderId = oneDriveId,
            RootAllocationId = tOneDriveId,
            GrantedBytes = 10 * GB, AllocatedToChildrenBytes = 1 * GB, Version = 0
        };

        // Dept Google: đã cấp hết cho users
        var dGoogleId = Guid.NewGuid();
        var dGoogle = new QuotaAllocation
        {
            Id = dGoogleId, TenantId = tenantId,
            OwnerKind = QuotaOwnerKind.Department, OwnerId = deptId,
            StorageProviderId = googleId,
            ParentAllocationId = tGoogleId, RootAllocationId = tGoogleId,
            GrantedBytes = 20 * GB, AllocatedToChildrenBytes = 20 * GB, UsedBytes = 18 * GB, Version = 0
        };

        // Dept OneDrive: Granted 1GB, AllocatedToChildren 0 → chỉ còn đúng 1GB
        var dOneDriveId = Guid.NewGuid();
        var dOneDrive = new QuotaAllocation
        {
            Id = dOneDriveId, TenantId = tenantId,
            OwnerKind = QuotaOwnerKind.Department, OwnerId = deptId,
            StorageProviderId = oneDriveId,
            ParentAllocationId = tOneDriveId, RootAllocationId = tOneDriveId,
            GrantedBytes = 1 * GB, AllocatedToChildrenBytes = 0, UsedBytes = 0, Version = 0
        };

        // User A: Google leaf 10GB, Used 9GB → sourceFree = 1GB
        var uAId = Guid.NewGuid();
        db.Users.Add(new User(tenantId, deptId, $"userA-{suffix}@test.com", "A", "User", null) { Id = userAId });
        db.UserStorageQuotas.Add(new UserStorageQuota { Id = Guid.NewGuid(), UserId = userAId, QuotaBytes = 10 * GB });
        var uAGoogle = new QuotaAllocation
        {
            Id = uAId, TenantId = tenantId,
            OwnerKind = QuotaOwnerKind.User, OwnerId = userAId,
            StorageProviderId = googleId,
            ParentAllocationId = dGoogleId, RootAllocationId = tGoogleId,
            GrantedBytes = 10 * GB, AllocatedToChildrenBytes = 0, UsedBytes = 9 * GB, Version = 0
        };

        // User C: Google leaf 10GB, Used 9GB → sourceFree = 1GB
        var uCId = Guid.NewGuid();
        db.Users.Add(new User(tenantId, deptId, $"userC-{suffix}@test.com", "C", "User", null) { Id = userCId });
        db.UserStorageQuotas.Add(new UserStorageQuota { Id = Guid.NewGuid(), UserId = userCId, QuotaBytes = 10 * GB });
        var uCGoogle = new QuotaAllocation
        {
            Id = uCId, TenantId = tenantId,
            OwnerKind = QuotaOwnerKind.User, OwnerId = userCId,
            StorageProviderId = googleId,
            ParentAllocationId = dGoogleId, RootAllocationId = tGoogleId,
            GrantedBytes = 10 * GB, AllocatedToChildrenBytes = 0, UsedBytes = 9 * GB, Version = 0
        };

        db.QuotaAllocations.AddRange(tGoogle, tOneDrive, dGoogle, dOneDrive, uAGoogle, uCGoogle);
        await db.SaveChangesAsync();

        return new Seeded(tenantId, googleId, oneDriveId, deptId, userAId, userCId, dOneDriveId);
    }

    [Fact]
    public async Task TwoConcurrentRehomes_ForLastUnallocatedSpace_ExactlyOneSucceeds()
    {
        var s = await SeedAsync();

        var driveA = new DriveRef(DriveKind.Personal, s.UserAId, s.TenantId, s.DeptId);
        var driveC = new DriveRef(DriveKind.Personal, s.UserCId, s.TenantId, s.DeptId);

        // Hai task song song, mỗi task dùng context riêng với enableRetryOnFailure = false
        // (QuotaRehomeService tự mở transaction Serializable).
        async Task<QuotaAllocation?> RehomeAsync(DriveRef drive)
        {
            await using var db = mysql.CreateDbContext(enableRetryOnFailure: true);
            var svc = new QuotaRehomeService(db, new NoOpServiceProvider(), NullLogger<QuotaRehomeService>.Instance);
            try
            {
                return await svc.TryRehomeAsync(drive, 1 * GB, CancellationToken.None);
            }
            catch (Exception ex)
            {
                output.WriteLine($"Rehome for {drive.OwnerId.ToString("N")[..8]} failed: {ex.GetType().Name}: {ex.Message[..Math.Min(80, ex.Message.Length)]}");
                return null;
            }
        }

        var results = await Task.WhenAll(
            Task.Run(() => RehomeAsync(driveA)),
            Task.Run(() => RehomeAsync(driveC)));

        output.WriteLine($"A: {(results[0] is null ? "null" : "OK")}, C: {(results[1] is null ? "null" : "OK")}");

        // Đúng 1 thành công
        Assert.Equal(1, results.Count(r => r is not null));

        // Kiểm tra DB: dOneDrive.AllocatedToChildren == 1GB (== Granted)
        await using var verifyDb = mysql.CreateDbContext();
        var dOneDrive = await verifyDb.QuotaAllocations.FindAsync(s.DeptOneDriveAllocId);
        Assert.NotNull(dOneDrive);
        Assert.Equal(1 * GB, dOneDrive!.AllocatedToChildrenBytes);
        output.WriteLine($"DeptOneDrive.AllocatedToChildren = {dOneDrive.AllocatedToChildrenBytes / (double)GB:F1} GB");
    }

    private sealed class NoOpServiceProvider : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }
}
