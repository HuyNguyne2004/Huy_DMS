using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Models;
namespace CloudDms.Auth.Application.Features.Login;
public static class LoginCommandValidator
{
    public static void Validate(LoginCommand command)
    {
        if (string.IsNullOrWhiteSpace(command.Email) || command.Email.Length > 320 || string.IsNullOrEmpty(command.Password)
            || System.Text.Encoding.UTF8.GetByteCount(command.Password) > 72
            || !System.Net.Mail.MailAddress.TryCreate(EmailNormalizer.Normalize(command.Email), out var email)
            || email.Address != EmailNormalizer.Normalize(command.Email)) throw new InvalidLoginException();
    }
}
