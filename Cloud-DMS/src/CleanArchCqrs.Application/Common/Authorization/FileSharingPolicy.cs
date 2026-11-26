using CleanArchCqrs.Application.Common.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Common.Authorization;

public static class FileSharingPolicy
{
    /// <summary>@ears .sdd/features/user/share-file/SPEC.md#EARS-06</summary>
    public const string TenantAdminExcluded = "TenantAdmin không được tham gia chia sẻ tài liệu.";

    public static Task<bool> IsTenantAdminAsync(IApplicationDbContext db, Guid userId, CancellationToken ct) =>
        db.UserRoles.IgnoreQueryFilters().AnyAsync(ur => ur.UserId == userId
            && ur.Role.Name == "TenantAdmin", ct);
}
