using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.DTOs;
using MediatR;

namespace CleanArchCqrs.Application.Features.Drive.Commands.MoveFolder;

public sealed record MoveFolderCommand(Guid FolderId, Guid? TargetParentFolderId) : IRequest<Result<FolderDto>>;
