using CleanArchCqrs.Infrastructure.Services.Storage;
using FluentAssertions;

namespace CleanArchCqrs.Tests.Drive;

public class LocalStorageMoveDeleteTests : IDisposable
{
    private readonly string _basePath = Path.Combine(Path.GetTempPath(), $"local-storage-test-{Guid.NewGuid():N}");
    private LocalStorageService _sut;

    public LocalStorageMoveDeleteTests()
    {
        Directory.CreateDirectory(_basePath);
        _sut = new LocalStorageService(_basePath);
    }

    public void Dispose()
    {
        if (Directory.Exists(_basePath))
            Directory.Delete(_basePath, recursive: true);
    }

    [Fact]
    public async Task Local_MoveFolder_MovesDirectory()
    {
        // Arrange: create source folder and a dest parent
        var srcId = await _sut.CreateFolderAsync("src-folder");
        var destParentId = await _sut.CreateFolderAsync("dest-parent");
        Directory.Exists(Path.Combine(_basePath, srcId)).Should().BeTrue();

        // Act
        await _sut.MoveItemAsync(srcId, destParentId);

        // Assert: folder moved into dest parent
        Directory.Exists(Path.Combine(_basePath, srcId)).Should().BeFalse();
        var expectedDest = Path.Combine(_basePath, destParentId, "src-folder");
        Directory.Exists(expectedDest).Should().BeTrue();
    }

    [Fact]
    public async Task Local_MoveOutsideBasePath_Throws()
    {
        var srcId = await _sut.CreateFolderAsync("safe-folder");

        Func<Task> act = () => _sut.MoveItemAsync(srcId, "../../outside");

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task Local_DeleteFolder_Missing_IsNoOp()
    {
        // Should not throw
        await _sut.Invoking(s => s.DeleteFolderAsync("non-existent-folder"))
            .Should().NotThrowAsync();
    }

    [Fact]
    public async Task Local_DeleteFolder_ExistingFolder_RemovesRecursively()
    {
        var folderId = await _sut.CreateFolderAsync("to-delete");
        // create a file inside
        var innerFile = Path.Combine(_basePath, folderId, "inner.txt");
        await File.WriteAllTextAsync(innerFile, "data");

        await _sut.DeleteFolderAsync(folderId);

        Directory.Exists(Path.Combine(_basePath, folderId)).Should().BeFalse();
    }

    [Fact]
    public async Task Local_MoveOutsideBasePath_ViaPrefix_Throws()
    {
        // _basePath is e.g. "C:\Temp\local-storage-test-abc123"
        // "_basePath + -evil" would pass a naive StartsWith check but is outside base
        var srcId = await _sut.CreateFolderAsync("safe-folder");
        // Construct a relative path that navigates to a sibling of _basePath
        var siblingName = Path.GetFileName(_basePath) + "-evil";
        var escapedDest = Path.Combine("..", siblingName);

        Func<Task> act = () => _sut.MoveItemAsync(srcId, escapedDest);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task Local_DeleteFolder_RootPath_Throws()
    {
        // Passing empty string or "." resolves to _basePath itself — should be rejected
        Func<Task> actEmpty = () => _sut.DeleteFolderAsync("");
        Func<Task> actDot   = () => _sut.DeleteFolderAsync(".");

        await actEmpty.Should().ThrowAsync<InvalidOperationException>();
        await actDot.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task Local_DeleteFolder_RootPath_TrailingSeparator_Throws()
    {
        // Create a service whose _basePath has a trailing separator — the normalized check must
        // still catch folderId="." resolving to the base.
        var pathWithTrailing = _basePath + Path.DirectorySeparatorChar;
        var sut2 = new LocalStorageService(pathWithTrailing);

        Func<Task> actDot = () => sut2.DeleteFolderAsync(".");

        await actDot.Should().ThrowAsync<InvalidOperationException>();
    }
}
