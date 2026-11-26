using CleanArchCqrs.API.Authentication;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;

namespace CleanArchCqrs.API.Services;

public sealed class CurrentUserService(IHttpContextAccessor accessor) : ICurrentUserService
{
    private AccessEvaluationInput? Snapshot =>
        accessor.HttpContext?.Items[KongTokenAuthenticationHandler.SnapshotItem] as AccessEvaluationInput;

    public Guid? UserId => Snapshot?.User?.UserId;
    public Guid? SessionId => Snapshot?.Session?.SessionId;
    public Guid? TenantId => Snapshot?.User?.TenantId;
    public Guid? DepartmentId => Snapshot?.User?.DepartmentId;
    public string? Email => Snapshot?.User?.Email;
    public string? Role => Snapshot?.User is { } u ? RolePrecedence.Primary(u.Roles) : null;
    public IReadOnlySet<string> Roles => Snapshot?.User?.Roles ?? (IReadOnlySet<string>)new HashSet<string>();
    public IReadOnlySet<string> Permissions => Snapshot?.User?.Permissions ?? (IReadOnlySet<string>)new HashSet<string>();
    public bool IsAuthenticated => Snapshot is { SnapshotsComplete: true }
        && Snapshot.User is { IsActive: true }
        && Snapshot.Session is { IsActive: true }
        && accessor.HttpContext?.User.Identity?.AuthenticationType == KongTokenAuthenticationHandler.SchemeName;
}
