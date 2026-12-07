using System.Text;

namespace NovelEpub.Core.Input;

public enum EncodingConfidence { Manual, ByteOrderMark, Utf8Compatible, LegacyGuess, RequiresSelection }

public sealed record EncodingDetectionResult(
    string? EncodingName,
    EncodingConfidence Confidence,
    bool HasBom,
    IReadOnlyList<string> Candidates,
    string? Message = null);

public static class EncodingDetector
{
    private const int BufferSize = 16 * 1024;
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    private static readonly Encoding Utf16Le = new UnicodeEncoding(false, false, true);
    private static readonly Encoding Utf16Be = new UnicodeEncoding(true, false, true);
    private static readonly Encoding Utf32Le = new UTF32Encoding(false, false, true);
    private static readonly Encoding Utf32Be = new UTF32Encoding(true, false, true);
    private static readonly Encoding Cp949;
    private static readonly Encoding EucKr;

    static EncodingDetector()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Cp949 = Encoding.GetEncoding(949, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        EucKr = Encoding.GetEncoding(51949, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    public static EncodingDetectionResult Detect(
        string path, string encodingName = "auto", CancellationToken cancellationToken = default)
    {
        using var input = TextSource.Open(path);
        return Detect(input, encodingName, cancellationToken).Result;
    }

    internal static Detection Detect(
        Stream input, string encodingName, CancellationToken token, Action<long>? progress = null, bool complete = true)
    {
        token.ThrowIfCancellationRequested();
        Span<byte> prefix = stackalloc byte[4];
        input.Position = 0;
        prefix = prefix[..input.ReadAtLeast(prefix, prefix.Length, false)];
        var (markedEncoding, bomLength) = ReadBom(prefix);
        if (!string.Equals(encodingName, "auto", StringComparison.OrdinalIgnoreCase))
        {
            var manual = encodingName?.Trim().ToLowerInvariant() switch
            {
                "utf-8" or "utf8" => Utf8,
                "utf-16" or "utf-16le" or "utf-16-le" => Utf16Le,
                "utf-16be" or "utf-16-be" or "unicodefffe" => Utf16Be,
                "utf-32" or "utf-32le" or "utf-32-le" => Utf32Le,
                "utf-32be" or "utf-32-be" => Utf32Be,
                "cp949" or "949" or "ks_c_5601-1987" => Cp949,
                "euc-kr" or "euckr" or "51949" => EucKr,
                _ => throw new ArgumentException($"지원하지 않는 인코딩입니다. ({encodingName})")
            };
            if (markedEncoding is not null && markedEncoding.CodePage != manual.CodePage)
            {
                return new(new(null, EncodingConfidence.RequiresSelection, true, [Name(markedEncoding)],
                    $"선택한 인코딩 {Name(manual)}과 BOM의 인코딩 {Name(markedEncoding)}이 다릅니다."), null, 0);
            }

            return Selected(manual, EncodingConfidence.Manual, bomLength);
        }

        if (markedEncoding is not null)
            return Selected(markedEncoding, EncodingConfidence.ByteOrderMark, bomLength);

        var probe = ProbeUnmarked(input, token, progress, complete);
        if (probe.SuspectedBinary)
        {
            var (candidate, opposite) = probe.EvenNuls > probe.OddNuls ? (Utf16Be, Utf16Le) : (Utf16Le, Utf16Be);
            string[] candidates = probe.HasUtf16Pattern
                ? new[] { candidate, opposite }
                    .Where(encoding => Validate(input, encoding, token, complete: complete))
                    .Select(Name)
                    .ToArray()
                : [];
            return new(new(null, EncodingConfidence.RequiresSelection, false, candidates,
                "BOM 없는 UTF-16 또는 바이너리 파일이 의심됩니다. 인코딩을 직접 선택하세요."), null, 0);
        }

        if (probe.IsUtf8)
            return Selected(Utf8, EncodingConfidence.Utf8Compatible, 0);

        if (Validate(input, Cp949, token, progress: progress, complete: complete))
        {
            string[] candidates = Validate(input, EucKr, token, requireEucKrBytes: true, complete: complete)
                ? ["cp949", "euc-kr"]
                : ["cp949"];
            return new(new("cp949", EncodingConfidence.LegacyGuess, false, candidates,
                "CP949 호환 인코딩으로 추정했습니다. 미리보기에서 글자가 깨지면 인코딩을 직접 선택하세요."), Cp949, 0);
        }

        return new(new(null, EncodingConfidence.RequiresSelection, false, [],
            "UTF-8 또는 CP949로 읽을 수 없습니다. 원본의 인코딩을 확인해 직접 선택하세요."), null, 0);
    }

    internal static void ValidateEucKr(FileStream input, CancellationToken token)
    {
        if (!Validate(input, EucKr, token, requireEucKrBytes: true))
            throw new InvalidDataException("EUC-KR 범위를 벗어난 바이트가 있습니다. 원본의 인코딩을 확인하세요.");
    }

    private static (Encoding? Encoding, int Length) ReadBom(ReadOnlySpan<byte> prefix)
    {
        if (prefix.StartsWith<byte>([0xFF, 0xFE, 0, 0])) return (Utf32Le, 4);
        if (prefix.StartsWith<byte>([0, 0, 0xFE, 0xFF])) return (Utf32Be, 4);
        if (prefix.StartsWith<byte>([0xEF, 0xBB, 0xBF])) return (Utf8, 3);
        if (prefix.StartsWith<byte>([0xFF, 0xFE])) return (Utf16Le, 2);
        if (prefix.StartsWith<byte>([0xFE, 0xFF])) return (Utf16Be, 2);
        return (null, 0);
    }

    private static Detection Selected(Encoding encoding, EncodingConfidence confidence, int bomLength) =>
        new(new(Name(encoding), confidence, bomLength > 0, [Name(encoding)]), encoding, bomLength);

    private static string Name(Encoding encoding) => encoding.CodePage switch
    {
        949 => "cp949",
        51949 => "euc-kr",
        1200 => "utf-16le",
        1201 => "utf-16be",
        12000 => "utf-32le",
        12001 => "utf-32be",
        _ => "utf-8"
    };

    private static Probe ProbeUnmarked(Stream input, CancellationToken token, Action<long>? progress, bool complete)
    {
        input.Position = 0;
        var decoder = Utf8.GetDecoder();
        var bytes = new byte[BufferSize];
        var chars = new char[Utf8.GetMaxCharCount(BufferSize)];
        bool valid = true;
        long offset = 0, evenNuls = 0, oddNuls = 0, controls = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int count = input.Read(bytes);
            if (valid)
            {
                try
                {
                    decoder.GetChars(bytes.AsSpan(0, count), chars, flush: count == 0 && complete);
                }
                catch (DecoderFallbackException)
                {
                    valid = false;
                }
            }

            if (count == 0)
                return new(valid, evenNuls, oddNuls, controls, offset);

            for (int index = 0; index < count; index++)
            {
                byte value = bytes[index];
                if (value >= 0x20 || value is 9 or 10 or 13)
                    continue;
                controls++;
                if (value != 0)
                    continue;
                if (((offset + index) & 1) == 0) evenNuls++;
                else oddNuls++;
            }

            offset += count;
            progress?.Invoke(offset);
        }
    }

    private static bool Validate(
        Stream input, Encoding encoding, CancellationToken token,
        bool requireEucKrBytes = false, Action<long>? progress = null, bool complete = true)
    {
        input.Position = 0;
        var decoder = encoding.GetDecoder();
        var bytes = new byte[BufferSize];
        var chars = new char[encoding.GetMaxCharCount(BufferSize)];
        bool eucTrail = false;
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int count = input.Read(bytes);
                var data = bytes.AsSpan(0, count);
                if (requireEucKrBytes)
                {
                    foreach (byte value in data)
                    {
                        if (!eucTrail && value < 0x80)
                            continue;
                        if (value is < 0xA1 or > 0xFE)
                            return false;
                        eucTrail = !eucTrail;
                    }
                }

                decoder.GetChars(data, chars, flush: count == 0 && complete);
                if (count == 0)
                    return !complete || !eucTrail;
                progress?.Invoke(input.Position);
            }
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    internal sealed record Detection(EncodingDetectionResult Result, Encoding? Encoding, int BomLength);

    private readonly record struct Probe(bool IsUtf8, long EvenNuls, long OddNuls, long Controls, long Bytes)
    {
        public bool SuspectedBinary => HasUtf16Pattern || (!IsUtf8 && EvenNuls + OddNuls > 0) ||
            (Controls > 2 && Controls > Bytes / 20);
        public bool HasUtf16Pattern =>
            Bytes % 2 == 0 && Math.Max(EvenNuls, OddNuls) >= 2 &&
            Math.Abs(EvenNuls - OddNuls) > Math.Min(EvenNuls, OddNuls);
    }
}
