using System.IO.Compression;
using System.Xml;


namespace NovelEpub.Core.Epub;

public static class EpubTextExporter
{
    public static Task<string> SaveAsync(string input, string directory, string? title = null,
        IProgress<int>? progress = null, CancellationToken token = default) =>
        Task.Run(() => Save(input, directory, title, progress, token), token);

    private static string Save(string input, string directory, string? title, IProgress<int>? progress,
        CancellationToken token)
    {
        if (!Path.GetExtension(input).Equals(".epub", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("EPUB 파일을 선택하세요.");
        directory = Path.GetFullPath(directory);
        using var archive = ZipFile.OpenRead(input);
        string? temp = null;
        try
        {
            var epub = new EpubArchive(archive, token, inspectText: false);
            Directory.CreateDirectory(directory);
            string candidate = Path.Combine(directory, $".novel-{Guid.NewGuid():N}.tmp");
            using (var output = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                temp = candidate;
                using var writer = new StreamWriter(output, EpubFormat.Utf8, 64 * 1024);
                var text = new BodyText(writer);
                long remaining = 4L * 1024 * 1024 * 1024;
                int last = -1;
                for (int index = 0; index < epub.ReadingOrder.Count; index++)
                {
                    token.ThrowIfCancellationRequested();
                    var part = epub.Entry(epub.ReadingOrder[index]);
                    if ((remaining -= part.Length) < 0)
                        throw new InvalidDataException("읽기 순서에 지정된 본문이 4 GiB를 초과합니다.");
                    text.Read(part, part.FullName.StartsWith("EPUB/Text/part-", StringComparison.Ordinal), token);
                    int percent = (index + 1) * 99 / epub.ReadingOrder.Count;
                    if (percent != last)
                        progress?.Report(last = percent);
                }
                text.Finish();
            }
            string result = OutputFile.Commit(temp, directory,
                string.IsNullOrWhiteSpace(title) ? input : title + ".epub", false, token, ".txt");
            temp = null;
            progress?.Report(100);
            return result;
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException($"EPUB 본문 XML을 읽을 수 없습니다. {ex.Message}", ex);
        }
        finally
        {
            if (temp is not null)
                File.Delete(temp);
        }
    }

    // Delay the paragraph boundary until the next block. A long NovelEPUB paragraph
    // can continue in the next spine document without an intervening line break.
    private sealed class BodyText(TextWriter output)
    {
        private readonly char[] buffer = new char[8192];
        private readonly XhtmlInput xhtml = new();
        private int breaks;
        private bool space;
        private bool hasText;
        private long content;

        internal void Read(ZipArchiveEntry part, bool preserveParagraphs, CancellationToken token)
        {
            using var reader = xhtml.Open(part, preserveParagraphs, token);
            int body = -1, skip = -1, pre = -1;
            long paragraph = -1;
            bool sawBody = false;
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                string name = reader.LocalName;
                if (skip >= 0)
                {
                    if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == skip)
                        skip = -1;
                    continue;
                }
                if (reader.NodeType == XmlNodeType.Element)
                {
                    if (name == "body")
                    {
                        sawBody = true;
                        body = reader.Depth;
                    }
                    if (body < 0)
                        continue;
                    if (name is "script" or "style" or "nav" or "rt" or "rp" or "svg" or "template" ||
                        reader.GetAttribute("hidden") is not null || reader.GetAttribute("aria-hidden") == "true" ||
                        reader.GetAttribute("type", EpubFormat.Ops)?.Split((char[]?)null,
                            StringSplitOptions.RemoveEmptyEntries).Any(t => t is "cover" or "toc" or "landmarks" or "page-list") == true)
                    {
                        if (!reader.IsEmptyElement)
                            skip = reader.Depth;
                        continue;
                    }
                    if (name == "br")
                    {
                        breaks++;
                        content++;
                    }
                    if (IsBlock(name))
                    {
                        if (name == "p" && reader.GetAttribute("class") == "continuation" && breaks == 1)
                            breaks = 0;
                        else
                            Boundary();
                    }
                    if (name == "p")
                        paragraph = content;
                    if (name == "pre" || preserveParagraphs && name is "p" or "h1" && reader.GetAttribute("class") != "blank-line")
                        pre = reader.Depth;
                    if (!reader.IsEmptyElement)
                        continue;
                }
                if (body < 0)
                    continue;
                if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
                {
                    int length;
                    while ((length = reader.ReadValueChunk(buffer, 0, buffer.Length)) > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        Append(buffer.AsSpan(0, length), pre >= 0);
                    }
                }
                else if (reader.NodeType is XmlNodeType.EndElement or XmlNodeType.Element)
                {
                    if (name == "p" && paragraph == content)
                        breaks++;
                    if (IsBlock(name))
                        Boundary();
                    if (name is "td" or "th")
                        space = true;
                    if (reader.Depth == pre)
                        pre = -1;
                    if (reader.Depth == body)
                        body = -1;
                }
            }
            if (!sawBody)
                throw new InvalidDataException("EPUB 본문에서 body 요소를 찾을 수 없습니다.");
            Boundary();
        }

        private static bool IsBlock(string name) => name is "p" or "div" or "blockquote" or "section" or "article" or
            "li" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "tr" or "pre" or "hr" or "dd" or "dt" or "figcaption";

        private void Boundary()
        {
            if (hasText)
                breaks = Math.Max(1, breaks);
            space = false;
        }

        private void Append(ReadOnlySpan<char> value, bool pre)
        {
            foreach (char c in value)
            {
                if (!pre && c is ' ' or '\n' or '\r' or '\t' or '\u00A0')
                {
                    space = hasText && breaks == 0;
                    continue;
                }
                if (breaks > 0)
                    WriteBreaks();
                else if (space)
                    output.Write(' ');
                space = false;
                if (c == '\n')
                    output.WriteLine();
                else
                    output.Write(c);
                hasText |= !char.IsWhiteSpace(c);
                content++;
            }
        }

        private void WriteBreaks()
        {
            for (int i = 0; i < breaks; i++)
                output.WriteLine();
            breaks = 0;
        }

        internal void Finish()
        {
            if (!hasText)
                throw new InvalidDataException("추출할 본문 텍스트가 없습니다. 이미지로만 된 책은 지원하지 않습니다.");
            Boundary();
            WriteBreaks();
        }
    }
}
