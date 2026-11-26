using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Users.DTOs;
using MediatR;

namespace CleanArchCqrs.Application.Features.Users.Queries.GetMyFiles;

public record GetMyFilesQuery : IRequest<Result<MyFilesResultDto>>
{
    public Guid? FolderId { get; init; }
    public string? Filter { get; init; }
    public string? SearchTerm { get; init; }
    public int PageNumber { get; init; } = 1;
    public int PageSize { get; init; } = 50;
}
