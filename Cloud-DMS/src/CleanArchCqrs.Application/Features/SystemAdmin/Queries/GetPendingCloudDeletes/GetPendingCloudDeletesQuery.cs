using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Queries.GetPendingCloudDeletes;

/// <summary>
/// Tệp đã được yêu cầu xoá vĩnh viễn nhưng kho lưu trữ đám mây chưa xoá xong
/// (Lifecycle = Purging): vẫn đang chiếm dung lượng thật trên provider.
/// </summary>
public sealed record PendingCloudDeleteDto(
    Guid FileId,
    Guid TenantId,
    string FileName,
    long SizeBytes,
    DateTime? DeletedAt,
    string? ProviderName,
    string? ProviderAccountEmail,
    /// <summary>Mã lỗi của lần thử gần nhất; null khi chưa có lần thử nào được ghi.</summary>
    string? FailureCode,
    int AttemptCount,
    DateTimeOffset? LastAttemptAt);

public sealed record GetPendingCloudDeletesQuery : IRequest<IReadOnlyList<PendingCloudDeleteDto>>;

public sealed class GetPendingCloudDeletesQueryHandler(IApplicationDbContext db)
    : IRequestHandler<GetPendingCloudDeletesQuery, IReadOnlyList<PendingCloudDeleteDto>>
{
    public async Task<IReadOnlyList<PendingCloudDeleteDto>> Handle(
        GetPendingCloudDeletesQuery request, CancellationToken ct)
    {
        // Purging la trang thai "da yeu cau xoa, cloud chua xac nhan". Purged la da xong, Binned
        // la con trong thung rac — ca hai khong thuoc danh sach nay.
        var files = await db.FileEntries.IgnoreQueryFilters().AsNoTracking()
            .Where(f => f.Lifecycle == FileLifecycle.Purging)
            .Select(f => new
            {
                f.Id, f.TenantId, f.Name, f.SizeBytes, f.DeletedAt, f.StorageProviderId,
                ProviderName = f.StorageProvider != null ? f.StorageProvider.Name : null,
                ProviderAccountEmail = f.StorageProvider != null ? f.StorageProvider.AccountEmail : null
            })
            .OrderBy(f => f.DeletedAt)
            .ToListAsync(ct);
        if (files.Count == 0) return [];

        // Lan thu gan nhat CO ma loi: do la thong tin can de biet phai sua gi. Mot tep co nhieu
        // message (DocumentDeleted roi cac DocumentReconcile do worker doi soat tao lai).
        var ids = files.Select(f => f.Id).ToArray();
        var attempts = await db.DocumentOutboxMessages.IgnoreQueryFilters().AsNoTracking()
            .Where(m => ids.Contains(m.FileId) && m.FailureCode != null)
            .Select(m => new { m.FileId, m.FailureCode, m.AttemptCount, m.NextAttemptAt })
            .ToListAsync(ct);

        var latest = attempts
            .GroupBy(m => m.FileId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(m => m.NextAttemptAt).First());

        return files.Select(f => new PendingCloudDeleteDto(
            f.Id, f.TenantId, f.Name, f.SizeBytes, f.DeletedAt, f.ProviderName, f.ProviderAccountEmail,
            latest.TryGetValue(f.Id, out var attempt) ? attempt.FailureCode : null,
            attempt?.AttemptCount ?? 0,
            attempt?.NextAttemptAt)).ToList();
    }
}
