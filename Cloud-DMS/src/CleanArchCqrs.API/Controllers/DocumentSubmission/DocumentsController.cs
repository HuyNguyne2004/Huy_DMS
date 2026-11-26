using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.DocumentSubmission.Commands.CompleteDocumentSubmission;
using CleanArchCqrs.Application.Features.DocumentSubmission.Commands.ExtendDocumentRetention;
using CleanArchCqrs.Application.Features.DocumentSubmission.Commands.InitDocumentSubmission;
using CleanArchCqrs.Application.Features.DocumentSubmission.Commands.ReplaceDocumentFile;
using CleanArchCqrs.Application.Features.DocumentSubmission.Commands.UpdateDocumentMetadata;
using CleanArchCqrs.Application.Features.DocumentSubmission.Commands.UploadDocumentWithMetadata;
using CleanArchCqrs.Application.Features.DocumentSubmission.DTOs;
using CleanArchCqrs.Application.Features.DocumentSubmission.Queries.GetDocumentDetails;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CleanArchCqrs.API.Controllers.DocumentSubmission;

[ApiController]
[Route("api/documents")]
public class DocumentsController : ApiControllerBase
{
    /// <summary>
    /// Nộp tài liệu nguyên tử 1 bước kèm tệp đính kèm và siêu dữ liệu mô tả (Single-Action Upload).
    /// </summary>
    [HttpPost("upload-with-metadata")]
    [Authorize(Policy = "file.upload")]
    [Consumes("multipart/form-data")]
    [ProducesResponseType(typeof(Result<DocumentSubmissionResultDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult> UploadWithMetadata([FromForm] UploadDocumentWithMetadataRequest request)
    {
        if (request.File == null || request.File.Length == 0)
        {
            return BadRequest(Result.Failure("Tệp tài liệu đính kèm là bắt buộc."));
        }

        using var stream = request.File.OpenReadStream();
        Guid? folderId = null;
        if (!string.IsNullOrWhiteSpace(request.FolderId) && Guid.TryParse(request.FolderId, out var parsedGuid))
        {
            folderId = parsedGuid;
        }

        var command = new UploadDocumentWithMetadataCommand
        {
            FileStream = stream,
            FileName = request.File.FileName,
            ContentType = string.IsNullOrWhiteSpace(request.File.ContentType) ? "application/octet-stream" : request.File.ContentType,
            FileSize = request.File.Length,
            Title = request.Title,
            OtherTitle = request.OtherTitle,
            IssueYear = request.IssueYear,
            IssueMonth = request.IssueMonth,
            IssueDay = request.IssueDay,
            Keywords = request.Keywords,
            Abstract = request.Abstract,
            Description = request.Description,
            RetentionDays = request.RetentionDays,
            FolderId = folderId
        };

        var result = await Sender.Send(command);
        if (!result.IsSuccess)
        {
            return BadRequest(result);
        }

        return StatusCode(StatusCodes.Status201Created, result);
    }

    /// <summary>
    /// Thay thế tệp mới cho tài liệu (xóa sạch tệp cũ trên Cloud S3, bảo toàn 100% siêu dữ liệu).
    /// </summary>
    [HttpPut("{id:guid}/replace-file")]
    [Authorize(Policy = "file.upload")]
    [Consumes("multipart/form-data")]
    [ProducesResponseType(typeof(Result<DocumentFileReplacedDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status404NotFound)]
    public async Task<ActionResult> ReplaceFile(Guid id, IFormFile newFile)
    {
        if (newFile == null || newFile.Length == 0)
        {
            return BadRequest(Result.Failure("Tệp tin mới thay thế là bắt buộc."));
        }

        using var stream = newFile.OpenReadStream();
        var command = new ReplaceDocumentFileCommand(
            id,
            stream,
            newFile.FileName,
            string.IsNullOrWhiteSpace(newFile.ContentType) ? "application/octet-stream" : newFile.ContentType,
            newFile.Length);

        var result = await Sender.Send(command);
        return HandleResult(result);
    }

    /// <summary>
    /// Chỉnh sửa siêu dữ liệu mô tả tài liệu (giữ nguyên 100% tệp vật lý trên Cloud S3).
    /// </summary>
    [HttpPut("{id:guid}/metadata")]
    [Authorize(Policy = "file.upload")]
    [ProducesResponseType(typeof(Result), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status404NotFound)]
    public async Task<ActionResult> UpdateMetadata(Guid id, [FromBody] UpdateDocumentMetadataRequest request)
    {
        var command = new UpdateDocumentMetadataCommand(
            id,
            request.Title,
            request.OtherTitle,
            request.IssueYear,
            request.IssueMonth,
            request.IssueDay,
            request.Keywords,
            request.Abstract,
            request.Description);

        var result = await Sender.Send(command);
        return HandleResult(result);
    }

    /// <summary>
    /// Lấy chi tiết tài liệu kèm toàn bộ siêu dữ liệu mô tả.
    /// </summary>
    [HttpGet("{id:guid}")]
    [Authorize(Policy = "file.read")]
    [ProducesResponseType(typeof(Result<DocumentDetailsDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status404NotFound)]
    public async Task<ActionResult> GetDetails(Guid id)
    {
        var query = new GetDocumentDetailsQuery(id);
        var result = await Sender.Send(query);
        return HandleResult(result);
    }

    /// <summary>
    /// Chủ sở hữu gia hạn thời gian lưu trữ cho tệp tin (Uploader-Driven Retention Extension).
    /// </summary>
    [HttpPost("~/api/files/{id:guid}/extend-retention")]
    [Authorize(Policy = "file.upload")]
    [ProducesResponseType(typeof(Result<DateTimeOffset>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult> ExtendRetention(Guid id, [FromBody] ExtendRetentionRequest request)
    {
        var command = new ExtendDocumentRetentionCommand(id, request.AdditionalDays);
        var result = await Sender.Send(command);
        return HandleResult(result);
    }

    /// <summary>
    /// Khởi tạo phiên nộp tài liệu dung lượng lớn theo Session-First Architecture.
    /// Kiểm tra tính hợp lệ của siêu dữ liệu ngay lập tức và cấp phiên upload.
    /// </summary>
    [HttpPost("init-submission")]
    [Authorize(Policy = "file.upload")]
    [ProducesResponseType(typeof(Result<InitDocumentSubmissionResultDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> InitSubmission([FromBody] InitDocumentSubmissionRequest request)
    {
        Guid? folderId = null;
        if (!string.IsNullOrWhiteSpace(request.FolderId) && Guid.TryParse(request.FolderId, out var parsedGuid))
        {
            folderId = parsedGuid;
        }

        var metadataDto = new DocumentMetadataDto(
            Title: request.Title,
            OtherTitle: request.OtherTitle,
            IssueYear: request.IssueYear,
            IssueMonth: request.IssueMonth,
            IssueDay: request.IssueDay,
            Author: request.Author,
            Keywords: request.Keywords,
            Abstract: request.Abstract,
            Description: request.Description,
            RetentionDays: request.RetentionDays.HasValue && request.RetentionDays.Value > 0 ? request.RetentionDays.Value : 30,
            FolderId: folderId
        );

        var command = new InitDocumentSubmissionCommand
        {
            FileName = request.FileName,
            FileSize = request.FileSize,
            ContentType = request.ContentType,
            Metadata = metadataDto
        };

        var result = await Sender.Send(command);
        if (!result.IsSuccess)
        {
            return BadRequest(result);
        }

        return StatusCode(StatusCodes.Status201Created, result);
    }

    /// <summary>
    /// Hoàn tất phiên nộp tài liệu dung lượng lớn (ghép tệp trên Cloud và kích hoạt siêu dữ liệu FileMetadata).
    /// </summary>
    [HttpPost("submissions/{sessionId:guid}/complete")]
    [Authorize(Policy = "file.upload")]
    [ProducesResponseType(typeof(Result<DocumentSubmissionResultDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status404NotFound)]
    public async Task<ActionResult> CompleteSubmission(Guid sessionId, [FromBody] CompleteDocumentSubmissionRequest? request)
    {
        var command = new CompleteDocumentSubmissionCommand(
            SessionId: sessionId,
            Parts: request?.Parts,
            ExternalCloudFileId: request?.ExternalCloudFileId
        );

        var result = await Sender.Send(command);
        return HandleResult(result);
    }
}

public record InitDocumentSubmissionRequest
{
    public required string FileName { get; init; }
    public required long FileSize { get; init; }
    public string? ContentType { get; init; }
    public required string Title { get; init; }
    public string? OtherTitle { get; init; }
    public required int IssueYear { get; init; }
    public int? IssueMonth { get; init; }
    public int? IssueDay { get; init; }
    public string? Author { get; init; }
    public string? Keywords { get; init; }
    public string? Abstract { get; init; }
    public string? Description { get; init; }
    public int? RetentionDays { get; init; }
    public string? FolderId { get; init; }
}

public record CompleteDocumentSubmissionRequest(
    IReadOnlyList<CleanArchCqrs.Application.Common.Interfaces.MultipartPart>? Parts = null,
    string? ExternalCloudFileId = null
);

public record UploadDocumentWithMetadataRequest
{
    public required IFormFile File { get; init; }
    public required string Title { get; init; }
    public string? OtherTitle { get; init; }
    public required int IssueYear { get; init; }
    public int? IssueMonth { get; init; }
    public int? IssueDay { get; init; }
    public string? Keywords { get; init; }
    public string? Abstract { get; init; }
    public string? Description { get; init; }
    public int? RetentionDays { get; init; }
    public string? FolderId { get; init; }
}

public record UpdateDocumentMetadataRequest(
    string Title,
    string? OtherTitle,
    int IssueYear,
    int? IssueMonth,
    int? IssueDay,
    string? Keywords,
    string? Abstract,
    string? Description
);

public record ExtendRetentionRequest(int AdditionalDays);
