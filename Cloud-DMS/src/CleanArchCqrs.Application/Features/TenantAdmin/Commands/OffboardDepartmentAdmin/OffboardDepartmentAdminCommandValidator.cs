using FluentValidation;

namespace CleanArchCqrs.Application.Features.TenantAdmin.Commands.OffboardDepartmentAdmin;

public class OffboardDepartmentAdminCommandValidator : AbstractValidator<OffboardDepartmentAdminCommand>
{
    public OffboardDepartmentAdminCommandValidator()
    {
        RuleFor(v => v.TenantId)
            .NotEmpty().WithMessage("TenantId không được để trống.");

        RuleFor(v => v.DepartmentAdminId)
            .NotEmpty().WithMessage("DepartmentAdminId không được để trống.");

        // Khi Scenario được chỉ định rõ ràng:
        When(cmd => cmd.Scenario.HasValue, () =>
        {
            RuleFor(cmd => cmd.Scenario!.Value)
                .IsInEnum().WithMessage("Hình thức bàn giao không hợp lệ.");

            When(cmd => cmd.Scenario == DepartmentAdminOffboardScenario.InviteNewLead, () =>
            {
                RuleFor(cmd => cmd.NewAdminEmail)
                    .NotEmpty().WithMessage("Email của Trưởng phòng mới không được để trống.")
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

            When(cmd => cmd.Scenario == DepartmentAdminOffboardScenario.DesignatedEmployee, () =>
            {
                RuleFor(cmd => cmd.TargetUserId)
                    .NotEmpty().WithMessage("Vui lòng chọn nhân viên trong phòng ban để thăng chức.")
                    .Must((cmd, targetId) => targetId != cmd.DepartmentAdminId)
                    .WithMessage("Không thể tự bàn giao dữ liệu cho chính người đang nghỉ việc.");
            });

            When(cmd => cmd.Scenario == DepartmentAdminOffboardScenario.InterimHold, () =>
            {
                When(cmd => cmd.TargetUserId.HasValue && cmd.TargetUserId.Value != Guid.Empty, () =>
                {
                    RuleFor(cmd => cmd.TargetUserId!.Value)
                        .Must((cmd, targetId) => cmd.DepartmentAdminId != targetId)
                        .WithMessage("Không thể tự bàn giao dữ liệu cho chính người đang nghỉ việc.");
                });
            });
        });

        // Khi Scenario không truyền (fallback suy diễn ngầm theo legacy contract):
        When(cmd => !cmd.Scenario.HasValue, () =>
        {
            // Bắt buộc chọn đúng 1 trong 2: TargetUserId HOẶC NewAdminEmail
            RuleFor(cmd => cmd)
                .Must(cmd => (cmd.TargetUserId.HasValue && cmd.TargetUserId.Value != Guid.Empty) ^ !string.IsNullOrWhiteSpace(cmd.NewAdminEmail))
                .WithMessage("Vui lòng chọn duy nhất một hình thức: Chỉ định người tiếp nhận có sẵn hoặc Mời Trưởng phòng mới qua Email.");

            When(cmd => cmd.TargetUserId.HasValue && cmd.TargetUserId.Value != Guid.Empty, () =>
            {
                RuleFor(cmd => cmd.TargetUserId!.Value)
                    .Must((cmd, targetId) => cmd.DepartmentAdminId != targetId)
                    .WithMessage("Không thể tự bàn giao dữ liệu cho chính người đang nghỉ việc.");
            });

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
        });

        RuleFor(v => v.HandoverReason)
            .MaximumLength(500).WithMessage("Lý do bàn giao không được vượt quá 500 ký tự.")
            .When(v => !string.IsNullOrEmpty(v.HandoverReason));
    }
}
