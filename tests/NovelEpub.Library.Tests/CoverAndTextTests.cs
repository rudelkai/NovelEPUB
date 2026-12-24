using NovelEpub.Core.Models;

namespace NovelEpub.Library.Tests;

public sealed partial class LibraryTest
{
    private static byte[] PngCover => Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAQAAAAGCAYAAADkOT91AAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAASSURBVBhXY7CJD/iPjBloIQAADQUt8SgVSAAAAAAASUVORK5CYII=");

    [Fact]
    public async Task DirectCoverPreservesDefaultsAndImportedEpubCanShowEmbeddedCoverAndExportText()
    {
        using var library = Open();
        string source = Write("별빛.txt", "첫 문단\n\n다음 문단");
        string id = (await library.ImportTextAsync(source)).BookId;
        string cover = Write("표지.png", "");
        File.WriteAllBytes(cover, PngCover);
        await library.SetCoverAsync(id, new(cover, true));
        var book = library.GetBook(id);
        Assert.True(book.Override!.UseDefaultOptions);
        File.Delete(cover);
        Assert.Equal(PngCover, library.ReadCover(id));
        Assert.Equal("succeeded", (await library.ConvertAsync(id, Defaults)).State);
        var different = new LibraryProfile(new ConversionOptions { Style = StylePreset.Custom, CustomCss = "p{margin:0}" });
        Assert.Equal(BookStatus.SettingsChanged, library.Search(different).Rows.Single().Status);
        Assert.Equal("succeeded", (await library.ConvertAsync(id, different)).State);
        Assert.Equal(BookStatus.Complete, library.Search(different).Rows.Single().Status);
        var file = library.Resolve(library.GetBook(id).Editions.First());
        using var other = new BookLibrary(Path.Combine(directory, "다른 라이브러리"));
        string imported = (await other.ImportEpubAsync(file)).BookId;
        Assert.Equal(PngCover, other.ReadCover(imported));
        string output = await other.ExportTextAsync(imported, Defaults, directory);
        Assert.EndsWith("별빛 (2).txt", output);
        Assert.Equal("첫 문단\n\n다음 문단\n", File.ReadAllText(output).ReplaceLineEndings("\n"));
        Assert.Equal("첫 문단\n\n다음 문단", File.ReadAllText(source));
        Assert.Null(other.GetBook(imported).Source);
        await Assert.ThrowsAsync<IOException>(() => other.ExportTextAsync(imported, Defaults, other.Root));
        await library.SetCoverAsync(id, null);
        Assert.Null(library.GetBook(id).Override);
    }

    [Fact]
    public async Task CoverChangeKeepsCustomChaptersAndRejectsInvalidImage()
    {
        using var library = Open();
        string id = (await library.ImportTextAsync(Write("소설.txt", "원문"))).BookId;
        await library.SetProfileAsync(id, Defaults with { ChapterEdits = new() { [3] = true } });
        string file = Write("그림.png", "이미지 아님");
        await Assert.ThrowsAsync<InvalidDataException>(() => library.SetCoverAsync(id, new(file)));
        Assert.Null(library.ReadCover(id));
        File.WriteAllBytes(file, PngCover);
        await library.SetCoverAsync(id, new(file, false));
        var profile = library.GetBook(id).Override!;
        Assert.False(profile.IncludeCoverPage);
        Assert.False(profile.UseDefaultOptions);
        Assert.True(profile.ChapterEdits![3]);
        await library.SetCoverAsync(id, null);
        Assert.True(library.GetBook(id).Override!.ChapterEdits![3]);
        Assert.True(File.Exists(file));
    }
}
