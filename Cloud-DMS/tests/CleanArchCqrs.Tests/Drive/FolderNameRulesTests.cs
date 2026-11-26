using CleanArchCqrs.Application.Features.Drive.Services;
using FluentAssertions;

namespace CleanArchCqrs.Tests.Drive;

public class FolderNameRulesTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a/b")]
    [InlineData("..")]
    [InlineData("x:y")]
    public void FolderName_Invalid_Rejected(string name)
    {
        var result = FolderNameRules.Validate(name);
        result.Should().NotBeNull();
        result.Should().Be("Tên thư mục không hợp lệ.");
    }

    [Fact]
    public void FolderName_256Chars_Rejected()
    {
        var name = new string('a', 256);
        var result = FolderNameRules.Validate(name);
        result.Should().NotBeNull();
    }

    [Fact]
    public void FolderName_ValidName_Accepted()
    {
        FolderNameRules.Validate("My Folder").Should().BeNull();
        FolderNameRules.Validate("thư mục").Should().BeNull();
        FolderNameRules.Validate(".hidden").Should().BeNull();
    }

    [Fact]
    public void NextFreeName_AppendsSuffix_CaseInsensitive()
    {
        var result = FolderNameRules.NextFreeName("A", new[] { "A", "a (1)" });
        result.Should().Be("A (2)");
    }

    [Fact]
    public void NextFreeName_NoConflict_ReturnsOriginal()
    {
        var result = FolderNameRules.NextFreeName("B", new[] { "A", "C" });
        result.Should().Be("B");
    }

    [Fact]
    public void NextFreeName_MultipleConflicts_FindsNextFree()
    {
        var result = FolderNameRules.NextFreeName("X", new[] { "X", "X (2)", "X (3)" });
        result.Should().Be("X (4)");
    }
}
