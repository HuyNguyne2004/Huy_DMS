using CleanArchCqrs.Application.Common.Exceptions;

namespace CleanArchCqrs.Application.Common.Authorization;

public static class CurrentSecuritySnapshot
{
    /// <summary>
    /// Validates <paramref name="input"/> is complete and the user/session are active.
    /// Throws <see cref="SecurityUnavailableException"/> (→ 503) when snapshots are not ready.
    /// Throws <see cref="UnauthenticatedException"/> (→ 401) when user or session is inactive.
    /// </summary>
    public static UserAccessSnapshot Require(AccessEvaluationInput input)
    {
        if (!input.SnapshotsComplete
            || input.User is null
            || input.Session is null
            || input.Identity is null
            || !input.Identity.Ready
            || !input.Session.Complete)
            throw new SecurityUnavailableException();

        if (!input.Identity.Active
            || !input.Session.IsActive
            || !input.User.IsActive
            || input.Session.ExpiresAt <= input.ServerTime
            || input.Session.UserId != input.User.UserId)
            throw new UnauthenticatedException();

        return input.User;
    }
}
