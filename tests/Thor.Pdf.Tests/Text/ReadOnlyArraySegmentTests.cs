// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Text;
using static Thor.Pdf.Tests.TestSupport.TestDocuments;

namespace Thor.Pdf.Tests.Text;

public sealed class ReadOnlyArraySegmentTests
{
    private static readonly int[] Source = [10, 20, 30, 40, 50];

    [Fact]
    public void Segment_ShowsOnlyItsPartOfTheArray()
    {
        var segment = new ReadOnlyArraySegment<int>(Source, 1, 3);
        Assert.Equal(3, segment.Count);
        Assert.Equal(20, segment[0]);
        Assert.Equal(40, segment[2]);
        Assert.Equal([20, 30, 40], segment.ToArray());
        Assert.Equal(1, segment.IndexOf(30));
        Assert.Equal(-1, segment.IndexOf(10));
        var containsInside = segment.Contains(40);
        var containsOutside = segment.Contains(50);
        Assert.True(containsInside);
        Assert.False(containsOutside);
        Assert.Throws<ArgumentOutOfRangeException>(() => segment[3]);
        Assert.Throws<ArgumentOutOfRangeException>(() => segment[-1]);
    }

    [Fact]
    public void Segment_CopiesItsItemsOnly()
    {
        var target = new int[5];
        new ReadOnlyArraySegment<int>(Source, 2, 2).CopyTo(target, 1);
        Assert.Equal([0, 30, 40, 0, 0], target);
    }

    [Fact]
    public void Segment_CannotBeChanged()
    {
        IList<int> segment = new ReadOnlyArraySegment<int>(Source, 0, 2);
        Assert.True(segment.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => segment[0] = 1);
        Assert.Throws<NotSupportedException>(() => segment.Add(1));
        Assert.Throws<NotSupportedException>(() => segment.Insert(0, 1));
        Assert.Throws<NotSupportedException>(() => segment.Remove(10));
        Assert.Throws<NotSupportedException>(() => segment.RemoveAt(0));
        Assert.Throws<NotSupportedException>(segment.Clear);
        Assert.Equal([10, 20, 30, 40, 50], Source);
    }

    [Fact]
    public void Segment_RejectsARangeOutsideTheArray()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ReadOnlyArraySegment<int>(Source, -1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ReadOnlyArraySegment<int>(Source, 0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ReadOnlyArraySegment<int>(Source, 3, 3));
    }

    [Fact]
    public void PageText_GivesReadOnlyListsOfLinesAndGlyphs()
    {
        using var document = Open(TextAt(72, 700, "first") + TextAt(72, 680, "second"));
        var text = document.Pages[0].GetText();
        Assert.True(((ICollection<PdfTextLine>)text.Lines).IsReadOnly);
        Assert.True(((ICollection<PdfTextGlyph>)text.Glyphs).IsReadOnly);
        Assert.True(((ICollection<PdfTextGlyph>)text.Lines[1].Glyphs).IsReadOnly);
        Assert.Equal("second", string.Concat(text.Lines[1].Glyphs.Select(glyph => glyph.Text)));
        Assert.Same(text.Glyphs[5], text.Lines[1].Glyphs[0]);
    }
}
