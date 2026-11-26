using System.Security.Cryptography;
using System.Text;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
namespace CloudDms.Auth.Infrastructure.Security;
public sealed class LoginEmailKey : ILoginEmailKey
{
    private readonly byte[] _secret;
    public LoginEmailKey(string base64Secret)
    {
        try { _secret = Convert.FromBase64String(base64Secret); }
        catch (FormatException) { throw new ArgumentException("Login key secret must be base64."); }
        if (_secret.Length < 32) throw new ArgumentException("Login key secret must contain at least 32 bytes.");
    }
    public string Compute(string email) => Convert.ToHexString(HMACSHA256.HashData(_secret, Encoding.UTF8.GetBytes(EmailNormalizer.Normalize(email)))).ToLowerInvariant();
}
