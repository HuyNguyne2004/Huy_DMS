namespace CleanArchCqrs.Application.Common.Interfaces;

// Chỉ worker tin cậy sử dụng: staging khi read gate đóng; không tự mở readiness.
public interface ISecurityRedisMaintenance
{
    Task<string> ExecuteAsync(string scriptName, IReadOnlyList<string> keys, IReadOnlyList<string> args, CancellationToken ct);
}
