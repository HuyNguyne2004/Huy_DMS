using FluentValidation;

namespace CleanArchCqrs.Application.Features.UserLifecycle.Commands.TransferEmployeeDepartment;

public sealed class TransferEmployeeDepartmentCommandValidator
    : AbstractValidator<TransferEmployeeDepartmentCommand>
{
    public TransferEmployeeDepartmentCommandValidator()
    {
        RuleFor(x => x.TenantId).NotEmpty();
        RuleFor(x => x.UserId).NotEmpty();
        RuleFor(x => x.TargetDepartmentId).NotEmpty();
    }
}
