using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Drive.Services;

/// <summary>
/// Đi ngược chuỗi ParentFolderId; ném lỗi nếu bất kỳ thư mục nào có IsPendingHandover.
/// </summary>
public sealed class HandoverLockGuard(IApplicationDbContext db) : IHandoverLockGuard
{
    public async Task EnsureNotLockedAsync(Guid? folderId, CancellationToken ct)
    {
        var current = folderId;
        var seen = new HashSet<Guid>();

        while (current.HasValue)
        {
            if (!seen.Add(current.Value))
                break; // cycle protection

            var folder = await db.Folders.AsNoTracking()
                .FirstOrDefaultAsync(f => f.Id == current.Value, ct);

            if (folder is null)
                break;

            if (folder.IsPendingHandover)
                throw new BusinessRuleException(HandoverMessages.Locked);

            current = folder.ParentFolderId;
        }
    }
}
