using FluentValidation;

namespace CleanArchCqrs.Application.Features.DocumentSubmission.Commands.InitDocumentSubmission;

public class InitDocumentSubmissionCommandValidator : AbstractValidator<InitDocumentSubmissionCommand>
{
    public InitDocumentSubmissionCommandValidator()
    {
        RuleFor(v => v.FileName)
            .NotEmpty().WithMessage("Tên tệp tin không được để trống.")
            .MaximumLength(255).WithMessage("Tên tệp tin không được vượt quá 255 ký tự.");

        RuleFor(v => v.FileSize)
            .GreaterThan(0).WithMessage("Kích thước tệp tin phải lớn hơn 0 bytes.")
            .LessThanOrEqualTo(5L * 1024 * 1024 * 1024).WithMessage("Kích thước tệp tin không được vượt quá 5 GB.");

        RuleFor(v => v.Metadata)
            .NotNull().WithMessage("Siêu dữ liệu tài liệu là bắt buộc.");

        When(v => v.Metadata != null, () =>
        {
            RuleFor(v => v.Metadata.Title)
                .NotEmpty().WithMessage("Tiêu đề tài liệu là bắt buộc.")
                .MaximumLength(255).WithMessage("Tiêu đề tài liệu không được vượt quá 255 ký tự.");

            RuleFor(v => v.Metadata.OtherTitle)
                .MaximumLength(255).WithMessage("Tiêu đề phụ không được vượt quá 255 ký tự.");

            RuleFor(v => v.Metadata.IssueYear)
                .InclusiveBetween(1000, 2100).WithMessage("Năm phát hành tài liệu không hợp lệ.");

            RuleFor(v => v.Metadata.IssueMonth)
                .InclusiveBetween(1, 12).When(v => v.Metadata.IssueMonth.HasValue)
                .WithMessage("Tháng phát hành phải từ 1 đến 12.");

            RuleFor(v => v.Metadata.IssueDay)
                .InclusiveBetween(1, 31).When(v => v.Metadata.IssueDay.HasValue)
                .WithMessage("Ngày phát hành phải từ 1 đến 31.");

            RuleFor(v => v.Metadata.Keywords)
                .MaximumLength(500).WithMessage("Danh sách từ khóa không được vượt quá 500 ký tự.");

            RuleFor(v => v.Metadata.Abstract)
                .MaximumLength(4000).WithMessage("Tóm tắt tài liệu không được vượt quá 4000 ký tự.");

            RuleFor(v => v.Metadata.Description)
                .MaximumLength(2000).WithMessage("Ghi chú mô tả không được vượt quá 2000 ký tự.");

            RuleFor(v => v.Metadata.RetentionDays)
                .GreaterThan(0).WithMessage("Số ngày lưu trữ phải lớn hơn 0.");
        });
    }
}
