using CleanArchCqrs.Application.Common.Models;
using MediatR;

namespace CleanArchCqrs.Application.Features.Invitations.Queries.GetPendingInvitations;

public sealed record GetPendingInvitationsQuery(
    Guid? TenantId = null,
    Guid? DepartmentId = null,
    string? SearchTerm = null,
    int PageNumber = 1,
    int PageSize = 20
) : IRequest<Result<PaginatedList<PendingInvitationDto>>>;

public sealed record PendingInvitationDto(
    Guid UserId,
    string FullName,
    string Email,
    string RoleName,
    Guid? TenantId,
    string? TenantName,
    Guid? DepartmentId,
    string? DepartmentName,
    long QuotaBytes,
    DateTime CreatedAt,
    DateTime? LastInvitationSentAt,
    DateTime TokenExpiresAt,
    bool IsExpired
);
