using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using Xunit;

namespace CleanArchCqrs.Tests.Quota.Allocation;

public class QuotaAllocationPlannerTests
{
    private const long GB = 1L << 30;
    private const long MB = 1L << 20;

    // Two fixed timestamps: Google root is older than OneDrive root.
    private static readonly DateTime GoogleRoot = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime OneDriveRoot = new(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime SameCreated = new(2024, 2, 1, 0, 0, 0, DateTimeKind.Utc);

    private static readonly Guid GoogleId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid OneDriveId = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");

    // ── PlanSplit ────────────────────────────────────────────────────────────

    [Fact]
    public void PlanSplit_TakesGoogleThenOneDrive()
    {
        var candidates = new[]
        {
            new AllocationCandidate(GoogleId,   GoogleRoot,   SameCreated, 1 * GB),
            new AllocationCandidate(OneDriveId, OneDriveRoot, SameCreated, 49 * GB),
        };

        var slices = QuotaAllocationPlanner.PlanSplit(candidates, 20 * GB);

        Assert.Equal(2, slices.Count);
        Assert.Equal(GoogleId,   slices[0].AllocationId);
        Assert.Equal(1 * GB,     slices[0].Bytes);
        Assert.Equal(OneDriveId, slices[1].AllocationId);
        Assert.Equal(19 * GB,    slices[1].Bytes);
    }

    [Fact]
    public void PlanSplit_Throws_WhenParentHasLess()
    {
        var candidates = new[]
        {
            new AllocationCandidate(GoogleId,   GoogleRoot,   SameCreated, 1 * GB),
            new AllocationCandidate(OneDriveId, OneDriveRoot, SameCreated, 2 * GB),
        };

        var ex = Assert.Throws<BusinessRuleException>(
            () => QuotaAllocationPlanner.PlanSplit(candidates, 4 * GB));
        Assert.Contains("Cấp trên", ex.Message);
    }

    [Fact]
    public void PlanSplit_TreatsNegativeAvailableAsZero()
    {
        var candidates = new[]
        {
            new AllocationCandidate(GoogleId,   GoogleRoot,   SameCreated, -3 * GB),
            new AllocationCandidate(OneDriveId, OneDriveRoot, SameCreated,  5 * GB),
        };

        var slices = QuotaAllocationPlanner.PlanSplit(candidates, 5 * GB);

        Assert.Single(slices);
        Assert.Equal(OneDriveId, slices[0].AllocationId);
        Assert.Equal(5 * GB,     slices[0].Bytes);
    }

    [Fact]
    public void PlanSplit_SkipsZeroAvailableParts()
    {
        var candidates = new[]
        {
            new AllocationCandidate(GoogleId,   GoogleRoot,   SameCreated, 0L),
            new AllocationCandidate(OneDriveId, OneDriveRoot, SameCreated, 5 * GB),
        };

        var slices = QuotaAllocationPlanner.PlanSplit(candidates, 2 * GB);

        Assert.Single(slices);
        Assert.Equal(OneDriveId, slices[0].AllocationId);
        Assert.Equal(2 * GB,     slices[0].Bytes);
    }

    // ── PlanReduce ───────────────────────────────────────────────────────────

    [Fact]
    public void PlanReduce_TakesLatestFirst()
    {
        // LIFO: OneDrive (newer root) first
        var parts = new[]
        {
            new AllocationCandidate(GoogleId,   GoogleRoot,   SameCreated,  1 * GB),
            new AllocationCandidate(OneDriveId, OneDriveRoot, SameCreated, 19 * GB),
        };

        var slices = QuotaAllocationPlanner.PlanReduce(parts, 10 * GB);

        Assert.Single(slices);
        Assert.Equal(OneDriveId, slices[0].AllocationId);
        Assert.Equal(10 * GB,    slices[0].Bytes);
    }

    [Fact]
    public void PlanReduce_SpillsIntoEarlierPart()
    {
        var parts = new[]
        {
            new AllocationCandidate(GoogleId,   GoogleRoot,   SameCreated,  1 * GB),
            new AllocationCandidate(OneDriveId, OneDriveRoot, SameCreated, 19 * GB),
        };

        long reduce = 19 * GB + 512 * MB; // 19.5 GB
        var slices = QuotaAllocationPlanner.PlanReduce(parts, reduce);

        Assert.Equal(2, slices.Count);
        Assert.Equal(OneDriveId, slices[0].AllocationId);
        Assert.Equal(19 * GB,    slices[0].Bytes);
        Assert.Equal(GoogleId,   slices[1].AllocationId);
        Assert.Equal(512 * MB,   slices[1].Bytes);
    }

    // ── PickForUpload ────────────────────────────────────────────────────────

    [Fact]
    public void PickForUpload_FileTooBigForFirst_GoesToSecond()
    {
        var candidates = new[]
        {
            new UploadCandidate(GoogleId,   GoogleRoot,   SameCreated, 1 * GB, ProviderActive: true, ProviderRealFreeBytes: long.MaxValue),
            new UploadCandidate(OneDriveId, OneDriveRoot, SameCreated, 9 * GB, ProviderActive: true, ProviderRealFreeBytes: long.MaxValue),
        };

        var picked = QuotaAllocationPlanner.PickForUpload(candidates, 2 * GB);

        Assert.Equal(OneDriveId, picked);
    }

    [Fact]
    public void PickForUpload_SmallFileReturnsToFirst()
    {
        var candidates = new[]
        {
            new UploadCandidate(GoogleId,   GoogleRoot,   SameCreated, 1 * GB, ProviderActive: true, ProviderRealFreeBytes: long.MaxValue),
            new UploadCandidate(OneDriveId, OneDriveRoot, SameCreated, 7 * GB, ProviderActive: true, ProviderRealFreeBytes: long.MaxValue),
        };

        var picked = QuotaAllocationPlanner.PickForUpload(candidates, 500 * MB);

        Assert.Equal(GoogleId, picked);
    }

    [Fact]
    public void PickForUpload_ZeroByteFile_PicksFirst()
    {
        var candidates = new[]
        {
            new UploadCandidate(GoogleId,   GoogleRoot,   SameCreated, 0L,    ProviderActive: true, ProviderRealFreeBytes: long.MaxValue),
            new UploadCandidate(OneDriveId, OneDriveRoot, SameCreated, 5 * GB, ProviderActive: true, ProviderRealFreeBytes: long.MaxValue),
        };

        var picked = QuotaAllocationPlanner.PickForUpload(candidates, 0L);

        Assert.Equal(GoogleId, picked);
    }

    [Fact]
    public void PickForUpload_SkipsInactiveProvider()
    {
        var candidates = new[]
        {
            new UploadCandidate(GoogleId,   GoogleRoot,   SameCreated, 5 * GB, ProviderActive: false, ProviderRealFreeBytes: long.MaxValue),
            new UploadCandidate(OneDriveId, OneDriveRoot, SameCreated, 5 * GB, ProviderActive: true,  ProviderRealFreeBytes: long.MaxValue),
        };

        var picked = QuotaAllocationPlanner.PickForUpload(candidates, 1 * GB);

        Assert.Equal(OneDriveId, picked);
    }

    [Fact]
    public void PickForUpload_ReturnsNull_WhenNoneFits()
    {
        var candidates = new[]
        {
            new UploadCandidate(GoogleId,   GoogleRoot,   SameCreated, 1 * GB, ProviderActive: true, ProviderRealFreeBytes: long.MaxValue),
            new UploadCandidate(OneDriveId, OneDriveRoot, SameCreated, 1 * GB, ProviderActive: true, ProviderRealFreeBytes: long.MaxValue),
        };

        var picked = QuotaAllocationPlanner.PickForUpload(candidates, 5 * GB);

        Assert.Null(picked);
    }

    [Fact]
    public void PickForUpload_NegativeChainFree_NotPicked()
    {
        // -1 GB clamped to 0; 0 < 1 GB, so first part not picked for a 1 GB file
        var candidates = new[]
        {
            new UploadCandidate(GoogleId,   GoogleRoot,   SameCreated, -1 * GB, ProviderActive: true, ProviderRealFreeBytes: long.MaxValue),
            new UploadCandidate(OneDriveId, OneDriveRoot, SameCreated,  5 * GB, ProviderActive: true, ProviderRealFreeBytes: long.MaxValue),
        };

        var picked = QuotaAllocationPlanner.PickForUpload(candidates, 1 * GB);

        Assert.Equal(OneDriveId, picked);
    }

    [Fact]
    public void PickForUpload_ZeroByteFile_NegativeChainFree_PicksFirstActivePart()
    {
        // First part has ChainFreeBytes = -1 GB (after quota reduction).
        // Clamped to 0; for a zero-byte file: 0 >= 0 → first active part is picked.
        var candidates = new[]
        {
            new UploadCandidate(GoogleId,   GoogleRoot,   SameCreated, -1 * GB, ProviderActive: true, ProviderRealFreeBytes: long.MaxValue),
            new UploadCandidate(OneDriveId, OneDriveRoot, SameCreated,  5 * GB, ProviderActive: true, ProviderRealFreeBytes: long.MaxValue),
        };

        var picked = QuotaAllocationPlanner.PickForUpload(candidates, 0L);

        Assert.Equal(GoogleId, picked);
    }

    // ── Ordering ─────────────────────────────────────────────────────────────

    [Fact]
    public void Ordering_UsesRootCreatedAtBeforeOwnCreatedAt()
    {
        // Google root is older → Google part comes first in FIFO,
        // even though its own CreatedAt is later than OneDrive's part.
        var googleCreated  = new DateTime(2024, 3, 10, 0, 0, 0, DateTimeKind.Utc);
        var oneDriveCreated = new DateTime(2024, 3,  1, 0, 0, 0, DateTimeKind.Utc); // earlier own date

        var candidates = new[]
        {
            new AllocationCandidate(GoogleId,   GoogleRoot,   googleCreated,  10 * GB),
            new AllocationCandidate(OneDriveId, OneDriveRoot, oneDriveCreated, 10 * GB),
        };

        var slices = QuotaAllocationPlanner.PlanSplit(candidates, 5 * GB);

        Assert.Single(slices);
        Assert.Equal(GoogleId, slices[0].AllocationId);
    }

    // ── IsLocked ─────────────────────────────────────────────────────────────

    [Fact]
    public void IsLocked_TrueWhenUsedPlusSizeExceedsQuota()
    {
        // (quota=10GB, used=16GB, size=0) → 16+0=16 > 10 → true
        Assert.True(QuotaAllocationPlanner.IsLocked(10 * GB, 16 * GB, 0));

        // (quota=14GB, used=13GB, size=1GB) → 14 > 14 → false
        Assert.False(QuotaAllocationPlanner.IsLocked(14 * GB, 13 * GB, 1 * GB));
    }

    [Fact]
    public void PickForUpload_SkipsPartWhoseProviderRealSpaceInsufficient()
    {
        // OneDrive has ChainFreeBytes = 5GB, but RealFreeBytes = 0 → skip.
        // Google has ChainFreeBytes = 5GB, RealFreeBytes = 10GB → pick.
        var candidates = new[]
        {
            new UploadCandidate(OneDriveId, OneDriveRoot, SameCreated, 5 * GB, ProviderActive: true, ProviderRealFreeBytes: 0L),
            new UploadCandidate(GoogleId,   GoogleRoot,   SameCreated, 5 * GB, ProviderActive: true, ProviderRealFreeBytes: 10 * GB),
        };

        var picked = QuotaAllocationPlanner.PickForUpload(candidates, 1 * GB);

        // OneDrive is FIFO-first (older root) but real space insufficient → picks Google.
        Assert.Equal(GoogleId, picked);
    }
}
