using FluentValidation;

namespace CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.SetOwnDepartmentRetentionPolicy;

public class SetOwnDepartmentRetentionPolicyCommandValidator : AbstractValidator<SetOwnDepartmentRetentionPolicyCommand>
{
    public SetOwnDepartmentRetentionPolicyCommandValidator()
    {
        RuleFor(x => x.RetentionDays)
            .GreaterThan(0)
            .WithMessage("Thời hạn lưu trữ tệp tin phòng ban phải lớn hơn 0 ngày.");
    }
}

