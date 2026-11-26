using CloudDms.Auth.Application.Common.Models;
namespace CloudDms.Auth.Application.Common.Interfaces;
public interface ISecurityRedisMaintenance
{
    Task<string> ExecuteAsync(string scriptName, IReadOnlyList<string> keys, IReadOnlyList<string> args, CancellationToken ct);
}
