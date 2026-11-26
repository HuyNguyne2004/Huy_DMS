using CloudDms.Auth.Application.Common.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;
namespace CloudDms.Auth.Application.Features.Identities;
public sealed record GetIdentityOperationQuery(Guid OperationId, Guid UserId) : IRequest<IdentityOperationStatus>;
public sealed record IdentityOperationStatus(Guid OperationId, Guid UserId, bool Applied);
public sealed class GetIdentityOperationQueryHandler(IAuthDbContext db) : IRequestHandler<GetIdentityOperationQuery, IdentityOperationStatus>
{
    public async Task<IdentityOperationStatus> Handle(GetIdentityOperationQuery request, CancellationToken ct)
    {
        var operation = await db.OutboxMessages.AsNoTracking().SingleOrDefaultAsync(x => x.OperationId == request.OperationId
            && x.UserId == request.UserId && x.Kind == "IdentityProvisioned", ct) ?? throw new KeyNotFoundException();
        return new(operation.OperationId, operation.UserId, operation.PublishedAt is not null && operation.ProjectionAppliedAt is not null);
    }
}
