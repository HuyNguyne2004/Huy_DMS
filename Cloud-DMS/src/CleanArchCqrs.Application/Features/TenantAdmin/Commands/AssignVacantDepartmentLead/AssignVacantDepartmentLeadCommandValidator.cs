using FluentValidation;

namespace CleanArchCqrs.Application.Features.TenantAdmin.Commands.AssignVacantDepartmentLead;

public class AssignVacantDepartmentLeadCommandValidator : AbstractValidator<AssignVacantDepartmentLeadCommand>
{
    public AssignVacantDepartmentLeadCommandValidator()
    {
        RuleFor(v => v.TenantId)
            .NotEmpty().WithMessage("TenantId không được để trống.");

        RuleFor(v => v.DepartmentId)
            .NotEmpty().WithMessage("DepartmentId không được để trống.");

        // Bắt buộc chọn đúng 1 trong 2: TargetUserId HOẶC NewAdminEmail (EARS-12)
        RuleFor(cmd => cmd)
            .Must(cmd => (cmd.TargetUserId.HasValue && cmd.TargetUserId.Value != Guid.Empty) ^ !string.IsNullOrWhiteSpace(cmd.NewAdminEmail))
            .WithMessage("Vui lòng chọn duy nhất một hình thức: Thăng chức nhân viên nội bộ hoặc Mời Trưởng phòng mới qua Email.");

        When(cmd => !string.IsNullOrWhiteSpace(cmd.NewAdminEmail), () =>
        {
            RuleFor(cmd => cmd.NewAdminEmail!)
                .EmailAddress().WithMessage("Định dạng email của Trưởng phòng mới không hợp lệ.");

            RuleFor(cmd => cmd.NewAdminFirstName)
                .NotEmpty().WithMessage("Tên của Trưởng phòng mới không được để trống.")
                .MaximumLength(50).WithMessage("Tên không được vượt quá 50 ký tự.");

            RuleFor(cmd => cmd.NewAdminLastName)
                .NotEmpty().WithMessage("Họ của Trưởng phòng mới không được để trống.")
                .MaximumLength(50).WithMessage("Họ không được vượt quá 50 ký tự.");

            RuleFor(cmd => cmd.NewAdminPhoneNumber)
                .MaximumLength(20).WithMessage("Số điện thoại không được vượt quá 20 ký tự.")
                .When(cmd => !string.IsNullOrWhiteSpace(cmd.NewAdminPhoneNumber));
        });
    }
}
