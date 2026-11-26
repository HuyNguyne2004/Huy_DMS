using CleanArchCqrs.Application.Common.Models;
using MediatR;

namespace CleanArchCqrs.Application.Features.DocumentSubmission.Commands.ExtendDocumentRetention;

/// <summary>
/// Lệnh gia hạn thời hạn lưu trữ tệp tin (Uploader / Owner chủ động gia hạn).
/// </summary>
public record ExtendDocumentRetentionCommand(
    Guid FileId,
    int AdditionalDays
) : IRequest<Result<DateTimeOffset>>;

