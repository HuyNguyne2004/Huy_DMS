using System.Security.Cryptography;
using System.Text;
namespace CloudDms.Auth.Application.Common;
internal static class TokenHasher
{
    /// <summary>SHA-256 hex (lowercase) of a UTF-8 encoded token string.</summary>
    public static string Sha256Hex(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
}
