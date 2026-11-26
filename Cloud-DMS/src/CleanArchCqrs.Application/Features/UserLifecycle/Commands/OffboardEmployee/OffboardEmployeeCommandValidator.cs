using FluentValidation;

namespace CleanArchCqrs.Application.Features.UserLifecycle.Commands.OffboardEmployee;

/// <summary>
/// Validator kiểm tra tính hợp lệ của yêu cầu vô hiệu hóa nhân viên phòng ban (OffboardEmployeeCommand).
/// </summary>
public class OffboardEmployeeCommandValidator : AbstractValidator<OffboardEmployeeCommand>
{
    public OffboardEmployeeCommandValidator()
    {
        RuleFor(v => v.TenantId)
            .NotEmpty().WithMessage("TenantId không được để trống.");

        RuleFor(v => v.EmployeeId)
            .NotEmpty().WithMessage("EmployeeId không được để trống.");

        // Bắt buộc chọn đúng duy nhất 1 trong 2: TargetUserId HOẶC NewEmployeeEmail (EARS-22)
        RuleFor(cmd => cmd)
            .Must(cmd => (cmd.TargetUserId.HasValue && cmd.TargetUserId.Value != Guid.Empty) ^ !string.IsNullOrWhiteSpace(cmd.NewEmployeeEmail))
            .WithMessage("Vui lòng chọn duy nhất một hình thức: Chỉ định người tiếp nhận có sẵn hoặc Mời nhân viên mới qua Email.");

        // Chặn tự bàn giao cho chính mình (EARS-20)
        When(cmd => cmd.TargetUserId.HasValue && cmd.TargetUserId.Value != Guid.Empty, () =>
        {
            RuleFor(cmd => cmd.TargetUserId!.Value)
                .Must((cmd, targetId) => cmd.EmployeeId != targetId)
                .WithMessage("Không thể tự bàn giao dữ liệu cho chính người đang nghỉ việc.");
        });

        // Xác thực dữ liệu khi mời nhân viên mới qua Gmail
        When(cmd => !string.IsNullOrWhiteSpace(cmd.NewEmployeeEmail), () =>
        {
            RuleFor(cmd => cmd.NewEmployeeEmail!)
                .EmailAddress().WithMessage("Định dạng email của nhân viên mới không hợp lệ.");

            RuleFor(cmd => cmd.NewEmployeeFirstName)
                .NotEmpty().WithMessage("Tên của nhân viên mới không được để trống.")
                .MaximumLength(50).WithMessage("Tên không được vượt quá 50 ký tự.");

            RuleFor(cmd => cmd.NewEmployeeLastName)
                .NotEmpty().WithMessage("Họ của nhân viên mới không được để trống.")
                .MaximumLength(50).WithMessage("Họ không được vượt quá 50 ký tự.");

            RuleFor(cmd => cmd.NewEmployeePhoneNumber)
                .MaximumLength(20).WithMessage("Số điện thoại không được vượt quá 20 ký tự.")
                .When(cmd => !string.IsNullOrWhiteSpace(cmd.NewEmployeePhoneNumber));
        });

        RuleFor(v => v.HandoverReason)
            .MaximumLength(500).WithMessage("Lý do bàn giao không được vượt quá 500 ký tự.")
            .When(v => !string.IsNullOrEmpty(v.HandoverReason));
    }
}

