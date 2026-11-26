using System.Text.Json;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Application.Common.Services;

/// <summary>
/// Carries invitation token data alongside a provisioning enqueue.
/// </summary>
public sealed record PendingInvitation(Guid Id, string TokenHash, string Type, DateTimeOffset ExpiresAt);

/// <summary>
/// Payload written to the identity provisioning outbox.
/// </summary>
public sealed record IdentityProvisioningPayload(
    int SchemaVersion,
    Guid UserId,
    string Email,
    bool IsActive,
    long Version,
    bool PasswordReset = false,
    string? NewPassword = null,
    PendingInvitation? Invitation = null);

public interface IIdentitySync
{
    /// <summary>
    /// Writes an outbox record (in the same EF unit-of-work) to provision the user to Auth.
    /// Sets User.ProvisioningState = Pending.
    /// </summary>
    Task EnqueueProvisionAsync(User user, CancellationToken ct, PendingInvitation? invitation = null);

    /// <summary>
    /// Directly calls Auth to reset the user's password (synchronous path).
    /// Throws SecurityUnavailableException on failure.
    /// </summary>
    Task ResetPasswordAsync(Guid userId, string newPassword, CancellationToken ct);
}

/// <summary>
/// No-op implementation used when identity sync is not available (e.g., test helpers).
/// </summary>
public sealed class NoOpIdentitySync : IIdentitySync
{
    public Task EnqueueProvisionAsync(User user, CancellationToken ct, PendingInvitation? invitation = null)
        => Task.CompletedTask;
    public Task ResetPasswordAsync(Guid userId, string newPassword, CancellationToken ct)
        => Task.CompletedTask;
}

/// <summary>
/// Implementation that writes to the DMS OutboxMessages table.
/// The IdentityProvisioningWorker will pick up these records and call IAuthIdentityClient.
/// </summary>
public sealed class IdentitySync : IIdentitySync
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthIdentityClient _authClient;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public IdentitySync(IApplicationDbContext context, IAuthIdentityClient authClient)
    {
        _context = context;
        _authClient = authClient;
    }

    public Task EnqueueProvisionAsync(User user, CancellationToken ct, PendingInvitation? invitation = null)
    {
        var operationId = Guid.NewGuid();
        var payload = new IdentityProvisioningPayload(
            SchemaVersion: 1,
            UserId: user.Id,
            Email: user.Email,
            IsActive: user.IsActive,
            Version: user.AuthorizationVersion,
            Invitation: invitation);

        var outbox = new OutboxMessage
        {
            Id = operationId,
            AggregateKey = $"identity:{user.Id:N}",
            Version = user.AuthorizationVersion,
            Payload = JsonSerializer.Serialize(payload, JsonOptions),
            PublishedAt = null,
            CreatedAt = DateTime.UtcNow
        };

        user.ProvisioningState = UserProvisioningState.Pending;
        _context.OutboxMessages.Add(outbox);
        return Task.CompletedTask;
    }

    public async Task ResetPasswordAsync(Guid userId, string newPassword, CancellationToken ct)
    {
        var operationId = Guid.NewGuid();
        try
        {
            await _authClient.ResetPasswordAsync(operationId, userId, newPassword, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (SecurityUnavailableException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new SecurityUnavailableException(ex);
        }
    }
}
