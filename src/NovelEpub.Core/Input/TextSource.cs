using System.Text;

namespace NovelEpub.Core.Input;

internal static class TextSource
{
    internal const int MaxLineChars = 2 * 1024 * 1024;
    private const int BufferSize = 8 * 1024;

    internal static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.SequentialScan);

    internal static IEnumerable<(string Text, long Number)> ReadLines(
        FileStream input, EncodingDetector.Detection detection, CancellationToken token, Action<long>? progress)
    {
        input.Position = detection.BomLength;
        using var reader = new StreamReader(input, detection.Encoding!, detectEncodingFromByteOrderMarks: false,
            bufferSize: BufferSize, leaveOpen: true);

        var buffer = new char[BufferSize];
        var pending = new StringBuilder();
        long lineNumber = 1;
        bool skipLf = false;

        while (true)
        {
            token.ThrowIfCancellationRequested();
            int length = reader.Read(buffer, 0, buffer.Length);
            if (length == 0)
                break;

            int start = 0;
            while (start < length)
            {
                token.ThrowIfCancellationRequested();
                if (skipLf && buffer[start] == '\n')
                    start++;
                skipLf = false;
                if (start == length)
                    break;

                int lineEnd = buffer.AsSpan(start, length - start).IndexOfAny('\r', '\n');
                int textLength = lineEnd < 0 ? length - start : lineEnd;
                if (textLength > MaxLineChars - pending.Length)
                    throw new InvalidDataException($"{lineNumber}번째 줄이 최대 길이 {MaxLineChars:N0}자를 초과합니다.");

                if (lineEnd < 0)
                {
                    pending.Append(buffer, start, textLength);
                    break;
                }

                string text = pending.Length == 0
                    ? new string(buffer, start, textLength)
                    : pending.Append(buffer, start, textLength).ToString();
                pending.Clear();
                skipLf = buffer[start + lineEnd] == '\r';
                start += lineEnd + 1;
                yield return (text, lineNumber++);
            }

            progress?.Invoke(input.Position);
        }

        if (pending.Length > 0)
            yield return (pending.ToString(), lineNumber);
    }
}
