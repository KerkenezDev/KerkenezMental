namespace KerkenezMental.Core.Text;

public static class EntryWindowing
{
    public const int DefaultMaxEntryChars = 8000;
    public const string EllipsisSeparator = "\n[...]\n";

    /// <summary>
    /// Deterministically preserves ~60% head and ~40% tail when an entry exceeds <paramref name="maxChars"/>,
    /// avoiding splitting UTF-16 surrogate pairs.
    /// </summary>
    public static EntryWindowResult ApplyHeadTailWindow(string text, int maxChars = DefaultMaxEntryChars)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (maxChars < EllipsisSeparator.Length + 2)
            throw new ArgumentOutOfRangeException(nameof(maxChars), $"maxChars must be at least {EllipsisSeparator.Length + 2}.");

        if (text.Length <= maxChars)
            return new EntryWindowResult(text, WasTruncated: false, OriginalLength: text.Length);

        int budget = maxChars - EllipsisSeparator.Length;
        int headLen = (int)Math.Floor(budget * 0.60);
        int tailLen = budget - headLen;

        // Avoid splitting a surrogate pair at the end of head.
        if (headLen > 0 && headLen < text.Length && char.IsHighSurrogate(text[headLen - 1]) && char.IsLowSurrogate(text[headLen]))
        {
            headLen--;
        }

        int tailStart = text.Length - tailLen;
        // Avoid splitting a surrogate pair at the start of tail.
        if (tailStart > 0 && tailStart < text.Length && char.IsLowSurrogate(text[tailStart]) && char.IsHighSurrogate(text[tailStart - 1]))
        {
            tailStart++;
        }

        string windowed = string.Concat(
            text.AsSpan(0, headLen),
            EllipsisSeparator.AsSpan(),
            text.AsSpan(tailStart));

        return new EntryWindowResult(windowed, WasTruncated: true, OriginalLength: text.Length);
    }
}

public readonly record struct EntryWindowResult(string Text, bool WasTruncated, int OriginalLength);
