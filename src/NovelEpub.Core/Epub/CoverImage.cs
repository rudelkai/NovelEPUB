using System.Buffers.Binary;
using NovelEpub.Core.Models;

namespace NovelEpub.Core.Epub;

internal sealed record CoverImage(byte[] Bytes, string Href, string MediaType, bool IncludePage)
{
    internal const string Page = "Text/cover.xhtml";
    internal const int Limit = 16 * 1024 * 1024;
    private static readonly uint[] CrcTable = BuildCrcTable();

    internal static CoverImage Read(CoverOptions cover)
    {
        using var file = File.Open(cover.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length is < 8 or > Limit)
            throw new InvalidDataException("표지는 16 MiB 이하의 PNG 또는 JPEG 파일이어야 합니다.");
        var data = new byte[(int)file.Length];
        file.ReadExactly(data);
        return Parse(data, Path.GetExtension(cover.Path).ToLowerInvariant(), cover.IncludePage);
    }

    internal static CoverImage Parse(byte[] data, string extension, bool includePage)
    {
        bool png = data.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        bool jpeg = data.AsSpan().StartsWith(new byte[] { 0xFF, 0xD8 });
        if (png && extension == ".png" && ValidatePng(data))
            return new(data, "Images/cover.png", "image/png", includePage);
        if (jpeg && extension is ".jpg" or ".jpeg" && ValidateJpeg(data))
            return new(data, "Images/cover.jpg", "image/jpeg", includePage);
        throw new InvalidDataException("표지 확장자와 이미지 형식이 일치하는 온전한 PNG 또는 JPEG 파일을 선택하세요.");
    }

    internal void Write(ZipPackageWriter zip, BookMetadata metadata)
    {
        using (var image = zip.Open(EpubFormat.InPackage(Href)))
            image.Write(Bytes);
        if (!IncludePage)
            return;

        string title = metadata.Language.Equals("ko", StringComparison.OrdinalIgnoreCase) ||
            metadata.Language.StartsWith("ko-", StringComparison.OrdinalIgnoreCase) ? "표지" : "Cover";
        using var page = zip.Open(EpubFormat.InPackage(Page));
        using var xml = EpubFormat.WriteDocument(page);
        EpubFormat.WriteHtmlStart(xml, metadata.Language, title);
        xml.WriteStartElement("section", EpubFormat.Xhtml);
        xml.WriteAttributeString("epub", "type", EpubFormat.Ops, "cover");
        xml.WriteStartElement("img", EpubFormat.Xhtml);
        xml.WriteAttributeString("src", $"../{Href}");
        xml.WriteAttributeString("alt", $"{title}: {metadata.Title}");
        xml.WriteAttributeString("style", "display: block; max-width: 100%; max-height: 100vh; margin: 0 auto;");
        xml.WriteEndDocument();
    }

    private static bool ValidatePng(ReadOnlySpan<byte> data)
    {
        int position = 8;
        bool imageData = false;
        while (data.Length - position >= 12)
        {
            uint size = BinaryPrimitives.ReadUInt32BigEndian(data[position..]);
            if (size > data.Length - position - 12)
                return false;
            var typeAndPayload = data.Slice(position + 4, 4 + (int)size);
            var kind = typeAndPayload[..4];
            uint storedCrc = BinaryPrimitives.ReadUInt32BigEndian(data[(position + 8 + (int)size)..]);
            uint crc = uint.MaxValue;
            foreach (byte value in typeAndPayload)
                crc = CrcTable[(byte)(crc ^ value)] ^ (crc >> 8);
            if (~crc != storedCrc)
                return false;

            if (position == 8 && (!kind.SequenceEqual("IHDR"u8) || size != 13 ||
                !ValidDimensions(BinaryPrimitives.ReadUInt32BigEndian(typeAndPayload[4..]),
                    BinaryPrimitives.ReadUInt32BigEndian(typeAndPayload[8..]))))
                return false;

            position += 12 + (int)size;
            if (kind.SequenceEqual("IDAT"u8))
                imageData |= size > 0;
            if (kind.SequenceEqual("IEND"u8))
                return size == 0 && imageData && position == data.Length;
        }
        return false;
    }

    private static bool ValidateJpeg(ReadOnlySpan<byte> data)
    {
        int offset = 2;
        int components = 0;
        bool quantization = false, huffman = false, scan = false;
        if (!data.EndsWith(new byte[] { 0xFF, 0xD9 }))
            return false;
        while (offset < data.Length && data[offset++] == 0xFF)
        {
            while (offset < data.Length && data[offset] == 0xFF) offset++;
            if (offset == data.Length) return false;
            byte marker = data[offset++];
            if (marker == 0xD9)
                return scan && offset == data.Length;
            if (marker is 0 or 0xD8 or >= 0xD0 and <= 0xD7 || data.Length - offset < 2)
                return false;
            int length = BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);
            if (length < 2 || length >= data.Length - offset)
                return false;
            if (marker is 0xC0 or 0xC1 or 0xC2)
            {
                if (components != 0 || length < 8 ||
                    !ValidDimensions(BinaryPrimitives.ReadUInt16BigEndian(data[(offset + 5)..]),
                        BinaryPrimitives.ReadUInt16BigEndian(data[(offset + 3)..])))
                    return false;
                components = data[offset + 7];
                if (components is < 1 or > 4 || length != 8 + 3 * components)
                    return false;
            }
            quantization |= marker == 0xDB;
            huffman |= marker == 0xC4;
            if (marker == 0xDA)
            {
                int channels = data[offset + 2];
                if (!quantization || !huffman || channels == 0 || channels > components || length != 6 + 2 * channels)
                    return false;
                int next = FindScanEnd(data, offset + length);
                if (next <= offset + length)
                    return false;
                scan = true;
                offset = next;
            }
            else
            {
                offset += length;
            }
        }
        return false;
    }

    private static int FindScanEnd(ReadOnlySpan<byte> data, int start)
    {
        int offset = start;
        while (offset < data.Length - 1)
        {
            if (data[offset++] != 0xFF)
                continue;
            int marker = offset - 1;
            while (offset < data.Length && data[offset] == 0xFF) offset++;
            if (offset == data.Length)
                return -1;
            byte code = data[offset++];
            if (code != 0 && code is not (>= 0xD0 and <= 0xD7))
                return marker;
        }
        return -1;
    }

    private static bool ValidDimensions(uint width, uint height) =>
        width is > 0 and <= 16384 && height is > 0 and <= 16384 && (ulong)width * height <= 50_000_000;

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint index = 0; index < table.Length; index++)
        {
            uint value = index;
            for (int bit = 0; bit < 8; bit++)
                value = (value >> 1) ^ ((value & 1) == 0 ? 0 : 0xEDB88320);
            table[index] = value;
        }
        return table;
    }
}
