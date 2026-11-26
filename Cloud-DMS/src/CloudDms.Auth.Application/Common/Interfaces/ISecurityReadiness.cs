using CloudDms.Auth.Application.Common.Models;
namespace CloudDms.Auth.Application.Common.Interfaces;
public interface ISecurityReadiness
{
    Task<string> AssertReadyAsync(CancellationToken ct);
}
