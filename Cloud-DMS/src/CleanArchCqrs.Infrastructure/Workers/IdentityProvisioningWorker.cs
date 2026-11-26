using System.Collections.Concurrent;
using System.Text.Json;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Infrastructure.Workers;

/// <summary>
/// Background worker that picks up identity provisioning outbox entries and forwards them to Auth service.
/// Uses the outbox record Id as operationId so retries are idempotent.
/// </summary>
public sealed class IdentityProvisioningWorker(
    IServiceScopeFactory serviceScopeFactory,
    ILogger<IdentityProvisioningWorker> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ErrorBackoff = TimeSpan.FromSeconds(15);
    private const int BatchSize = 20;
    private const string AggregateKeyPrefix = "identity:";
    private const int MaxRetries = 5;

    // In-memory retry counter; resets on restart — intentional, entries remain in outbox.
    private readonly ConcurrentDictionary<Guid, int> _retryCounts = new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessBatchAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Identity provisioning worker failed; will retry after backoff.");
                await Task.Delay(ErrorBackoff, stoppingToken);
                continue;
            }

            await Task.Delay(PollInterval, stoppingToken);
        }
    }

    private async Task ProcessBatchAsync(CancellationToken ct)
    {
        await using var scope = serviceScopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var client = scope.ServiceProvider.GetRequiredService<IAuthIdentityClient>();

        var pending = await db.OutboxMessages
            .AsNoTracking()
            .Where(m => m.PublishedAt == null && m.AggregateKey.StartsWith(AggregateKeyPrefix))
            .OrderBy(m => m.CreatedAt)
            .Take(BatchSize)
            .ToListAsync(ct);

        foreach (var message in pending)
        {
            try
            {
                await ProcessOneAsync(db, client, message.Id, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (SecurityUnavailableException)
            {
                logger.LogWarning("Auth service unavailable; identity provisioning for {OperationId} will retry.", message.Id);
            }
            catch (Exception ex)
            {
                var retries = _retryCounts.AddOrUpdate(message.Id, 1, (_, n) => n + 1);
                if (retries >= MaxRetries)
                {
                    logger.LogError(
                        ex,
                        "Identity provisioning for outbox {OperationId} failed after {MaxRetries} attempts; dead-lettering.",
                        message.Id, MaxRetries);

                    // Dead-letter: mark the user provisioning as Failed and skip this outbox row.
                    await using var deadLetterScope = serviceScopeFactory.CreateAsyncScope();
                    var deadDb = deadLetterScope.ServiceProvider.GetRequiredService<AppDbContext>();
                    try
                    {
                        // Parse payload to get userId
                        var dl = await deadDb.OutboxMessages
                            .AsNoTracking()
                            .FirstOrDefaultAsync(m => m.Id == message.Id, ct);
                        if (dl != null)
                        {
                            IdentityProvisioningPayload? dlPayload = null;
                            try { dlPayload = JsonSerializer.Deserialize<IdentityProvisioningPayload>(dl.Payload, Json); }
                            catch { /* ignore */ }

                            if (dlPayload?.UserId != Guid.Empty && dlPayload?.UserId != null)
                            {
                                await deadDb.Users
                                    .Where(u => u.Id == dlPayload.UserId
                                        && u.ProvisioningState == UserProvisioningState.Pending)
                                    .ExecuteUpdateAsync(
                                        s => s.SetProperty(u => u.ProvisioningState, UserProvisioningState.Failed), ct);
                            }

                            // Mark outbox entry as published to stop further processing.
                            await deadDb.OutboxMessages
                                .Where(m => m.Id == message.Id && m.PublishedAt == null)
                                .ExecuteUpdateAsync(
                                    s => s.SetProperty(m => m.PublishedAt, DateTimeOffset.UtcNow), ct);
                        }
                    }
                    catch (Exception dlEx)
                    {
                        logger.LogError(dlEx, "Dead-letter update failed for outbox {OperationId}.", message.Id);
                    }

                    _retryCounts.TryRemove(message.Id, out _);
                }
                else
                {
                    logger.LogError(ex, "Identity provisioning failed for outbox {OperationId} (attempt {Attempt}/{MaxRetries}).",
                        message.Id, retries, MaxRetries);
                }
            }
        }
    }

    private async Task ProcessOneAsync(AppDbContext db, IAuthIdentityClient client, Guid operationId, CancellationToken ct)
    {
        var message = await db.OutboxMessages
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.Id == operationId, ct);

        if (message is null || message.PublishedAt != null) return;

        IdentityProvisioningPayload payload;
        try
        {
            payload = JsonSerializer.Deserialize<IdentityProvisioningPayload>(message.Payload, Json)
                ?? throw new SecurityUnavailableException();
        }
        catch (JsonException)
        {
            throw new SecurityUnavailableException();
        }

        if (payload.SchemaVersion != 1 || payload.UserId == Guid.Empty || payload.Version < 1)
            throw new SecurityUnavailableException();

        if (payload.PasswordReset)
        {
            // Password was sent via synchronous path; just verify it was applied.
            if (!await client.IsAppliedAsync(operationId, payload.UserId, ct))
                throw new SecurityUnavailableException();
        }
        else
        {
            await client.ProvisionAsync(
                operationId,
                payload.UserId,
                payload.Email,
                payload.IsActive,
                payload.Version,
                ct,
                payload.Invitation);
        }

        // Mark outbox entry as published
        await db.OutboxMessages
            .Where(m => m.Id == operationId && m.PublishedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.PublishedAt, DateTimeOffset.UtcNow), ct);

        // L1: Update user provisioning state to Ready only if the row version still matches the
        // provisioned version. This prevents a stale outbox entry from overwriting a newer change.
        await db.Users
            .Where(u => u.Id == payload.UserId
                && u.ProvisioningState == UserProvisioningState.Pending
                && u.AuthorizationVersion == payload.Version)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.ProvisioningState, UserProvisioningState.Ready), ct);
    }
}
