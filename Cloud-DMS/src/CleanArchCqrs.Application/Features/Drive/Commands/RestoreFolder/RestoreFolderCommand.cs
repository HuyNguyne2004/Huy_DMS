using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.DTOs;
using MediatR;

namespace CleanArchCqrs.Application.Features.Drive.Commands.RestoreFolder;

public sealed record RestoreFolderCommand(Guid FolderId) : IRequest<Result<FolderDto>>;
