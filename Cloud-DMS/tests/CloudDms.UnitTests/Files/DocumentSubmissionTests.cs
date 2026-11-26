using CleanArchCqrs.Application.Features.DocumentSubmission.Commands.ExtendDocumentRetention;
using CleanArchCqrs.Application.Features.DocumentSubmission.Commands.InitDocumentSubmission;
using CleanArchCqrs.Application.Features.DocumentSubmission.Commands.ReplaceDocumentFile;
using CleanArchCqrs.Application.Features.DocumentSubmission.Commands.UpdateDocumentMetadata;
using CleanArchCqrs.Application.Features.DocumentSubmission.Commands.UploadDocumentWithMetadata;
using CleanArchCqrs.Application.Features.DocumentSubmission.DTOs;
using CleanArchCqrs.Domain.Entities;
using Xunit;

namespace CloudDms.UnitTests.Files;

public sealed class DocumentSubmissionTests
{
    [Fact]
    public void FileMetadata_ShouldHaveAllRequiredProperties()
    {
        var metadata = new FileMetadata
        {
            FileEntryId = Guid.NewGuid(),
            Author = "Nguyen Van A",
            Title = "Tai Lieu Nghien Cuu Khoa Hoc",
            OtherTitle = "Ban Thao So 1",
            IssueYear = 2026,
            IssueMonth = 11,
            IssueDay = 3,
            Keywords = "AI, Cloud, Clean Architecture",
            Abstract = "Tom tat noi dung de tai nghien cuu",
            Description = "Ghi chu bo sung"
        };

        Assert.Equal("Nguyen Van A", metadata.Author);
        Assert.Equal("Tai Lieu Nghien Cuu Khoa Hoc", metadata.Title);
        Assert.Equal(2026, metadata.IssueYear);
        Assert.Equal(11, metadata.IssueMonth);
        Assert.Equal(3, metadata.IssueDay);
        Assert.Equal("AI, Cloud, Clean Architecture", metadata.Keywords);
        Assert.Equal("Tom tat noi dung de tai nghien cuu", metadata.Abstract);
        Assert.Equal("Ghi chu bo sung", metadata.Description);
    }

    [Fact]
    public void FileEntry_ShouldHaveMetadataNavigationProperty()
    {
        var fileEntry = new FileEntry();
        var metadataProp = typeof(FileEntry).GetProperty("Metadata");

        Assert.NotNull(metadataProp);
        Assert.Equal(typeof(FileMetadata), metadataProp.PropertyType);
        Assert.Null(fileEntry.Metadata);
    }

    [Fact]
    public void UploadDocumentWithMetadataCommandValidator_RequiresValidFields()
    {
        var validator = new UploadDocumentWithMetadataCommandValidator();

        // 1. Invalid command: Title empty, IssueYear invalid, FileStream null
        var invalidCommand = new UploadDocumentWithMetadataCommand
        {
            FileStream = null!,
            FileName = string.Empty,
            ContentType = string.Empty,
            FileSize = 0,
            Title = string.Empty,
            IssueYear = 999,
            RetentionDays = -1
        };

        var invalidResult = validator.Validate(invalidCommand);
        Assert.False(invalidResult.IsValid);
        Assert.Contains(invalidResult.Errors, e => e.PropertyName == nameof(UploadDocumentWithMetadataCommand.Title));
        Assert.Contains(invalidResult.Errors, e => e.PropertyName == nameof(UploadDocumentWithMetadataCommand.IssueYear));
        Assert.Contains(invalidResult.Errors, e => e.PropertyName == nameof(UploadDocumentWithMetadataCommand.RetentionDays));
    }

    [Fact]
    public void ReplaceDocumentFileCommandValidator_RequiresValidFileIdAndNewFile()
    {
        var validator = new ReplaceDocumentFileCommandValidator();

        var invalidCommand = new ReplaceDocumentFileCommand(Guid.Empty, null!, string.Empty, string.Empty, 0);
        var invalidResult = validator.Validate(invalidCommand);

        Assert.False(invalidResult.IsValid);
        Assert.Contains(invalidResult.Errors, e => e.PropertyName == nameof(ReplaceDocumentFileCommand.FileId));
        Assert.Contains(invalidResult.Errors, e => e.PropertyName == nameof(ReplaceDocumentFileCommand.NewFileStream));
        Assert.Contains(invalidResult.Errors, e => e.PropertyName == nameof(ReplaceDocumentFileCommand.NewFileSize));
    }

