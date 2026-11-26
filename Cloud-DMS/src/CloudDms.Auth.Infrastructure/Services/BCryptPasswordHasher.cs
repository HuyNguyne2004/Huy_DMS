using CloudDms.Auth.Application.Common.Interfaces;
namespace CloudDms.Auth.Infrastructure.Services;
public sealed class BCryptPasswordHasher : IPasswordHasher
{
    private readonly int _workFactor;
    public BCryptPasswordHasher(int workFactor) { if (workFactor is < 10 or > 16) throw new ArgumentOutOfRangeException(nameof(workFactor)); _workFactor = workFactor; }
    public string Hash(string password) => BCrypt.Net.BCrypt.HashPassword(password, _workFactor);
    public bool Verify(string password, string hash) => BCrypt.Net.BCrypt.Verify(password, hash);
}
