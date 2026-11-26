using FluentValidation;

namespace CleanArchCqrs.Application.Features.Quota.Commands.RejectQuotaRequest;

public class RejectQuotaRequestCommandValidator : AbstractValidator<RejectQuotaRequestCommand>
{
    public RejectQuotaRequestCommandValidator()
    {
        RuleFor(v => v.RequestId)
            .NotEmpty().WithMessage("Mã yêu cầu (RequestId) không hợp lệ.");

        // BR-07: từ chối bắt buộc có lý do. Giới hạn 1000 ký tự khớp cột RejectionReason.
        RuleFor(v => v.RejectionReason)
            .NotEmpty().WithMessage("Lý do từ chối (RejectionReason) không được để trống.")
            .MaximumLength(1000).WithMessage("Lý do từ chối không được vượt quá 1000 ký tự.");
    }
}
