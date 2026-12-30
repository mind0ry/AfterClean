using AfterClean.Core.Archives;

namespace AfterClean.Core.Tests.Archives;

public class ArchiveEntryPathTests
{
    [Theory]
    [InlineData("readme.txt", "readme.txt")]
    [InlineData("a/b/c.txt", @"a\b\c.txt")]
    [InlineData(@"a\b.txt", @"a\b.txt")]
    [InlineData("한글 폴더/파일.txt", @"한글 폴더\파일.txt")]
    [InlineData(".gitignore", ".gitignore")]
    [InlineData("console.log", "console.log")]
    public void Normal_names_are_accepted(string name, string expected)
    {
        Assert.True(ArchiveEntryPath.TryNormalize(name, out var path));
        Assert.Equal(expected, path);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("../evil.txt")]
    [InlineData(@"a\..\..\evil.txt")]
    [InlineData("./a.txt")]
    [InlineData("/rooted.txt")]
    [InlineData(@"\\server\share\a.txt")]
    [InlineData(@"C:\Windows\a.txt")]
    [InlineData("C:a.txt")]
    [InlineData("a.txt:stream")]
    [InlineData("a//b.txt")]
    [InlineData("folder/")]
    [InlineData("a./b.txt")]
    [InlineData("a.txt ")]
    [InlineData("NUL")]
    [InlineData("nul.txt")]
    [InlineData("a/com1.log")]
    [InlineData("LPT0")]
    [InlineData("a\0b")]
    [InlineData("a?.txt")]
    public void Z04_unsafe_names_are_refused(string? name)
    {
        Assert.False(ArchiveEntryPath.TryNormalize(name, out var path));
        Assert.Null(path);
    }

    [Fact]
    public void Z03_overlong_and_overdeep_names_are_refused()
    {
        Assert.False(ArchiveEntryPath.TryNormalize(string.Join('/', Enumerable.Repeat("a", 65)), out _));
        Assert.False(ArchiveEntryPath.TryNormalize(
            string.Join('/', Enumerable.Repeat(new string('a', 200), 5)), out _));
        Assert.True(ArchiveEntryPath.TryNormalize(string.Join('/', Enumerable.Repeat("a", 64)), out _));
    }
}
