using CloudDms.Auth.Application.Common.Models;
namespace CloudDms.Auth.Application.Common.Interfaces;
public interface IAccessTokenIssuer
{
    AccessTokenResult Issue(Guid userId, Guid sessionId, DateTimeOffset now);
}
