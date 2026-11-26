using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Infrastructure.Persistence;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Domain.Entities;
using CloudDms.Auth.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CloudDms.Bootstrap;

/// <summary>
/// Result of a bootstrap operation.
/// </summary>
/// <param name="UserId">The DMS UserId of the SystemAdmin account.</param>
/// <param name="Created">True if the account was created on this run; false if it already existed.</param>
public sealed record BootstrapResult(Guid UserId, bool Created);

/// <summary>
/// Idempotent bootstrapper that creates (or verifies) a SystemAdmin account in both
/// the DMS database and the Auth identity store.
///
/// Password is BCrypt-hashed using the same work factor as the Auth service and written
/// directly to the Auth Identities table so the account is login-ready without needing
/// the HTTP provisioning pipeline.
///
/// Error cases:
///  - If the email already exists in DMS but does NOT carry the SystemAdmin role, the method
///    throws <see cref="InvalidOperationException"/> without modifying any state.
/// </summary>
public sealed class SystemAdminBootstrapper(
    AppDbContext dmsDb,
    AuthDbContext authDb,
    IPasswordHasher passwordHasher,
    ILogger<SystemAdminBootstrapper> logger)
{
    public async Task<BootstrapResult> EnsureAsync(
        string email,
        string password,
        string firstName,
        string lastName,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        ArgumentException.ThrowIfNullOrWhiteSpace(firstName);
        ArgumentException.ThrowIfNullOrWhiteSpace(lastName);

        // Step 1: seed DMS roles and permissions (idempotent).
        // Use a null-logger to avoid leaking internal detail; we surface our own messages.
        await DbInitializer.SeedDefaultDataAsync(
            dmsDb,
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

        // Step 2: check whether the email already exists.
        var existingUser = await dmsDb.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Email == email, ct);

        if (existingUser is not null)
        {
            // Load roles separately to avoid navigation property issues.
            var hasSystemAdmin = await dmsDb.UserRoles
                .AsNoTracking()
                .AnyAsync(ur => ur.UserId == existingUser.Id &&
                                dmsDb.Roles.Any(r => r.Id == ur.RoleId && r.Name == "SystemAdmin"), ct);

            if (!hasSystemAdmin)
            {
                throw new InvalidOperationException(
                    $"Email '{email}' already exists in DMS but does not have the SystemAdmin role. " +
                    "Bootstrap aborted without modifications.");
            }

            logger.LogInformation(
                "SystemAdmin bootstrap: user {UserId} for {Email} already exists; verifying Auth identity.",
                existingUser.Id, email);

            // M3: ensure Auth identity exists for the DMS user even on the idempotent path
            // (handles the case where DMS user was created but Auth identity was not).
            var normalizedEmailCheck = email.Trim().ToUpperInvariant();
            var authIdentityExists = await authDb.Identities
                .AnyAsync(i => i.UserId == existingUser.Id && i.NormalizedEmail == normalizedEmailCheck, ct);

            if (!authIdentityExists)
            {
                logger.LogWarning(
                    "SystemAdmin bootstrap: DMS user {UserId} exists but Auth identity is missing; re-creating identity.",
                    existingUser.Id);

                var nowRepair = DateTimeOffset.UtcNow;
                var passwordHashRepair = passwordHasher.Hash(password);

                await authDb.ExecuteIdentityMutationAsync(existingUser.Id, async token =>
                {
                    if (await authDb.Identities.AnyAsync(
                            i => i.NormalizedEmail == normalizedEmailCheck && i.UserId != existingUser.Id, token))
                    {
                        throw new InvalidOperationException(
                            $"Normalized email '{normalizedEmailCheck}' is already claimed in Auth by a different user.");
                    }

                    var repairIdentity = new AuthIdentity
                    {
                        UserId = existingUser.Id,
                        NormalizedEmail = normalizedEmailCheck,
                        IsActive = true,
                        Version = existingUser.AuthorizationVersion,
                        SessionGeneration = 1,
                        PasswordHash = passwordHashRepair,
                        CredentialVerifiedAt = nowRepair,
                        Ready = true,
                        PendingOperationId = null
                    };

                    authDb.Identities.Add(repairIdentity);
                    await authDb.SaveChangesAsync(token);
                    return true;
                }, ct);

                logger.LogInformation(
                    "SystemAdmin bootstrap: Auth identity repaired for user {UserId}.",
                    existingUser.Id);
            }

            return new BootstrapResult(existingUser.Id, false);
        }

        // Step 3: create the DMS user and assign the SystemAdmin role.
        var user = new User(
            tenantId: null,
            departmentId: null,
            email: email,
            firstName: firstName,
            lastName: lastName,
            phoneNumber: null);

        // Allow immediate login without email-confirmation flow.
        user.EmailConfirmed = true;

        await dmsDb.Users.AddAsync(user, ct);

        var systemAdminRole = await dmsDb.Roles
            .FirstAsync(r => r.Name == "SystemAdmin", ct);

        await dmsDb.UserRoles.AddAsync(
            new UserRole(Guid.NewGuid(), user.Id, systemAdminRole.Id), ct);

        await dmsDb.SaveChangesAsync(ct);

        logger.LogInformation(
            "SystemAdmin bootstrap: created DMS user {UserId} for {Email}.",
            user.Id, email);

        // Step 4: provision Auth identity with BCrypt-hashed password.
        // This writes directly to Auth DB so the account is immediately login-ready
        // without requiring the HTTP provisioning pipeline or a background worker.
        var normalizedEmail = email.Trim().ToUpperInvariant();

        // Password must never appear in log output.
        var passwordHash = passwordHasher.Hash(password);
        logger.LogInformation(
            "SystemAdmin bootstrap: hashed password for {Email} [redacted].",
            email);

        var now = DateTimeOffset.UtcNow;

        await authDb.ExecuteIdentityMutationAsync(user.Id, async token =>
        {
            // Guard: conflict if the email is already claimed in Auth by a different user.
            if (await authDb.Identities.AnyAsync(
                    i => i.NormalizedEmail == normalizedEmail && i.UserId != user.Id, token))
            {
                throw new InvalidOperationException(
                    $"Normalized email '{normalizedEmail}' already exists in Auth under a different user. " +
                    "Bootstrap aborted.");
            }

            var identity = new AuthIdentity
            {
                UserId = user.Id,
                NormalizedEmail = normalizedEmail,
                IsActive = true,
                Version = user.AuthorizationVersion,     // = 1
                SessionGeneration = 1,
                PasswordHash = passwordHash,
                CredentialVerifiedAt = now,
                Ready = true,
                PendingOperationId = null
            };

            authDb.Identities.Add(identity);
            await authDb.SaveChangesAsync(token);
            return true;
        }, ct);

        logger.LogInformation(
            "SystemAdmin bootstrap: Auth identity created for user {UserId}. " +
            "Password provisioned [redacted].",
            user.Id);

        return new BootstrapResult(user.Id, true);
    }
}
