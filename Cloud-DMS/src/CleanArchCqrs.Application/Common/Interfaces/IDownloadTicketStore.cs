namespace CleanArchCqrs.Application.Common.Interfaces;

/// <summary>
/// One-time (then 24-hour range) download ticket for proxied downloads.
/// </summary>
public sealed record DownloadTicket(
    Guid TenantId,
    Guid UserId,
    Guid FileId,
    long DocumentVersion,
    Guid SessionId,
    DateTimeOffset IssuedAt,
    DateTimeOffset? FirstUsedAt);

/// <summary>
/// Issues and validates short-lived download tickets for proxied downloads.
/// Ticket is valid for 5 minutes before first use; after first use, valid for 24 hours for Range requests.
/// </summary>
public interface IDownloadTicketStore
{
    /// <summary>Issues a ticket and returns the opaque token string.</summary>
    string Issue(DownloadTicket ticket);

    /// <summary>
    /// Validates <paramref name="token"/> and, on success, returns the associated ticket
    /// and marks it as used. Returns <c>false</c> if the ticket is expired or unknown.
    /// </summary>
    bool TryUse(string token, out DownloadTicket? value);
}
