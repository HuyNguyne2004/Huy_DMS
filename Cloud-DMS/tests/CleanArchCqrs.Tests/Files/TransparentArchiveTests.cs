using System.IO.Compression;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Files.Queries.DownloadFile;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Archives;
using CleanArchCqrs.Tests.Common;

namespace CleanArchCqrs.Tests.Files;

public class TransparentArchiveTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InspectorAcceptsStoredAndDeflatedSingleFileAndPreservesOriginalMetadata(bool store)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(new string('a', 1000));
        var built = await new ZipPackageBuilder().BuildAsync([new ArchiveSource("report.txt", () => new MemoryStream(bytes), bytes.Length)], [], store, default);
        await using var content = built.Content;
        var member = Assert.Single(TransparentArchiveInspector.Inspect(content, "file", "report.txt"));
        Assert.Equal("report.txt", member.Name);
        Assert.Equal(1000, member.SizeBytes);
        Assert.Throws<InvalidDataException>(() => TransparentArchiveInspector.Inspect(content, "file", "other.txt"));
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("/absolute.txt")]
    [InlineData("a\\outside.txt")]
    [InlineData("a.txt")]
    public void InspectorRejectsUnsafePathsOrDuplicateEntries(string path)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            zip.CreateEntry(path);
            if (path == "a.txt") zip.CreateEntry(path);
        }
        Assert.ThrowsAny<Exception>(() => TransparentArchiveInspector.Inspect(stream, "batch", "Uploaded files"));
    }

    [Fact]
    public async Task EmptyFolderManifestIsPreserved()
    {
        var built = await new ZipPackageBuilder().BuildAsync([], ["Project", "Project/empty"], false, default);
        await using var stream = built.Content;
        var manifest = TransparentArchiveInspector.Inspect(stream, "folder", "Project");
        Assert.Equal(2, manifest.Count);
        Assert.All(manifest, m => Assert.True(m.IsDirectory));
    }

    [Fact]
    public async Task DownloadExtractsTransparentFileButStreamsLegacyObjectsUnchanged()
    {
        using var db = TestDbContextFactory.Create();
        var current = new Mock<ICurrentUserService>();
        var tenant = new Tenant(Guid.NewGuid(), "Test", "TEST", 10000);
        db.Tenants.Add(tenant);
        current.Setup(x => x.TenantId).Returns(tenant.Id);
        var security = new FileReadFixture(db, current);
        var owner = current.Object.UserId!.Value;
        var provider = new StorageProvider { Id = Guid.NewGuid(), IsActive = true, Name = "Test" };
        var file = new FileEntry { Id = Guid.NewGuid(), TenantId = tenant.Id, OwnerId = owner,
            DriveOwnerId = owner, Name = "report.txt", ContentType = "text/plain", StorageKey = "object",
            StorageProviderId = provider.Id, ArchiveKind = "file", OriginalSizeBytes = 3 };
        db.StorageProviders.Add(provider); db.FileEntries.Add(file);
        db.FileContentVersions.Add(new FileContentVersion { TenantId = tenant.Id, FileId = file.Id,
            DocumentVersion = 1, ObjectKey = "object", ProviderId = provider.Id, SizeBytes = 100,
            ContentType = "application/zip", ScanStatus = FileScanStatus.Clean });
        db.ArchiveMembers.Add(new ArchiveMember { TenantId = tenant.Id, PackageFileId = file.Id,
            DocumentVersion = 1, Name = "report.txt", Path = "report.txt", SizeBytes = 3 });
        await db.SaveChangesAsync();
        var storage = new Mock<IStorageService>(); storage.As<IRangeObjectStorage>();
        storage.Setup(x => x.DownloadFileAsync("object", It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream([9]));
        var factory = new Mock<IStorageServiceFactory>(); factory.Setup(x => x.CreateService(It.IsAny<StorageProvider>())).Returns(storage.Object);
        var extractor = new Mock<IZipRangeExtractor>();
        extractor.Setup(x => x.OpenEntryAsync(It.IsAny<IRangeObjectStorage>(), "object", 100, "report.txt", 3, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream([1, 2, 3]));
        var handler = new DownloadFileQueryHandler(db, factory.Object, security.Resolver, security.Access, extractor.Object);
        var response = await handler.Handle(new(file.Id), default);
        Assert.True(response.IsSuccess, response.Error);
        Assert.Equal("report.txt", response.Value!.FileName);
        Assert.Equal("text/plain", response.Value.ContentType);
        Assert.Equal(1, response.Value.Stream.ReadByte()); await response.Value.Stream.DisposeAsync();
        storage.Verify(x => x.DownloadFileAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        file.ArchiveKind = null; await db.SaveChangesAsync();
        var legacy = await handler.Handle(new(file.Id), default);
        Assert.True(legacy.IsSuccess); Assert.Equal(9, legacy.Value!.Stream.ReadByte());
        await legacy.Value.Stream.DisposeAsync();
    }
}
