using FluentValidation;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.OffboardTenantAdmin;

/// <summary>
/// Validator cho Command vô hiệu hóa Quản trị viên Doanh nghiệp (TenantAdmin).
/// Kiểm định tính hợp lệ, định dạng và phòng vệ tấn công IDOR / Conflict.
/// </summary>
public class OffboardTenantAdminCommandValidator : AbstractValidator<OffboardTenantAdminCommand>
{
    public OffboardTenantAdminCommandValidator()
    {
        RuleFor(x => x.TenantId)
            .NotEmpty().WithMessage("TenantId không được để trống.");

        When(cmd => !string.IsNullOrWhiteSpace(cmd.ScenarioRaw), () =>
        {
            RuleFor(cmd => cmd.ScenarioRaw)
                .Must(raw => TenantAdminOffboardScenarioParser.TryParse(raw, out _))
                .WithMessage("Hình thức chuyển giao quyền quản trị không hợp lệ.");
        });

        When(cmd => string.IsNullOrWhiteSpace(cmd.ScenarioRaw), () =>
        {
            RuleFor(cmd => cmd.Scenario)
                .IsInEnum().WithMessage("Hình thức chuyển giao quyền quản trị không hợp lệ.");
        });

        When(cmd => cmd.ResolvedScenario == TenantAdminOffboardScenario.InviteNewTenantAdmin, () =>
        {
            // Trường hợp 1: Tái bổ nhiệm từ tài khoản unassigned
            When(cmd => cmd.ReassignedUserId.HasValue && cmd.ReassignedUserId.Value != Guid.Empty, () =>
            {
                RuleFor(cmd => cmd.ReassignedUserId!.Value)
                    .Must((cmd, reassignedId) => reassignedId != cmd.TenantAdminId)
                    .WithMessage("Tài khoản được tái bổ nhiệm không được trùng với Quản trị viên đang bị vô hiệu hóa.");
            });

            // Trường hợp 2: Mời mới qua Email
            When(cmd => !cmd.ReassignedUserId.HasValue || cmd.ReassignedUserId.Value == Guid.Empty, () =>
            {
                RuleFor(cmd => cmd.NewAdminEmail)
                    .NotEmpty().WithMessage("Email của Quản trị viên mới không được để trống.")
                    .EmailAddress().WithMessage("Định dạng email của Quản trị viên mới không hợp lệ.");

                RuleFor(cmd => cmd.NewAdminFirstName)
                    .NotEmpty().WithMessage("Tên của Quản trị viên mới không được để trống.")
                    .MaximumLength(50).WithMessage("Tên không được vượt quá 50 ký tự.");

                RuleFor(cmd => cmd.NewAdminLastName)
                    .NotEmpty().WithMessage("Họ của Quản trị viên mới không được để trống.")
                    .MaximumLength(50).WithMessage("Họ không được vượt quá 50 ký tự.");

                RuleFor(cmd => cmd.NewAdminPhoneNumber)
                    .MaximumLength(20).WithMessage("Số điện thoại không được vượt quá 20 ký tự.")
                    .When(cmd => !string.IsNullOrWhiteSpace(cmd.NewAdminPhoneNumber));
            });
        });

        RuleFor(cmd => cmd.Reason)
            .MaximumLength(500).WithMessage("Lý do chuyển giao không được vượt quá 500 ký tự.")
            .When(cmd => !string.IsNullOrWhiteSpace(cmd.Reason));
    }
}
