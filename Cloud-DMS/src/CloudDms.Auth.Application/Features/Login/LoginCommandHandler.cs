using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
using CloudDms.Auth.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CloudDms.Auth.Application.Features.Login;
public sealed class LoginCommandHandler(IAuthDbContext db, ILoginAttemptStore attempts, IAuthIdentityStateStore identityStore,
    IAuthSessionService sessions, IPasswordHasher hasher, ILoginEmailKey emailKeys, LoginPasswordPolicy policy) : IRequestHandler<LoginCommand, SessionTokens>
{
    public async Task<SessionTokens> Handle(LoginCommand request, CancellationToken ct)
    {
        LoginCommandValidator.Validate(request);
        var email = EmailNormalizer.Normalize(request.Email); var key = emailKeys.Compute(email);
        EnsureAllowed(await attempts.GetAsync(key, ct));
        var identity = await db.Identities.AsNoTracking().SingleOrDefaultAsync(x => x.NormalizedEmail == email, ct);
        var verified = hasher.Verify(request.Password, identity?.PasswordHash ?? policy.DummyPasswordHash);
        var passwordValid = verified && identity?.PasswordHash is not null;
        if (!passwordValid || identity is null)
        {
            EnsureAllowed(await attempts.CompleteAsync(key, false, ct));
            throw new InvalidLoginException();
        }
        await VerifyCurrentAsync(identity, email, ct);
        EnsureAllowed(await attempts.CompleteAsync(key, true, ct));
        var expected = await VerifyCurrentAsync(identity, email, ct);
        return await sessions.CreateAsync(identity.UserId, expected, ct);
    }
    private async Task<AuthIdentityState> VerifyCurrentAsync(AuthIdentity identity, string email, CancellationToken ct)
    {
        var current = await db.Identities.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == identity.UserId, ct);
        if (current is null) throw new InvalidLoginException();
        if (current.PendingOperationId is not null) throw new SecurityUnavailableException();
        var state = await identityStore.ReadCurrentAsync(current.UserId, ct);
        if (!state.IsActive || !current.IsActive) throw new InvalidLoginException();
        if (!state.Ready || !current.Ready || state.UserId != current.UserId || state.Version != current.Version
            || state.SessionGeneration != current.SessionGeneration) throw new SecurityUnavailableException();
        if (current.NormalizedEmail != email || current.PasswordHash != identity.PasswordHash || current.Version != identity.Version
            || current.SessionGeneration != identity.SessionGeneration) throw new InvalidLoginException();
        // The session service binds this exact verified version/generation under the identity lock.
        return state;
    }
    private static void EnsureAllowed(LoginAttemptState state)
    {
        if (!state.Allowed) throw new LoginLockedException(state.RetryAfterSeconds);
    }
}
