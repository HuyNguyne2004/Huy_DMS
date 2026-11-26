using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Quota;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Xunit;

namespace CleanArchCqrs.Tests.Quota.Allocation;

/// <summary>
/// Unit tests cho <see cref="ProviderCapacity"/> và các hành vi liên quan.
/// </summary>
public sealed class ProviderCapacityTests
{
    private const long GB = 1024L * 1024 * 1024;

    // ── ProviderCapacity static tests ────────────────────────────────────────

    [Fact]
    public void AvailableForGrant_500Total_10External_Is490_ThenZeroAfterGranting490()
    {
        var p = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "P", TotalCapacityBytes = 500 * GB,
            ExternalUsedBytes = 10 * GB, UsedCapacityBytes = 0, ConfigEncrypted = string.Empty
        };

        var available = ProviderCapacity.AvailableForGrant(p, 0);
        available.Should().Be(490 * GB);

        // Sau khi cấp 490 GB cho tenant, không còn gì để cấp nữa.
        var availableAfterGrant = ProviderCapacity.AvailableForGrant(p, 490 * GB);
        availableAfterGrant.Should().Be(0);
    }

    [Fact]
    public void AvailableForGrant_DoesNotCountSystemUsage()
    {
        // System 100 đã nằm trong phần đã cấp: AvailableForGrant không trừ UsedCapacityBytes.
        var p = new StorageProvider
        {
            Id = Guid.NewGuid(), Name = "P", TotalCapacityBytes = 500 * GB,
            ExternalUsedBytes = 50 * GB, UsedCapacityBytes = 100 * GB, ConfigEncrypted = string.Empty
        };

        // grantedToTenants = 200 GB → available = 500 − 50 − 200 = 250 GB.
        // UsedCapacityBytes (100 GB) không được trừ thêm.
        var available = ProviderCapacity.AvailableForGrant(p, 200 * GB);
        available.Should().Be(250 * GB);
    }

    [Fact]
    public void ExternalUsedFrom_NeverNegative()
    {
        // reportedUsed < systemUsed (trường hợp dữ liệu không nhất quán) → kết quả 0.
        var result = ProviderCapacity.ExternalUsedFrom(50 * GB, 100 * GB);
        result.Should().Be(0);

        // Trường hợp bình thường.
        var result2 = ProviderCapacity.ExternalUsedFrom(300 * GB, 80 * GB);
        result2.Should().Be(220 * GB);
    }

    // ── QuotaAllocationService.GrantAsync tests ──────────────────────────────

    [Fact]
    public async Task GrantTenant_MoreThanRealAvailable_Rejected()
    {
        // Provider 500 GB, External 10 GB → AvailableForGrant = 490 GB.
        // Cấp 491 GB → BusinessRuleException.
        var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var providerId = Guid.NewGuid();

        db.StorageProviders.Add(new StorageProvider
        {
            Id = providerId, Name = "P", TotalCapacityBytes = 500 * GB,
            ExternalUsedBytes = 10 * GB, UsedCapacityBytes = 0,
            IsActive = true, ConfigEncrypted = string.Empty
        });
        db.Tenants.Add(new Tenant(tenantId, "T", "T1", 0));
        db.SaveChanges();

        var svc = new QuotaAllocationService(db);

        var act = async () => await svc.GrantAsync(
            QuotaOwnerKind.Tenant, tenantId, 491 * GB, providerId, CancellationToken.None);

        await act.Should().ThrowAsync<BusinessRuleException>();
    }

    // ── UploadQuota.ReserveAllocationAsync tests ──────────────────────────────

    [Fact]
    public async Task ReserveAllocation_WhenProviderRealSpaceInsufficient_ThrowsProviderFull()
    {
        // Total 1000 GB, External 900 GB, System 50 GB → RealFree = 50 GB.
        // Cố gắng reserve 60 GB → UploadQuotaExceededException(ProviderFull).
        var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var providerId = Guid.NewGuid();

        db.StorageProviders.Add(new StorageProvider
        {
            Id = providerId, Name = "P", TotalCapacityBytes = 1000 * GB,
            ExternalUsedBytes = 900 * GB, UsedCapacityBytes = 50 * GB,
            IsActive = true, ConfigEncrypted = string.Empty
        });
        db.Tenants.Add(new Tenant(tenantId, "T", "T1", 0) { StorageQuotaBytes = 200 * GB });

        var allocId = Guid.NewGuid();
        var alloc = new QuotaAllocation
        {
            Id = allocId, TenantId = tenantId, OwnerKind = QuotaOwnerKind.Tenant,
            OwnerId = tenantId, StorageProviderId = providerId,
            RootAllocationId = allocId, GrantedBytes = 100 * GB, UsedBytes = 0
        };
        db.QuotaAllocations.Add(alloc);
        db.SaveChanges();

        // Ghi lại trạng thái ban đầu
        var providerBefore = await db.StorageProviders.FindAsync(providerId);
        var usedBefore = providerBefore!.UsedCapacityBytes;
        var tenantBefore = await db.Tenants.FindAsync(tenantId);
        var tenantUsedBefore = tenantBefore!.StorageUsedBytes;

        var uploadQuota = new UploadQuota(db);

        var act = async () => await uploadQuota.ReserveAllocationAsync(allocId, 60 * GB, CancellationToken.None);

        var ex = await act.Should().ThrowAsync<UploadQuotaExceededException>();
        ex.Which.Message.Should().Be(QuotaMessages.ProviderFull);

        // Không bộ đếm nào thay đổi
        db.Entry(providerBefore).Reload();
        providerBefore.UsedCapacityBytes.Should().Be(usedBefore);

        db.Entry(tenantBefore).Reload();
        tenantBefore.StorageUsedBytes.Should().Be(tenantUsedBefore);
    }

    // ── ConnectProvider tests ─────────────────────────────────────────────────

    [Fact]
    public void ConnectProvider_SetsExternalFromReportedUsage_SystemUsedZero()
    {
        // Khi kết nối lần đầu, toàn bộ reported usage là dùng ngoài hệ thống.
        // UsedCapacityBytes (do hệ thống) phải bằng 0.
        var provider = new StorageProvider(
            name: "Google Drive",
            type: StorageProviderType.GoogleDrive,
            configEncrypted: "enc",
            totalCapacityBytes: 15 * GB,
            usedCapacityBytes: 0,       // hệ thống chưa dùng gì
            rootFolderId: "root"
        );
        provider.ExternalUsedBytes = 3 * GB; // 3 GB đã dùng trước khi kết nối

        provider.UsedCapacityBytes.Should().Be(0);
        provider.ExternalUsedBytes.Should().Be(3 * GB);

        // RealFreeBytes = 15 − 3 − 0 = 12 GB
        ProviderCapacity.RealFreeBytes(provider).Should().Be(12 * GB);
    }
}
