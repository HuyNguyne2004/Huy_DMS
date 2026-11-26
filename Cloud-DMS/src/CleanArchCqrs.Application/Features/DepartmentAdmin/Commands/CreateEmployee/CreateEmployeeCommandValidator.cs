using FluentValidation;

namespace CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.CreateEmployee;

public class CreateEmployeeCommandValidator : AbstractValidator<CreateEmployeeCommand>
{
    public CreateEmployeeCommandValidator()
    {
        RuleFor(v => v.DepartmentId)
            .NotEmpty().WithMessage("Mã phòng ban (DepartmentId) là bắt buộc.");

        RuleFor(v => v.Email)
            .NotEmpty().WithMessage("Email không được để trống.")
            .EmailAddress().WithMessage("Định dạng email không hợp lệ.")
            .MaximumLength(256).WithMessage("Email không được vượt quá 256 ký tự.");

        RuleFor(v => v.FirstName)
            .NotEmpty().WithMessage("Tên (FirstName) không được để trống.")
            .MaximumLength(100).WithMessage("Tên không được vượt quá 100 ký tự.");

        RuleFor(v => v.LastName)
            .NotEmpty().WithMessage("Họ (LastName) không được để trống.")
            .MaximumLength(100).WithMessage("Họ không được vượt quá 100 ký tự.");

        RuleFor(v => v.PhoneNumber)
            .MaximumLength(25).WithMessage("Số điện thoại không được vượt quá 25 ký tự.")
            .When(v => !string.IsNullOrEmpty(v.PhoneNumber));

        RuleFor(v => v.Password)
            .MinimumLength(8).WithMessage("Mật khẩu phải có tối thiểu 8 ký tự.")
            .MaximumLength(100).WithMessage("Mật khẩu không được vượt quá 100 ký tự.")
            .Matches(@"[A-Z]").WithMessage("Mật khẩu phải chứa ít nhất một chữ cái in hoa (A-Z).")
            .Matches(@"[a-z]").WithMessage("Mật khẩu phải chứa ít nhất một chữ cái in thường (a-z).")
            .Matches(@"[0-9]").WithMessage("Mật khẩu phải chứa ít nhất một chữ số (0-9).")
            .Matches(@"[^a-zA-Z0-9]").WithMessage("Mật khẩu phải chứa ít nhất một ký tự đặc biệt.")
            .When(v => !string.IsNullOrEmpty(v.Password));

        RuleFor(v => v.StorageQuotaBytes)
            .GreaterThanOrEqualTo(0).WithMessage("Hạn mức lưu trữ không được là số âm.")
            .When(v => v.StorageQuotaBytes.HasValue);
    }
}
