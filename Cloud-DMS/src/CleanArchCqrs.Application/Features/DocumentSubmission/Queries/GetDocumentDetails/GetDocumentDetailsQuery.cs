using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.DocumentSubmission.DTOs;
using MediatR;

namespace CleanArchCqrs.Application.Features.DocumentSubmission.Queries.GetDocumentDetails;

/// <summary>
/// Truy vấn chi tiết tài liệu kèm toàn bộ siêu dữ liệu mô tả.
/// </summary>
public record GetDocumentDetailsQuery(Guid FileId) : IRequest<Result<DocumentDetailsDto>>;

