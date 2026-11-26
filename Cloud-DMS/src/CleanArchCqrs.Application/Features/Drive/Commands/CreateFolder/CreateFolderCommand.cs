using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.DTOs;
using CleanArchCqrs.Domain.Enums;
using MediatR;

namespace CleanArchCqrs.Application.Features.Drive.Commands.CreateFolder;

public sealed record CreateFolderCommand(
    string Name,
    Guid? ParentFolderId,
    DriveKind Drive,
    Guid? DepartmentId) : IRequest<Result<FolderDto>>;
