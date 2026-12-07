using System.IO.Compression;
using System.Text;

namespace NovelEpub.Core.Tests;

public sealed class ZipArchiveCompatibilityTests
{
    [Fact]
    public void NoCompressionWritesEpubMimetypeAsFirstStoredEntryWithoutExtraField()
    {
        using var bytes = new MemoryStream();
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var mimetype = archive.CreateEntry("mimetype", CompressionLevel.NoCompression).Open())
            {
                mimetype.Write("application/epub+zip"u8);
            }

            using var container = archive.CreateEntry("META-INF/container.xml", CompressionLevel.Optimal).Open();
            container.Write("<container />"u8);
        }

        bytes.Position = 0;
        using var reader = new BinaryReader(bytes, Encoding.ASCII, leaveOpen: true);

        Assert.Equal(0x04034b50u, reader.ReadUInt32());

        bytes.Position = 8; // Compression method in the first local file header.
        Assert.Equal((ushort)0, reader.ReadUInt16());

        bytes.Position = 18; // Compressed size, uncompressed size, then field lengths.
        Assert.Equal(20u, reader.ReadUInt32());
        Assert.Equal(20u, reader.ReadUInt32());
        Assert.Equal((ushort)8, reader.ReadUInt16());
        Assert.Equal((ushort)0, reader.ReadUInt16());
        Assert.Equal("mimetype", Encoding.ASCII.GetString(reader.ReadBytes(8)));
        Assert.Equal("application/epub+zip", Encoding.ASCII.GetString(reader.ReadBytes(20)));
    }
}
