using FluentValidation;

namespace CleanArchCqrs.Application.Features.DocumentSubmission.Commands.UpdateDocumentMetadata;

public class UpdateDocumentMetadataCommandValidator : AbstractValidator<UpdateDocumentMetadataCommand>
{
    public UpdateDocumentMetadataCommandValidator()
    {
        RuleFor(v => v.FileId)
            .NotEmpty()
            .WithMessage("Mã định danh tệp tin không được để trống.");

        RuleFor(v => v.Title)
            .NotEmpty()
            .WithMessage("Tiêu đề tài liệu là bắt buộc.")
            .MaximumLength(255)
            .WithMessage("Tiêu đề tài liệu không được vượt quá 255 ký tự.");

        RuleFor(v => v.OtherTitle)
            .MaximumLength(255)
            .WithMessage("Tiêu đề phụ không được vượt quá 255 ký tự.");

        RuleFor(v => v.IssueYear)
            .InclusiveBetween(1000, 2100)
            .WithMessage("Năm phát hành tài liệu không hợp lệ.");

        RuleFor(v => v.IssueMonth)
            .InclusiveBetween(1, 12)
            .When(v => v.IssueMonth.HasValue)
            .WithMessage("Tháng phát hành phải từ 1 đến 12.");

        RuleFor(v => v.IssueDay)
            .InclusiveBetween(1, 31)
            .When(v => v.IssueDay.HasValue)
            .WithMessage("Ngày phát hành phải từ 1 đến 31.");

        RuleFor(v => v.Keywords)
            .MaximumLength(500)
            .WithMessage("Danh sách từ khóa không được vượt quá 500 ký tự.");

        RuleFor(v => v.Abstract)
            .MaximumLength(4000)
            .WithMessage("Tóm tắt tài liệu không được vượt quá 4000 ký tự.");

        RuleFor(v => v.Description)
            .MaximumLength(2000)
            .WithMessage("Ghi chú mô tả không được vượt quá 2000 ký tự.");
    }
}

