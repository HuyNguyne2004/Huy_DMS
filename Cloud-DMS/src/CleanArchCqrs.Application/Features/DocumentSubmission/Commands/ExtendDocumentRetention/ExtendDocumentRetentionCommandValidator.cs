using FluentValidation;

namespace CleanArchCqrs.Application.Features.DocumentSubmission.Commands.ExtendDocumentRetention;

public class ExtendDocumentRetentionCommandValidator : AbstractValidator<ExtendDocumentRetentionCommand>
{
    public ExtendDocumentRetentionCommandValidator()
    {
        RuleFor(v => v.FileId)
            .NotEmpty()
            .WithMessage("Mã định danh tệp tin không được để trống.");

        RuleFor(v => v.AdditionalDays)
            .GreaterThan(0)
            .WithMessage("Số ngày gia hạn thêm phải lớn hơn 0.")
            .LessThanOrEqualTo(3650)
            .WithMessage("Số ngày gia hạn tối đa là 3650 ngày (10 năm).");
    }
}

