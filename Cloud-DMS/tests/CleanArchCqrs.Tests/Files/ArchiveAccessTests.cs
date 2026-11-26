using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Application.Features.Files.Archives;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Tests.Common;

namespace CleanArchCqrs.Tests.Files;

public sealed class ArchiveAccessTests
{
    [Fact]
    public async Task DeniedPackageDoesNotExposeManifestOrContactStorage()
    {
        using var db = TestDbContextFactory.Create();
        var context = new FileAccessContext(new(Guid.NewGuid(), Guid.NewGuid()), Guid.NewGuid());
        var resolver = new Mock<IFileAccessContextResolver>();
        resolver.Setup(r => r.ResolveContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(context);
        var access = new Mock<IFileAccessService>();
        var storage = new Mock<IStorageServiceFactory>(MockBehavior.Strict);
        var extractor = new Mock<IZipRangeExtractor>(MockBehavior.Strict);
        var id = Guid.NewGuid();
        var tree = await new GetArchiveTreeQueryHandler(db, resolver.Object, access.Object).Handle(new(id), default);
        Assert.False(tree.IsSuccess);
        var member = await new DownloadArchiveMemberQueryHandler(db, resolver.Object, access.Object, storage.Object, extractor.Object)
            .Handle(new(id, Guid.NewGuid()), default);
        Assert.False(member.IsSuccess);
        storage.VerifyNoOtherCalls(); extractor.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task TreeIsScopedToCurrentTenantPackageAndDocumentVersion()
    {
        using var db = TestDbContextFactory.Create();
        var context = new FileAccessContext(new(Guid.NewGuid(), Guid.NewGuid()), Guid.NewGuid());
        var packageId = Guid.NewGuid();
        var resolver = new Mock<IFileAccessContextResolver>();
        resolver.Setup(r => r.ResolveContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(context);
        var stamp = new AuthorizationStamp("gen", PermissionNames.FileRead, context.Actor.SessionId, 1, 1,
            Array.Empty<ScopeVersionStamp>(), new("file", packageId), 1);
        var grant = new FileAccessGrant(packageId, 2, 1, stamp);
        var access = new Mock<IFileAccessService>();
        access.Setup(a => a.CheckAsync(context, packageId, PermissionNames.FileRead, It.IsAny<CancellationToken>())).ReturnsAsync(grant);
        db.ArchiveMembers.AddRange(
            new ArchiveMember { TenantId = context.TenantId, PackageFileId = packageId, DocumentVersion = 2, Path = "current.txt", Name = "current.txt" },
            new ArchiveMember { TenantId = context.TenantId, PackageFileId = packageId, DocumentVersion = 1, Path = "old.txt", Name = "old.txt" },
            new ArchiveMember { TenantId = Guid.NewGuid(), PackageFileId = packageId, DocumentVersion = 2, Path = "other.txt", Name = "other.txt" },
            new ArchiveMember { TenantId = context.TenantId, PackageFileId = Guid.NewGuid(), DocumentVersion = 2, Path = "other-package.txt", Name = "other-package.txt" });
        await db.SaveChangesAsync();
        var result = await new GetArchiveTreeQueryHandler(db, resolver.Object, access.Object).Handle(new(packageId), default);
        Assert.True(result.IsSuccess);
        Assert.Equal("current.txt", Assert.Single(result.Value!).Path);
        access.Verify(a => a.AssertStillValidAsync(context, It.IsAny<IReadOnlyCollection<FileAccessGrant>>(), It.IsAny<CancellationToken>()), Times.Once);
    }
}
