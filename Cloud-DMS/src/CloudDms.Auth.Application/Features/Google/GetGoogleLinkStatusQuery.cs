using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CloudDms.Auth.Application.Features.Google;

public sealed record GetGoogleLinkStatusQuery(Guid UserId) : IRequest<GoogleLinkStatus>;

public sealed class GetGoogleLinkStatusQueryHandler(IAuthDbContext db) : IRequestHandler<GetGoogleLinkStatusQuery, GoogleLinkStatus>
{
    public async Task<GoogleLinkStatus> Handle(GetGoogleLinkStatusQuery request, CancellationToken ct)
    {
        if (request.UserId == Guid.Empty) throw new InvalidLoginException();
        var link = await db.ExternalIdentities.AsNoTracking()
            .FirstOrDefaultAsync(x => x.UserId == request.UserId && x.Issuer == GoogleProof.Issuer, ct);
        if (link is null) return new(false, null);
        var identity = await db.Identities.AsNoTracking()
            .FirstOrDefaultAsync(x => x.UserId == request.UserId, ct);
        // Return normalized email (lowercase for readability)
        return new(true, identity?.NormalizedEmail.ToLowerInvariant());
    }
}
