using KerkenezMental.Core.Text;

namespace KerkenezMental.Tests;

public sealed class EntryWindowingTests
{
    [Fact]
    public void ShortEntry_PassesThroughUntouched()
    {
        var res = EntryWindowing.ApplyHeadTailWindow("Short journal entry.", 8000);
        Assert.False(res.WasTruncated);
        Assert.Equal("Short journal entry.", res.Text);
    }

    [Fact]
    public void OversizedEntry_AppliesDeterministicHeadTailWindow()
    {
        string head = new string('A', 12000);
        string middle = new string('M', 5000);
        string tail = new string('Z', 8000);
        string full = head + middle + tail; // 25,000 chars

        var res1 = EntryWindowing.ApplyHeadTailWindow(full, 8000);
        var res2 = EntryWindowing.ApplyHeadTailWindow(full, 8000);

        Assert.True(res1.WasTruncated);
        Assert.Equal(25000, res1.OriginalLength);
        Assert.True(res1.Text.Length <= 8000);
        Assert.Contains(EntryWindowing.EllipsisSeparator, res1.Text);
        Assert.StartsWith("AAAA", res1.Text);
        Assert.EndsWith("ZZZZ", res1.Text);
        Assert.Equal(res1.Text, res2.Text);
    }

    [Fact]
    public void OversizedEntryWithSurrogatePairs_DoesNotSplitCodePoint()
    {
        string emoji = "😔"; // 2 UTF-16 code units
        string full = string.Concat(Enumerable.Repeat(emoji, 5000)); // 10,000 chars

        var res = EntryWindowing.ApplyHeadTailWindow(full, 8000);
        Assert.True(res.WasTruncated);
        Assert.True(res.Text.Length <= 8000);

        for (int i = 0; i < res.Text.Length; i++)
        {
            if (char.IsHighSurrogate(res.Text[i]))
            {
                Assert.True(i + 1 < res.Text.Length && char.IsLowSurrogate(res.Text[i + 1]));
                i++;
            }
            else
            {
                Assert.False(char.IsLowSurrogate(res.Text[i]));
            }
        }
    }
}
