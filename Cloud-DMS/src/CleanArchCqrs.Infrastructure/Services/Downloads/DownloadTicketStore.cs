using System.Security.Cryptography;
using System.Text;
using CleanArchCqrs.Application.Common.Interfaces;
using Microsoft.Extensions.Caching.Memory;

namespace CleanArchCqrs.Infrastructure.Services.Downloads;

/// <summary>
/// IMemoryCache-backed ticket store.
/// - Unused ticket: expires 5 minutes after issuance.
/// - After first use: expires 24 hours after issuance (for Range requests).
/// The cache key is the SHA-256 hex of the opaque token to avoid storing tokens in plaintext.
/// </summary>
public sealed class DownloadTicketStore(IMemoryCache cache) : IDownloadTicketStore
{
    private static readonly TimeSpan UnusedTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan UsedTtl = TimeSpan.FromHours(24);

    public string Issue(DownloadTicket ticket)
    {
        // Generate a cryptographically random opaque token
        var rawBytes = RandomNumberGenerator.GetBytes(32);
        var token = Convert.ToBase64String(rawBytes)
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');

        var cacheKey = HashToken(token);
        cache.Set(cacheKey, ticket, UnusedTtl);
        return token;
    }

    public bool TryUse(string token, out DownloadTicket? value)
    {
        if (string.IsNullOrWhiteSpace(token)) { value = null; return false; }

        var cacheKey = HashToken(token);
        if (!cache.TryGetValue<DownloadTicket>(cacheKey, out var ticket) || ticket is null)
        {
            value = null;
            return false;
        }

        var now = DateTimeOffset.UtcNow;

        if (ticket.FirstUsedAt is null)
        {
            // First use: mark used and extend lifetime
            var updated = ticket with { FirstUsedAt = now };
            // Remaining 24-hour window from issuance
            var remaining = ticket.IssuedAt.Add(UsedTtl) - now;
            if (remaining <= TimeSpan.Zero)
            {
                cache.Remove(cacheKey);
                value = null;
                return false;
            }
            cache.Set(cacheKey, updated, remaining);
            value = updated;
            return true;
        }
        else
        {
            // Subsequent use: within 24-hour window from issuance
            var expiresAt = ticket.IssuedAt.Add(UsedTtl);
            if (now > expiresAt)
            {
                cache.Remove(cacheKey);
                value = null;
                return false;
            }
            value = ticket;
            return true;
        }
    }

    private static string HashToken(string token)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return "dlt:" + Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
