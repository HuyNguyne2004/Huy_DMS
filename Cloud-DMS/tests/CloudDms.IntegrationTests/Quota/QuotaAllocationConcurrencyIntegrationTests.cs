using System.Data;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using CloudDms.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Xunit.Abstractions;

namespace CloudDms.IntegrationTests.Quota;

[CollectionDefinition("Quota allocation MySQL", DisableParallelization = true)]
public sealed class QuotaAllocationMySqlCollection : ICollectionFixture<MySqlFixture> { }

/// <summary>
/// Kiểm tra race condition khi hai task song song cùng cấp quota cho hai phòng ban khác nhau
/// từ một phần Tenant 10 GB (mỗi task muốn cấp 6 GB — tổng vượt mức).
/// Chạy mỗi task trong Serializable transaction (do TEST mở, không phải service).
/// Kết quả: đúng 1 task thành công; AllocatedToChildrenBytes ≤ 10 GB.
/// </summary>
[Collection("Quota allocation MySQL")]
public sealed class QuotaAllocationConcurrencyIntegrationTests(MySqlFixture mysql, ITestOutputHelper output)
{
    private const long GB = 1024L * 1024 * 1024;

    private sealed record Seeded(
        Guid TenantId,
        Guid ProviderId,
        Guid TenantAllocId,
        Guid Dept1Id,
        Guid Dept2Id);

    private async Task<Seeded> SeedAsync()
    {
        await using var db = mysql.CreateDbContext();

        var tenantId  = Guid.NewGuid();
        var providerId = Guid.NewGuid();
        var dept1Id   = Guid.NewGuid();
        var dept2Id   = Guid.NewGuid();

        db.StorageProviders.Add(new StorageProvider
        {
            Id = providerId, Name = "G-" + Guid.NewGuid().ToString("N")[..6],
            TotalCapacityBytes = 20 * GB, IsActive = true,
            ConfigEncrypted = string.Empty
        });
        db.Tenants.Add(new Tenant(tenantId, "Race", "R" + Guid.NewGuid().ToString("N")[..8], 0));
        db.Departments.AddRange(
            new Department(dept1Id, tenantId, "D1", "D1" + Guid.NewGuid().ToString("N")[..4]),
            new Department(dept2Id, tenantId, "D2", "D2" + Guid.NewGuid().ToString("N")[..4]));

        // Tenant đã được cấp 10 GB trên provider
        var allocId = Guid.NewGuid();
        var tenantAlloc = new QuotaAllocation
        {
            Id = allocId,
            TenantId = tenantId,
            OwnerKind = QuotaOwnerKind.Tenant,
            OwnerId = tenantId,
            StorageProviderId = providerId,
            ParentAllocationId = null,
            RootAllocationId = allocId,
            GrantedBytes = 10 * GB,
            AllocatedToChildrenBytes = 0,
            UsedBytes = 0,
            Version = 0
        };
        db.QuotaAllocations.Add(tenantAlloc);
        await db.SaveChangesAsync();

        return new Seeded(tenantId, providerId, allocId, dept1Id, dept2Id);
    }

    /// <summary>
    /// Chạy một task: mở Serializable transaction, cấp quota cho dept, commit.
    /// Trả về true nếu thành công, false nếu thất bại (deadlock/serialization failure).
    /// </summary>
    private async Task<bool> TryGrantDeptAsync(Seeded s, Guid deptId)
    {
        await using var db = mysql.CreateDbContext(enableRetryOnFailure: true);
        try
        {
            var strategy = db.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
                var svc = new QuotaAllocationService(db);
                await svc.GrantAsync(QuotaOwnerKind.Department, deptId, 6 * GB, null, CancellationToken.None);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
            });
            return true;
        }
        catch (Exception ex)
        {
            output.WriteLine($"Task for dept {deptId.ToString("N")[..8]} failed: {ex.GetType().Name}: {ex.Message[..Math.Min(120, ex.Message.Length)]}");
            return false;
        }
    }

    [Fact]
    public async Task ConcurrentDepartmentGrants_NeverOverAllocateTenantPart()
    {
        var s = await SeedAsync();

        // Hai task song song, mỗi task muốn cấp 6 GB cho 2 phòng ban khác nhau.
        var results = await Task.WhenAll(
            Task.Run(() => TryGrantDeptAsync(s, s.Dept1Id)),
            Task.Run(() => TryGrantDeptAsync(s, s.Dept2Id)));

        output.WriteLine($"Task1 (Dept1): {results[0]}, Task2 (Dept2): {results[1]}");

        // Đúng 1 thành công
        Assert.Equal(1, results.Count(r => r));

        // Kiểm tra DB: AllocatedToChildrenBytes ≤ 10 GB
        await using var verifyDb = mysql.CreateDbContext();
        var tenantAlloc = await verifyDb.QuotaAllocations.FindAsync(s.TenantAllocId);
        Assert.NotNull(tenantAlloc);
        Assert.True(tenantAlloc!.AllocatedToChildrenBytes <= 10 * GB,
            $"AllocatedToChildrenBytes = {tenantAlloc.AllocatedToChildrenBytes / (double)GB:F1} GB — vượt mức 10 GB");
        output.WriteLine($"AllocatedToChildrenBytes = {tenantAlloc.AllocatedToChildrenBytes / (double)GB:F1} GB");
    }
}
