using System.Security.Cryptography;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
using CloudDms.Auth.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CloudDms.Auth.Application.Features.Google;
internal static class GoogleProof
{
    public const string Issuer = "https://accounts.google.com";
    public static string Random() => Base64(RandomNumberGenerator.GetBytes(32));
    public static string Base64(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public static async Task<AuthIdentityState> CurrentAsync(IAuthDbContext db, IAuthIdentityStateStore store, AuthIdentity? identity, CancellationToken ct)
    {
        if (identity is null) throw new InvalidLoginException();
        if (identity.PendingOperationId is not null) throw new SecurityUnavailableException();
        var state = await store.ReadCurrentAsync(identity.UserId, ct);
        if (!state.IsActive || !identity.IsActive) throw new InvalidLoginException();
        if (!state.Ready || !identity.Ready || state.UserId != identity.UserId || state.Version != identity.Version || state.SessionGeneration != identity.SessionGeneration) throw new SecurityUnavailableException();
        return state;
    }
    public static async Task EnsureNoOtherLinkAsync(IAuthDbContext db, Guid user, string issuer, string sub, CancellationToken ct)
    { if (await db.ExternalIdentities.AnyAsync(x => x.Issuer == issuer && ((x.UserId == user && x.Subject != sub) || (x.Subject == sub && x.UserId != user)), ct)) throw new InvalidLoginException(); }
    public static async Task LinkAsync(IAuthDbContext db, GoogleLinkChallenge proof, DateTimeOffset now, CancellationToken ct)
    {
        await db.ExecuteSerializableAsync(async token =>
        {
            var identity = await db.Identities.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == proof.UserId, token);
            if (identity is null || !identity.IsActive) throw new InvalidLoginException();
            if (!identity.Ready || identity.PendingOperationId is not null) throw new SecurityUnavailableException();
            if (identity.NormalizedEmail != proof.Email || identity.Version != proof.Version || identity.SessionGeneration != proof.SessionGeneration) throw new InvalidLoginException();
            await EnsureNoOtherLinkAsync(db, proof.UserId, proof.Issuer, proof.Sub, token);
            if (!await db.ExternalIdentities.AnyAsync(x => x.Issuer == proof.Issuer && x.Subject == proof.Sub && x.UserId == proof.UserId, token))
            { db.ExternalIdentities.Add(new() { Id = Guid.NewGuid(), UserId = proof.UserId, Issuer = proof.Issuer, Subject = proof.Sub, VerifiedAt = now }); await db.SaveChangesAsync(token); }
            return true;
        }, ct);
    }
}
