using System.IO.Compression;
using System.Xml;

namespace NovelEpub.Core.Epub;

internal sealed class ZipPackageWriter(Stream output) : IDisposable
{
    private readonly ZipArchive archive = new(output, ZipArchiveMode.Create, leaveOpen: true);

    internal void WriteContainer()
    {
        WriteBytes("mimetype", EpubFormat.Mimetype, CompressionLevel.NoCompression);
        using var stream = Open(EpubFormat.ContainerPath);
        using var xml = EpubFormat.WriteDocument(stream);
        xml.WriteStartDocument();
        xml.WriteStartElement("container", EpubFormat.Ocf);
        xml.WriteAttributeString("version", "1.0");
        xml.WriteStartElement("rootfiles", EpubFormat.Ocf);
        xml.WriteStartElement("rootfile", EpubFormat.Ocf);
        xml.WriteAttributeString("full-path", EpubFormat.PackagePath);
        xml.WriteAttributeString("media-type", EpubFormat.OpfMediaType);
        xml.WriteEndDocument();
    }

    internal void WritePart(int number, ReadOnlySpan<byte> bytes) =>
        WriteBytes(EpubFormat.InPackage(EpubFormat.PartHref(number)), bytes);

    internal Stream Open(string path, CompressionLevel level = CompressionLevel.Optimal) =>
        archive.CreateEntry(path, level).Open();

    private void WriteBytes(string path, ReadOnlySpan<byte> bytes, CompressionLevel level = CompressionLevel.Optimal)
    {
        using var stream = Open(path, level);
        stream.Write(bytes);
    }

    public void Dispose() => archive.Dispose();
}
