using CleanArchCqrs.Application.Common.Exceptions;

namespace CleanArchCqrs.Application.Features.Quota.Allocation;

public sealed record AllocationSlice(Guid AllocationId, long Bytes);

public sealed record AllocationCandidate(
    Guid AllocationId,
    DateTime RootCreatedAt,
    DateTime CreatedAt,
    long AvailableBytes);

public sealed record UploadCandidate(
    Guid AllocationId,
    DateTime RootCreatedAt,
    DateTime CreatedAt,
    long ChainFreeBytes,
    bool ProviderActive,
    long ProviderRealFreeBytes);

public static class QuotaAllocationPlanner
{
    private static IOrderedEnumerable<AllocationCandidate> FifoOrder(IEnumerable<AllocationCandidate> parts)
        => parts.OrderBy(p => p.RootCreatedAt)
                .ThenBy(p => p.CreatedAt)
                .ThenBy(p => p.AllocationId);

    /// <summary>
    /// FIFO: cấp bytes từ các phần theo thứ tự (RootCreatedAt, CreatedAt, AllocationId).
    /// AvailableBytes âm được coi là 0.
    /// </summary>
    public static IReadOnlyList<AllocationSlice> PlanSplit(
        IEnumerable<AllocationCandidate> parentParts,
        long bytes)
    {
        if (bytes < 0)
            throw new BusinessRuleException("Dung lượng không được là số âm.");

        // Sắp sếp theo thú tự cũ nhất đứng trước
        var sorted = FifoOrder(parentParts).ToList();
        long totalAvailable = sorted.Sum(p => Math.Max(0L, p.AvailableBytes));

        if (totalAvailable < bytes)
            throw new BusinessRuleException("Cấp trên không còn đủ hạn mức để cấp thêm.");

        var result = new List<AllocationSlice>();
        long remaining = bytes;

        foreach (var part in sorted)
        {
            if (remaining <= 0) break;
            long avail = Math.Max(0L, part.AvailableBytes);
            if (avail == 0) continue;
            long take = Math.Min(avail, remaining);
            result.Add(new AllocationSlice(part.AllocationId, take));
            remaining -= take;
        }

        return result;
    }

    /// <summary>
    /// LIFO: giảm bytes từ các phần theo thứ tự ngược FIFO.
    /// AvailableBytes (= GrantedBytes của phần bị bớt) âm được coi là 0.
    /// </summary>
    public static IReadOnlyList<AllocationSlice> PlanReduce(
        IEnumerable<AllocationCandidate> ownParts,
        long bytes)
    {
        if (bytes < 0)
            throw new BusinessRuleException("Dung lượng không được là số âm.");

        var sorted = FifoOrder(ownParts).Reverse().ToList();
        long totalGranted = sorted.Sum(p => Math.Max(0L, p.AvailableBytes));

        if (bytes > totalGranted)
            throw new BusinessRuleException("Số dung lượng giảm vượt quá hạn mức hiện có.");

        var result = new List<AllocationSlice>();
        long remaining = bytes;

        foreach (var part in sorted)
        {
            if (remaining <= 0) break;
            long granted = Math.Max(0L, part.AvailableBytes);
            if (granted == 0) continue;
            long take = Math.Min(granted, remaining);
            result.Add(new AllocationSlice(part.AllocationId, take));
            remaining -= take;
        }

        return result;
    }

    /// <summary>
    /// Trả về AllocationId của phần đầu tiên theo FIFO có ProviderActive == true
    /// và ChainFreeBytes >= sizeBytes. null nếu không có.
    /// </summary>
    public static Guid? PickForUpload(IEnumerable<UploadCandidate> parts, long sizeBytes)
    {
        var sorted = parts
            .OrderBy(p => p.RootCreatedAt)
            .ThenBy(p => p.CreatedAt)
            .ThenBy(p => p.AllocationId);

        foreach (var part in sorted)
        {
            long free = Math.Max(0L, part.ChainFreeBytes);
            if (part.ProviderActive && free >= sizeBytes && part.ProviderRealFreeBytes >= sizeBytes)
                return part.AllocationId;
        }

        return null;
    }

    /// <summary>
    /// true khi totalUsed + sizeBytes > totalQuota.
    /// </summary>
    public static bool IsLocked(long totalQuota, long totalUsed, long sizeBytes)
        => totalUsed + sizeBytes > totalQuota;
}
