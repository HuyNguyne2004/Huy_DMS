using CloudDms.Auth.Application.Common;
using CloudDms.Auth.Application.Common.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;
namespace CloudDms.Auth.Application.Features.Invitations;
public sealed class ValidateInvitationQueryHandler(IAuthDbContext db, ISecurityReadiness readiness, TimeProvider time) : IRequestHandler<ValidateInvitationQuery, ValidateInvitationResult?>
{
    public async Task<ValidateInvitationResult?> Handle(ValidateInvitationQuery request, CancellationToken ct)
    {
        await readiness.AssertReadyAsync(ct);
        if (string.IsNullOrWhiteSpace(request.Token) || request.Token.Length > 2048) return null;
        var hash = TokenHash(request.Token); var now = time.GetUtcNow();
        var inv = await db.Invitations.AsNoTracking()
            .SingleOrDefaultAsync(x => x.TokenHash == hash && x.AcceptedAt == null, ct);
        if (inv is null || inv.ExpiresAt <= now) return null;
        var identity = await db.Identities.AsNoTracking()
            .SingleOrDefaultAsync(x => x.UserId == inv.UserId, ct);
        var email = identity?.NormalizedEmail ?? string.Empty;
        return new ValidateInvitationResult(email, inv.Type, inv.ExpiresAt);
    }
    internal static string TokenHash(string token) => TokenHasher.Sha256Hex(token);
}
