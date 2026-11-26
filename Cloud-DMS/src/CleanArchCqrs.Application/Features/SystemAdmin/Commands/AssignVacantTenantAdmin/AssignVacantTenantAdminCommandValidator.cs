using FluentValidation;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.AssignVacantTenantAdmin;

/// <summary>
/// Validator cho Command mời Quản trị viên Doanh nghiệp mới.
/// </summary>
public sealed class AssignVacantTenantAdminCommandValidator : AbstractValidator<AssignVacantTenantAdminCommand>
{
    public AssignVacantTenantAdminCommandValidator()
    {
        RuleFor(x => x.TenantId)
            .NotEmpty().WithMessage("TenantId không được để trống.");

        RuleFor(x => x.Email)
            .NotEmpty().WithMessage("Email kích hoạt không được để trống.")
            .EmailAddress().WithMessage("Định dạng email kích hoạt không hợp lệ.")
            .MaximumLength(255).WithMessage("Email không được vượt quá 255 ký tự.");

        RuleFor(x => x.FirstName)
            .NotEmpty().WithMessage("Họ & Tên đệm không được để trống.")
            .MaximumLength(100).WithMessage("Họ & Tên đệm không được vượt quá 100 ký tự.");

        RuleFor(x => x.LastName)
            .NotEmpty().WithMessage("Tên không được để trống.")
            .MaximumLength(100).WithMessage("Tên không được vượt quá 100 ký tự.");

        RuleFor(x => x.PhoneNumber)
            .MaximumLength(20).WithMessage("Số điện thoại không được vượt quá 20 ký tự.")
            .When(x => !string.IsNullOrWhiteSpace(x.PhoneNumber));

        RuleFor(x => x.Note)
            .MaximumLength(500).WithMessage("Ghi chú điều hành không được vượt quá 500 ký tự.")
            .When(x => !string.IsNullOrWhiteSpace(x.Note));
    }
}

