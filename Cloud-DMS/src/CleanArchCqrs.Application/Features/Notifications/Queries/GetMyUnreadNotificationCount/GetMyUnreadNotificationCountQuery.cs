using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Notifications.Queries.GetMyUnreadNotificationCount;

public record GetMyUnreadNotificationCountQuery : IRequest<Result<int>>;

public class GetMyUnreadNotificationCountQueryHandler
    : IRequestHandler<GetMyUnreadNotificationCountQuery, Result<int>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public GetMyUnreadNotificationCountQueryHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<Result<int>> Handle(
        GetMyUnreadNotificationCountQuery request,
        CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserId;
        if (userId is null)
            return Result.Failure<int>("Người dùng chưa xác thực.");

        var count = await _context.Notifications
            .CountAsync(n => n.RecipientUserId == userId.Value && !n.IsRead, cancellationToken);

        return Result.Success(count);
    }
}
