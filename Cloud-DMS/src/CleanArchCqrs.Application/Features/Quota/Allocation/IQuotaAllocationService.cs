using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Application.Features.Quota.Allocation;

/// <summary>
/// Tóm tắt thay đổi hạn mức sau một thao tác cấp/bớt.
/// </summary>
public sealed record QuotaAllocationChange(
    long OldTotalBytes,
    long NewTotalBytes,
    IReadOnlyList<Guid> TouchedAllocationIds);

/// <summary>
/// Service cấp phát, bớt, đặt tổng và chuyển quyền sở hữu hạn mức lưu trữ.
/// </summary>
/// <remarks>
/// Không gọi <c>SaveChangesAsync</c> và không mở transaction — caller chịu trách nhiệm cả hai.
/// </remarks>
public interface IQuotaAllocationService
{
    /// <summary>
    /// Cấp thêm <paramref name="bytes"/> cho chủ sở hữu (<paramref name="kind"/>, <paramref name="ownerId"/>).<br/>
    /// Tenant: <paramref name="storageProviderId"/> bắt buộc.<br/>
    /// Cấp khác: <paramref name="storageProviderId"/> có thể null (chia FIFO từ phần của cấp cha), hoặc truyền ID để chỉ định chính xác nguồn Drive từ cấp cha.
    /// </summary>
    Task<QuotaAllocationChange> GrantAsync(
        QuotaOwnerKind kind,
        Guid ownerId,
        long bytes,
        Guid? storageProviderId,
        CancellationToken ct);

    /// <summary>
    /// Bớt <paramref name="bytes"/> từ chủ sở hữu (<paramref name="kind"/>, <paramref name="ownerId"/>).
    /// Trả ngược <c>AllocatedToChildrenBytes</c> của cấp cha. Không lan xuống cấp con.
    /// </summary>
    Task<QuotaAllocationChange> ReduceAsync(
        QuotaOwnerKind kind,
        Guid ownerId,
        long bytes,
        CancellationToken ct);

    /// <summary>
    /// Đặt tổng hạn mức bằng <paramref name="newTotalBytes"/>.<br/>
    /// Tăng → <see cref="GrantAsync"/>; giảm → <see cref="ReduceAsync"/>; bằng → không làm gì.
    /// </summary>
    Task<QuotaAllocationChange> SetTotalAsync(
        QuotaOwnerKind kind,
        Guid ownerId,
        long newTotalBytes,
        CancellationToken ct);

    /// <summary>
    /// Trả về danh sách phần hạn mức của chủ sắp theo FIFO (RootCreatedAt, CreatedAt, Id).
    /// </summary>
    Task<IReadOnlyList<QuotaAllocation>> GetOrderedAsync(
        QuotaOwnerKind kind,
        Guid ownerId,
        CancellationToken ct);

    /// <summary>
    /// Chuyển toàn bộ phần quota của chủ (<paramref name="fromKind"/>, <paramref name="fromId"/>)
    /// sang chủ (<paramref name="toKind"/>, <paramref name="toId"/>) có CÙNG cấp cha.
    /// </summary>
    Task TransferOwnerAsync(
        QuotaOwnerKind fromKind,
        Guid fromId,
        QuotaOwnerKind toKind,
        Guid toId,
        CancellationToken ct);

    /// <summary>
    /// Chuyển quota (GrantedBytes + UsedBytes) tương ứng với danh sách file
    /// từ chủ nguồn sang chủ đích. Trả về số byte đã chuyển. Không gọi <c>SaveChanges</c>.
    /// </summary>
    Task<long> MoveFileQuotaAsync(
        QuotaOwnerKind fromKind,
        Guid fromId,
        QuotaOwnerKind toKind,
        Guid toId,
        IReadOnlyCollection<Guid> fileIds,
        CancellationToken ct);
}
