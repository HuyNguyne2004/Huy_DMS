namespace CloudDms.Auth.Application.Common.Models;
public static class EmailNormalizer
{
    public static string Normalize(string email) => email.Trim().ToUpperInvariant();
}
