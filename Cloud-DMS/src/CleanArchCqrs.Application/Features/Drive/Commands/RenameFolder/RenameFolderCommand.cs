using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.DTOs;
using MediatR;

namespace CleanArchCqrs.Application.Features.Drive.Commands.RenameFolder;

public sealed record RenameFolderCommand(Guid FolderId, string Name) : IRequest<Result<FolderDto>>;