    [Fact]
    public void UpdateDocumentMetadataCommandValidator_ValidatesTitleAndYear()
    {
        var validator = new UpdateDocumentMetadataCommandValidator();

        var invalidCommand = new UpdateDocumentMetadataCommand(
            FileId: Guid.Empty,
            Title: string.Empty,
            OtherTitle: null,
            IssueYear: 500,
            IssueMonth: 15,
            IssueDay: 40,
            Keywords: null,
            Abstract: null,
            Description: null
        );

        var result = validator.Validate(invalidCommand);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(UpdateDocumentMetadataCommand.FileId));
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(UpdateDocumentMetadataCommand.Title));
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(UpdateDocumentMetadataCommand.IssueYear));
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(UpdateDocumentMetadataCommand.IssueMonth));
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(UpdateDocumentMetadataCommand.IssueDay));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(-5, false)]
    [InlineData(3651, false)]
    [InlineData(1, true)]
    [InlineData(30, true)]
    [InlineData(365, true)]
    public void ExtendDocumentRetentionCommandValidator_ValidatesPositiveAdditionalDays(int days, bool expectedValid)
    {
        var validator = new ExtendDocumentRetentionCommandValidator();
        var command = new ExtendDocumentRetentionCommand(Guid.NewGuid(), days);

        var result = validator.Validate(command);
        Assert.Equal(expectedValid, result.IsValid);
    }

    [Fact]
    public void DocumentSubmissionResultDto_StoresValuesCorrectly()
    {
        var docId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var expiresAt = DateTimeOffset.UtcNow.AddDays(90);

        var dto = new DocumentSubmissionResultDto(
            docId,
            fileId,
            "Luan Van Thac Si",
            "Tran Van B",
            1024L,
            "application/pdf",
            now,
            expiresAt,
            90
        );

        Assert.Equal(docId, dto.DocumentId);
        Assert.Equal(fileId, dto.FileEntryId);
        Assert.Equal("Luan Van Thac Si", dto.Title);
        Assert.Equal("Tran Van B", dto.Author);
        Assert.Equal(1024L, dto.SizeBytes);
        Assert.Equal("application/pdf", dto.ContentType);
        Assert.Equal(now, dto.CreatedAt);
        Assert.Equal(expiresAt, dto.ExpiresAt);
        Assert.Equal(90, dto.RetentionDays);
    }

    [Fact]
    public void InitDocumentSubmissionCommandValidator_RequiresValidMetadataAndFileSize()
    {
        var validator = new InitDocumentSubmissionCommandValidator();

        // 1. Invalid: Empty Title, Negative Size, Invalid Year
        var invalidCmd = new InitDocumentSubmissionCommand
        {
            FileName = "large_dataset.zip",
            FileSize = -1,
            Metadata = new DocumentMetadataDto(
                Title: string.Empty,
                OtherTitle: null,
                IssueYear: 999,
                IssueMonth: 13,
                IssueDay: 32,
                Author: null,
                Keywords: null,
                Abstract: null,
                Description: null,
                RetentionDays: 0,
                FolderId: null
            )
        };

        var invalidResult = validator.Validate(invalidCmd);
        Assert.False(invalidResult.IsValid);
        Assert.Contains(invalidResult.Errors, e => e.PropertyName == "FileSize");
        Assert.Contains(invalidResult.Errors, e => e.PropertyName == "Metadata.Title");
        Assert.Contains(invalidResult.Errors, e => e.PropertyName == "Metadata.IssueYear");
        Assert.Contains(invalidResult.Errors, e => e.PropertyName == "Metadata.IssueMonth");
        Assert.Contains(invalidResult.Errors, e => e.PropertyName == "Metadata.IssueDay");
        Assert.Contains(invalidResult.Errors, e => e.PropertyName == "Metadata.RetentionDays");

        // 2. Valid: 150MB file with valid metadata
        var validCmd = new InitDocumentSubmissionCommand
        {
            FileName = "large_dataset.zip",
            FileSize = 150L * 1024 * 1024,
            Metadata = new DocumentMetadataDto(
                Title: "Tập dữ liệu huấn luyện AI 2026",
                OtherTitle: "Dataset v1",
                IssueYear: 2026,
                IssueMonth: 11,
                IssueDay: 18,
                Author: "Huy Nguyen",
                Keywords: "AI, Dataset, Large",
                Abstract: "Tập dữ liệu dung lượng lớn",
                Description: null,
                RetentionDays: 90,
                FolderId: null
            )
        };

        var validResult = validator.Validate(validCmd);
        Assert.True(validResult.IsValid);
    }
}
