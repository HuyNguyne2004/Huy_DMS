using System.Security.Cryptography;
using System.Text;
using CloudDms.Auth.Application.Common.Interfaces;
namespace CloudDms.Auth.Infrastructure.Services;
public sealed class CredentialMutationKey : ICredentialMutationKey
{
    private readonly byte[] _key;
    public CredentialMutationKey(string secret)
    {
        _key = Convert.FromBase64String(secret);
        if (_key.Length < 32) throw new ArgumentException("Credential mutation HMAC key must contain at least 32 bytes.");
    }
    public string Hash(string payload) => Convert.ToHexString(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
}
