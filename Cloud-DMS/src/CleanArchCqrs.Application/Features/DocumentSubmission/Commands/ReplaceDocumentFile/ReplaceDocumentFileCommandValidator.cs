using FluentValidation;

namespace CleanArchCqrs.Application.Features.DocumentSubmission.Commands.ReplaceDocumentFile;

public class ReplaceDocumentFileCommandValidator : AbstractValidator<ReplaceDocumentFileCommand>
{
    public ReplaceDocumentFileCommandValidator()
    {
        RuleFor(v => v.FileId)
            .NotEmpty()
            .WithMessage("Mã định danh tệp tin không được để trống.");

        RuleFor(v => v.NewFileStream)
            .NotNull()
            .WithMessage("Luồng dữ liệu tệp tin mới là bắt buộc.");

        RuleFor(v => v.NewFileSize)
            .GreaterThan(0)
            .WithMessage("Kích thước tệp tin mới phải lớn hơn 0 bytes.")
            .LessThanOrEqualTo(100L * 1024 * 1024)
            .WithMessage("Kích thước tệp tin mới không được vượt quá 100 MB.");

        RuleFor(v => v.NewFileName)
            .NotEmpty()
            .WithMessage("Tên tệp tin mới không được để trống.");
    }
}
