using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Users.Queries.GetMe;

public sealed class GetMeQueryHandler(IApplicationDbContext db, ICurrentUserService currentUser)
    : IRequestHandler<GetMeQuery, MeDto?>
{
    public async Task<MeDto?> Handle(GetMeQuery request, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } userId)
            return null;

        var user = await db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);

        if (user is null)
            return null;

        var roles = currentUser.Roles;
        var permissions = currentUser.Permissions;
        var primaryRole = RolePrecedence.Primary(roles);

        return new MeDto(
            UserId: userId,
            Email: user.Email,
            FirstName: user.FirstName,
            LastName: user.LastName,
            Role: primaryRole,
            Roles: roles.ToList(),
            TenantId: user.TenantId,
            DepartmentId: user.DepartmentId,
            Permissions: permissions.ToList());
    }
}
