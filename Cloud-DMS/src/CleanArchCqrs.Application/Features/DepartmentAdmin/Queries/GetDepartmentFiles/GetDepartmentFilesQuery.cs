using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.DepartmentAdmin.DTOs;
using MediatR;

namespace CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentFiles;

public record GetDepartmentFilesQuery : IRequest<Result<DepartmentStorageSummaryDto>>
{
    public Guid DepartmentId { get; init; }
    public Guid? FolderId { get; init; }
    public int PageNumber { get; init; } = 1;
    public int PageSize { get; init; } = 20;
    public string? SearchTerm { get; init; }
}
