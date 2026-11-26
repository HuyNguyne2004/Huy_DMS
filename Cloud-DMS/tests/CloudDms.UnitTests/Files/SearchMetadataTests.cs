using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Application.Features.DocumentSubmission.DTOs;
using CleanArchCqrs.Application.Features.Files.DTOs;
using CleanArchCqrs.Application.Features.Files.Queries.SearchFiles;
using CleanArchCqrs.Domain.Entities;
using Xunit;

namespace CloudDms.UnitTests.Files;

public sealed class SearchMetadataTests
{
    [Fact]
    public void SearchFileItem_SupportsMetadataFields()
    {
        var fileId = Guid.NewGuid();
        var item = new SearchFileItem(
            FileId: fileId,
            Name: "luan_van_tot_nghiep.pdf",
            ContentType: "application/pdf",
            SizeBytes: 1024000,
            DocumentVersion: 1,
            Score: 18.5,
            Sources: new[] { "keyword" },
            Snippet: "Tom tat de tai nghien cuu ve AI va Dien toan dam may",
            Title: "Nghien Cuu Ung Dung AI Trong He Thong Luu Tru",
            Author: "Tran Van B",
            Keywords: "AI, Cloud, DMS"
        );

        Assert.Equal(fileId, item.FileId);
        Assert.Equal("luan_van_tot_nghiep.pdf", item.Name);
        Assert.Equal("Nghien Cuu Ung Dung AI Trong He Thong Luu Tru", item.Title);
        Assert.Equal("Tran Van B", item.Author);
        Assert.Equal("AI, Cloud, DMS", item.Keywords);
        Assert.Equal("Tom tat de tai nghien cuu ve AI va Dien toan dam may", item.Snippet);
        Assert.Equal(18.5, item.Score);
    }

    [Fact]
    public void SearchFileItem_DefaultsMetadataFieldsToNull()
    {
        var fileId = Guid.NewGuid();
        var item = new SearchFileItem(
            FileId: fileId,
            Name: "plain_file.txt",
            ContentType: "text/plain",
            SizeBytes: 500,
            DocumentVersion: 1,
            Score: 10.0,
            Sources: new[] { "keyword" },
            Snippet: null
        );

        Assert.Null(item.Title);
        Assert.Null(item.Author);
        Assert.Null(item.Keywords);
        Assert.Null(item.Snippet);
    }

    [Fact]
    public void ReciprocalRankFusion_RanksHigherMetadataMatchesFirst()
    {
        var titleMatch = new SearchCandidate(Guid.NewGuid(), 1, null, null, 25.0, "keyword", null);
        var bodyMatch = new SearchCandidate(Guid.NewGuid(), 1, Guid.NewGuid(), 0, 1.5, "keyword", null);
        var lowMatch = new SearchCandidate(Guid.NewGuid(), 1, null, null, 0.5, "keyword", null);

        var ranked = ReciprocalRankFusion.Rank(new[] { lowMatch, titleMatch, bodyMatch });

        Assert.Equal(3, ranked.Count);
        // The title match candidate (score 25.0) must be rank 1
        Assert.Equal(titleMatch.FileId, ranked[0].FileId);
        Assert.Equal(bodyMatch.FileId, ranked[1].FileId);
        Assert.Equal(lowMatch.FileId, ranked[2].FileId);
    }

    [Fact]
    public void FileEntryDto_PreservesMetadataDto()
    {
        var fileId = Guid.NewGuid();
        var metaId = Guid.NewGuid();
        var metadataDto = new FileMetadataDto(
            Id: metaId,
            FileEntryId: fileId,
            Author: "Le Thi C",
            Title: "Bao Cao Tai Chinh Quy 4",
            OtherTitle: "BCTC 2026",
            IssueYear: 2026,
            IssueMonth: 10,
            IssueDay: 30,
            Keywords: "Finance, Report",
            Abstract: "Bao cao tinh hinh tai chinh",
            Description: "Luu hanh noi bo"
        );

        var dto = new FileEntryDto(
            Id: fileId,
            TenantId: Guid.NewGuid(),
            OwnerId: Guid.NewGuid(),
            OwnerName: "Le Thi C",
            FolderId: null,
            Name: "bctc_q4.xlsx",
            StorageKey: "tenant/1/bctc.xlsx",
            ContentType: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            SizeBytes: 204800,
            Hash: "hash123",
            ScanStatus: "Clean",
            StorageProviderId: null,
            StorageProviderName: null,
            StorageProviderType: null,
            CreatedAt: DateTime.UtcNow,
            Metadata: metadataDto
        );

        Assert.NotNull(dto.Metadata);
        Assert.Equal("Bao Cao Tai Chinh Quy 4", dto.Metadata.Title);
        Assert.Equal("Le Thi C", dto.Metadata.Author);
        Assert.Equal("Finance, Report", dto.Metadata.Keywords);
        Assert.Equal("BCTC 2026", dto.Metadata.OtherTitle);
    }
}

