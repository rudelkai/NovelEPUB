namespace NovelEpub.Core.Input;

public sealed class NaturalFileOrder : IComparer<string>
{
    public static NaturalFileOrder Instance { get; } = new();

    private NaturalFileOrder() { }

    public int Compare(string? left, string? right)
    {
        int names = CompareNames(Path.GetFileName(left), Path.GetFileName(right));
        if (names != 0)
            return names;
        int paths = StringComparer.OrdinalIgnoreCase.Compare(left, right);
        return paths != 0 ? paths : StringComparer.Ordinal.Compare(left, right);
    }

    private static int CompareNames(ReadOnlySpan<char> left, ReadOnlySpan<char> right)
    {
        int i = 0, j = 0;
        int paddingOrder = 0;
        while (i < left.Length && j < right.Length)
        {
            if (!char.IsAsciiDigit(left[i]) || !char.IsAsciiDigit(right[j]))
            {
                int character = char.ToUpperInvariant(left[i++]).CompareTo(char.ToUpperInvariant(right[j++]));
                if (character != 0) return character;
                continue;
            }

            int leftEnd = EndOfNumber(left, i), rightEnd = EndOfNumber(right, j);
            int leftStart = i, rightStart = j;
            while (leftStart < leftEnd && left[leftStart] == '0') leftStart++;
            while (rightStart < rightEnd && right[rightStart] == '0') rightStart++;
            int compared = (leftEnd - leftStart).CompareTo(rightEnd - rightStart);
            if (compared != 0) return compared;
            compared = left[leftStart..leftEnd].SequenceCompareTo(right[rightStart..rightEnd]);
            if (compared != 0) return compared;
            if (paddingOrder == 0)
                paddingOrder = (leftStart - i).CompareTo(rightStart - j);
            i = leftEnd;
            j = rightEnd;
        }
        int remaining = (left.Length - i).CompareTo(right.Length - j);
        return remaining != 0 ? remaining : paddingOrder;
    }

    private static int EndOfNumber(ReadOnlySpan<char> name, int index)
    {
        while (index < name.Length && char.IsAsciiDigit(name[index])) index++;
        return index;
    }
}
