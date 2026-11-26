using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CloudDms.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Xunit;
using Xunit.Abstractions;

namespace CloudDms.IntegrationTests.Quota;

[CollectionDefinition("Allocation reserve MySQL", DisableParallelization = true)]
public sealed class AllocationReserveMySqlCollection : ICollectionFixture<MySqlFixture> { }

/// <summary>
/// Integration tests for quota allocation reserve/release semantics (Task 7).
/// These tests require a real MySQL instance (launched by MySqlFixture).
/// </summary>
[Collection("Allocation reserve MySQL")]
public sealed class AllocationReserveIntegrationTests(MySqlFixture mysql, ITestOutputHelper output)
{
    private const long MB = 1024L * 1024;
    private const long GB = 1024L * 1024 * 1024;

    private async Task<(Guid tenantId, Guid providerId, Guid allocationId)> SeedSingleAllocationAsync(
        long grantedBytes)
    {
        await using var db = mysql.CreateDbContext();

        var tenantId = Guid.NewGuid();
        var providerId = Guid.NewGuid();

        db.StorageProviders.Add(new StorageProvider
        {
            Id = providerId,
            Name = "Reserve-" + Guid.NewGuid().ToString("N")[..6],
            TotalCapacityBytes = 10 * GB,
            IsActive = true,
            ConfigEncrypted = string.Empty
        });
        db.Tenants.Add(new Tenant(tenantId, "ReserveTenant", "RT" + Guid.NewGuid().ToString("N")[..6], 0)
        {
            StorageQuotaBytes = grantedBytes
        });

        var allocationId = Guid.NewGuid();
        db.QuotaAllocations.Add(new QuotaAllocation
        {
            Id = allocationId,
            TenantId = tenantId,
            OwnerKind = QuotaOwnerKind.Tenant,
            OwnerId = tenantId,
            StorageProviderId = providerId,
            RootAllocationId = allocationId,
            GrantedBytes = grantedBytes,
            UsedBytes = 0
        });

        await db.SaveChangesAsync();
        return (tenantId, providerId, allocationId);
    }

    /// <summary>
    /// Two concurrent tasks each try to reserve a file that exactly fills the remaining space.
    /// Exactly one must succeed; the other must throw UploadQuotaExceededException.
    /// </summary>
    [Fact]
    public async Task ConcurrentReserves_OnPartWithRoomForOne_ExactlyOneSucceeds()
    {
        // Arrange: grant exactly 500 MB
        var (tenantId, providerId, allocationId) = await SeedSingleAllocationAsync(500 * MB);
        output.WriteLine($"Allocation {allocationId}: 500 MB granted");

        int successCount = 0;
        int failCount = 0;
        var barrier = new SemaphoreSlim(0, 2);
        var ready = new SemaphoreSlim(0, 2);

        async Task ReserveTask()
        {
            await using var db = mysql.CreateDbContext();
            var quota = new UploadQuota(db);

            ready.Release(); // signal ready
            await barrier.WaitAsync(); // wait for both to be ready

            try
            {
                await quota.ReserveAllocationAsync(allocationId, 500 * MB, CancellationToken.None);
                Interlocked.Increment(ref successCount);
            }
            catch (UploadQuotaExceededException)
            {
                Interlocked.Increment(ref failCount);
            }
        }

        var t1 = Task.Run(ReserveTask);
        var t2 = Task.Run(ReserveTask);

        // Wait for both tasks to be ready, then release them simultaneously
        await ready.WaitAsync();
        await ready.WaitAsync();
        barrier.Release(2);

        await Task.WhenAll(t1, t2);

        output.WriteLine($"Success: {successCount}, Fail: {failCount}");
        Assert.Equal(1, successCount);
        Assert.Equal(1, failCount);

        // Verify allocation UsedBytes reflects exactly one reservation
        await using var verifyDb = mysql.CreateDbContext();
        var alloc = await verifyDb.QuotaAllocations.IgnoreQueryFilters()
            .SingleAsync(a => a.Id == allocationId);
        Assert.Equal(500 * MB, alloc.UsedBytes);
    }

    /// <summary>
    /// When a parent (ancestor) allocation is already full, a child reservation must fail
    /// even if the child itself has unused bytes.
    /// </summary>
    [Fact]
    public async Task Reserve_FailsWhenAncestorPartFull()
    {
        // Arrange: create tenant alloc (root) with 1 GB, then a child alloc with 2 GB granted.
        // Root is already at 1 GB used — full. Child has room. Reservation must fail at ancestor.
        await using var seedDb = mysql.CreateDbContext();

        var tenantId = Guid.NewGuid();
        var providerId = Guid.NewGuid();

        seedDb.StorageProviders.Add(new StorageProvider
        {
            Id = providerId,
            Name = "AncFull-" + Guid.NewGuid().ToString("N")[..6],
            TotalCapacityBytes = 10 * GB,
            IsActive = true,
            ConfigEncrypted = string.Empty
        });
        seedDb.Tenants.Add(new Tenant(tenantId, "AncTenant", "AT" + Guid.NewGuid().ToString("N")[..6], 0)
        {
            StorageQuotaBytes = 2 * GB
        });

        var rootId = Guid.NewGuid();
        var root = new QuotaAllocation
        {
            Id = rootId,
            TenantId = tenantId,
            OwnerKind = QuotaOwnerKind.Tenant,
            OwnerId = tenantId,
            StorageProviderId = providerId,
            RootAllocationId = rootId,
            GrantedBytes = 1 * GB,
            UsedBytes = 1 * GB // FULL
        };

        var childId = Guid.NewGuid();
        var child = new QuotaAllocation
        {
            Id = childId,
            TenantId = tenantId,
            OwnerKind = QuotaOwnerKind.User,
            OwnerId = Guid.NewGuid(),
            StorageProviderId = providerId,
            RootAllocationId = rootId,
            ParentAllocationId = rootId,
            GrantedBytes = 2 * GB,
            UsedBytes = 0 // has room
        };

        seedDb.QuotaAllocations.AddRange(root, child);
        await seedDb.SaveChangesAsync();

        output.WriteLine($"Root {rootId}: granted={1 * GB} used={1 * GB}; Child {childId}: granted={2 * GB} used=0");

        // Act: try to reserve 100 MB from child — should fail because root is full
        await using var db = mysql.CreateDbContext();
        var quota = new UploadQuota(db);

        await Assert.ThrowsAsync<UploadQuotaExceededException>(async () =>
            await quota.ReserveAllocationAsync(childId, 100 * MB, CancellationToken.None));

        // Verify child UsedBytes remains 0 (no partial commit)
        await using var verifyDb = mysql.CreateDbContext();
        var childAfter = await verifyDb.QuotaAllocations.IgnoreQueryFilters()
            .SingleAsync(a => a.Id == childId);
        Assert.Equal(0L, childAfter.UsedBytes);
    }
}
