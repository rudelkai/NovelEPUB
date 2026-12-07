using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using NovelEpub.Core.Epub;
using NovelEpub.Core.Models;

namespace NovelEpub.Core.Tests;

internal sealed class TestBook : IDisposable
{
    internal static readonly XNamespace Xhtml = "http://www.w3.org/1999/xhtml";
    internal static readonly XNamespace Opf = "http://www.idpf.org/2007/opf";
    internal static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    internal static readonly XNamespace Ops = "http://www.idpf.org/2007/ops";
    internal static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    internal TestBook()
    {
        Root = Directory.CreateTempSubdirectory("NovelEpub-Tests-").FullName;
        Input = Path.Combine(Root, "한글 소설.txt");
        Output = Path.Combine(Root, "epub");
    }

    internal string Root { get; }
    internal string Input { get; }
    internal string Output { get; }

    internal void Write(string text) => File.WriteAllText(Input, text, Utf8);

    internal Task<ConversionResult> Convert(ConversionOptions? options = null, BookMetadata? metadata = null,
        IProgress<ConversionProgress>? progress = null, CancellationToken token = default) =>
        new EpubConverter().ConvertAsync(new(Input, Output, options, metadata), progress, token);

    internal static ZipArchive Open(ConversionResult result)
    {
        Assert.True(result.Status == ConversionStatus.Succeeded, result.Error);
        Assert.NotNull(result.OutputPath);
        return ZipFile.OpenRead(result.OutputPath);
    }

    internal static XDocument Read(ZipArchiveEntry entry)
    {
        using var file = entry.Open();
        return XDocument.Load(file, LoadOptions.PreserveWhitespace);
    }

    internal static ZipArchiveEntry[] Parts(ZipArchive archive) => archive.Entries
        .Where(entry => entry.FullName.StartsWith("EPUB/Text/", StringComparison.Ordinal)).ToArray();

    internal static XElement[] Blocks(ZipArchive archive) => Parts(archive)
        .SelectMany(entry => Read(entry).Root!.Element(Xhtml + "body")!.Elements()).ToArray();

    internal static string[] Text(ZipArchive archive) => Blocks(archive).Select(block => block.Value).ToArray();

    internal void AssertNoTemp()
    {
        if (Directory.Exists(Output))
            Assert.Empty(Directory.EnumerateFiles(Output, ".novel-*.tmp"));
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);
}
