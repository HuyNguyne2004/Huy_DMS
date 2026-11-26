using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Files.LargeUpload;
using CleanArchCqrs.Domain.Entities;

namespace CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;

/// <summary>
/// Resolves the completed object for a multipart upload session using server-side inspection.
/// When the client provides a hint (CloudFileId), it is validated against the server result.
/// </summary>
public static class CompletedObjectVerifier
{
    /// <summary>
    /// Resolves the object that the storage provider has committed for this session.
    /// </summary>
    /// <param name="session">The upload session.</param>
    /// <param name="storage">The multipart object storage.</param>
    /// <param name="clientHint">Optional cloud file ID hint from the client (e.g. Google Drive file ID).</param>
    /// <param name="db">Database context for writing audit log on mismatch.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The resolved object.</returns>
    /// <exception cref="UploadCompletionMismatchException">
    /// Thrown when the client hint does not match the server-resolved object, or when no object is found.
    /// </exception>
    /// <exception cref="BlockedFileSignatureException">
    /// Thrown when the uploaded file's leading bytes match a blocked executable signature.
    /// Only checked for large-file sessions where the storage supports range reads.
    /// </exception>
    public static async Task<ResolvedObject> ResolveAsync(
        FileUploadSession session,
        IMultipartObjectStorage storage,
        string? clientHint,
        IApplicationDbContext db,
        CancellationToken ct)
    {
        var resolved = await storage.ResolveCompletedAsync(
            session.ObjectKey, session.MultipartUploadId, session.ReservedBytes, ct);

        if (resolved is null)
        {
            db.AuditLogs.Add(new Domain.Entities.AuditLog
            {
                TenantId = session.TenantId,
                UserId = session.UserId,
                Action = "UploadCompletionObjectMismatch",
                EntityName = "FileUploadSession",
                EntityId = session.Id,
                Details = "Server could not resolve completed object."
            });
            await db.SaveChangesAsync(ct);
            throw new UploadCompletionMismatchException("Tệp đã tải lên không khớp với phiên upload.");
        }

        // If the client provided a hint, validate it against the server-resolved key.
        if (!string.IsNullOrWhiteSpace(clientHint)
            && !string.Equals(clientHint.Trim(), resolved.ObjectKey, StringComparison.Ordinal))
        {
            db.AuditLogs.Add(new Domain.Entities.AuditLog
            {
                TenantId = session.TenantId,
                UserId = session.UserId,
                Action = "UploadCompletionObjectMismatch",
                EntityName = "FileUploadSession",
                EntityId = session.Id,
                Details = $"Client hint '{clientHint.Trim()}' does not match server-resolved key '{resolved.ObjectKey}'."
            });
            await db.SaveChangesAsync(ct);
            throw new UploadCompletionMismatchException("Tệp đã tải lên không khớp với phiên upload.");
        }

        // For raw (non-archive) uploads, the completed object size must exactly match the declared size.
        bool isRaw = !session.ContentType.StartsWith("application/x-clouddms-zip-");
        if (isRaw && resolved.SizeBytes != session.ReservedBytes)
        {
            db.AuditLogs.Add(new Domain.Entities.AuditLog
            {
                TenantId = session.TenantId,
                UserId = session.UserId,
                Action = "UploadCompletionObjectMismatch",
                EntityName = "FileUploadSession",
                EntityId = session.Id,
                Details = $"Completed object size {resolved.SizeBytes} does not match reserved {session.ReservedBytes}."
            });
            await db.SaveChangesAsync(ct);
            throw new InvalidOperationException(
                $"Kích thước tệp hoàn tất ({resolved.SizeBytes}) không khớp với kích thước đã khai báo ({session.ReservedBytes}).");
        }

        // For large file sessions that support range reads, inspect the leading bytes for blocked signatures.
        if (session.IsLargeFile && storage is IRangeObjectStorage rangeStorage)
        {
            const int HeadBytes = 65536;
            var head = new byte[HeadBytes];
            int bytesRead = 0;
            try
            {
                var readLength = Math.Min(HeadBytes, resolved.SizeBytes);
                if (readLength > 0)
                {
                    await using var rangeStream = await rangeStorage.OpenRangeAsync(
                        resolved.ObjectKey, 0, readLength, ct);
                    int offset = 0;
                    int remaining = (int)readLength;
                    while (remaining > 0)
                    {
                        int chunk = await rangeStream.ReadAsync(head.AsMemory(offset, remaining), ct);
                        if (chunk == 0) break;
                        offset += chunk;
                        remaining -= chunk;
                    }
                    bytesRead = offset;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                // Range read failed (provider may not support it yet or the object is unavailable).
                // Fall through without blocking — a failed range read is not a reason to reject.
            }

            if (bytesRead > 0)
            {
                var blocked = FileSignatureInspector.Detect(head.AsSpan(0, bytesRead), session.FileName);
                if (blocked is not null)
                {
                    db.AuditLogs.Add(new Domain.Entities.AuditLog
                    {
                        TenantId = session.TenantId,
                        UserId = session.UserId,
                        Action = "LargeUploadRejectedSignature",
                        EntityName = "FileUploadSession",
                        EntityId = session.Id,
                        Details = $"Blocked signature group '{blocked}' detected in uploaded object '{resolved.ObjectKey}'."
                    });
                    await db.SaveChangesAsync(ct);
                    throw new BlockedFileSignatureException(blocked);
                }
            }
        }

        return resolved;
    }
}
