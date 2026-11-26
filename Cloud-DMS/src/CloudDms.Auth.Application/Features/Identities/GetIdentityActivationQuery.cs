using CloudDms.Auth.Application.Common.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;
namespace CloudDms.Auth.Application.Features.Identities;

/// <summary>
/// DMS không theo dõi việc kích hoạt (nó không bao giờ ghi EmailConfirmed/LastLoginAt), nên trước khi
/// dọn sạch một tài khoản "gửi nhầm" nó phải hỏi Auth — nơi duy nhất biết người dùng đã nhận lời mời.
/// </summary>
public sealed record GetIdentityActivationQuery(Guid UserId) : IRequest<IdentityActivationState>;
public sealed record IdentityActivationState(Guid UserId, bool Exists, bool Activated);
public sealed class GetIdentityActivationQueryHandler(IAuthDbContext db) : IRequestHandler<GetIdentityActivationQuery, IdentityActivationState>
{
    public async Task<IdentityActivationState> Handle(GetIdentityActivationQuery request, CancellationToken ct)
    {
        var identity = await db.Identities.AsNoTracking()
            .SingleOrDefaultAsync(x => x.UserId == request.UserId, ct);
        if (identity is null) return new(request.UserId, false, false);
        // Ready là cờ "đăng nhập được"; gộp với dấu thời gian nhận lời mời để nghiêng về phía an toàn,
        // vì hiểu sai thành "chưa kích hoạt" sẽ dẫn tới xóa cứng tài khoản đang dùng thật.
        return new(request.UserId, true, identity.Ready || identity.InvitationAcceptedAt is not null);
    }
}
