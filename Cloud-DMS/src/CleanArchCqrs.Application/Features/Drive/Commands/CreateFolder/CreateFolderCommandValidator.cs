using CleanArchCqrs.Application.Features.Drive.Services;
using FluentValidation;

namespace CleanArchCqrs.Application.Features.Drive.Commands.CreateFolder;

public sealed class CreateFolderCommandValidator : AbstractValidator<CreateFolderCommand>
{
    public CreateFolderCommandValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("Tên thư mục không hợp lệ.")
            .Must(name => FolderNameRules.Validate(name) == null)
            .WithMessage("Tên thư mục không hợp lệ.");
    }
}
