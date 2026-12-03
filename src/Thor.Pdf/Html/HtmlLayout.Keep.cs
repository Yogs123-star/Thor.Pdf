// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Html;

/// <summary>
/// Keeps a block whose <c>break-after</c> is <c>avoid</c> (headings, by default) on the page of what follows it: when
/// the next line or box starts a new page, the block moves there with it, unless it already starts a page.
/// </summary>
internal sealed partial class HtmlLayout
{
    private readonly List<string> _anchorOrder = [];
    private readonly List<Box> _open = [];
    private Snapshot? _keep;
    private int _keepDepth;
    private int _cellDepth;

    /// <summary>How much had been laid out when a kept block started, and the boxes then waiting for their top.</summary>
    private sealed record Snapshot(int Texts, int Boxes, int Markers, int Anchors, int Headings, int Open, Box[] Awaiting);

    private Snapshot TakeSnapshot() => new(_texts.Count, _boxes.Count, _markers.Count, _anchorOrder.Count, _headings.Count, _open.Count, [.. _awaitingTop]);

    private void AddAnchor(string name, double top)
    {
        if (_anchors.TryAdd(name, top))
        {
            _anchorOrder.Add(name);
        }
    }

    /// <summary>
    /// Moves what was laid out since the kept block started to the top of the page after <paramref name="pageEnd"/>;
    /// the distance moved, or null when there is no kept block, or it does not start on the page being left after its
    /// top, or it and what follows down to <paramref name="end"/> would not fit on the next page.
    /// </summary>
    private double? KeepWithNext(double pageStart, double pageEnd, double end)
    {
        if (_keep is not { } keep)
        {
            return null;
        }

        // The painted boxes laid out since, and the boxes still open, painted or not, whose top it decided.
        var boxes = _boxes.Skip(keep.Boxes).Concat(_open.Skip(keep.Open)).Concat(keep.Awaiting).Where(box => box.Top is not null).Distinct().ToList();
        var tops = _texts.Skip(keep.Texts).Select(text => text.Top)
            .Concat(_markers.Skip(keep.Markers).Select(marker => marker.Top))
            .Concat(boxes.Select(box => box.Top!.Value))
            .DefaultIfEmpty(double.NaN)
            .Min();
        if (double.IsNaN(tops) || tops <= pageStart + Epsilon || tops >= pageEnd || end - tops > _contentHeight + Epsilon)
        {
            // Given up for good, so that a chain of kept blocks longer than a page is not looked over at each page.
            _keep = null;
            return null;
        }

        var delta = pageEnd - tops;
        for (var i = keep.Texts; i < _texts.Count; i++)
        {
            _texts[i] = _texts[i] with { Top = _texts[i].Top + delta };
        }

        for (var i = keep.Markers; i < _markers.Count; i++)
        {
            _markers[i] = _markers[i] with { Top = _markers[i].Top + delta };
        }

        foreach (var box in boxes.Where(box => box.Top >= tops - Epsilon))
        {
            (box.Top, box.Bottom) = (box.Top + delta, box.Bottom + delta);
        }

        for (var i = keep.Anchors; i < _anchorOrder.Count; i++)
        {
            _anchors[_anchorOrder[i]] += delta;
        }

        for (var i = keep.Headings; i < _headings.Count; i++)
        {
            _headings[i] = _headings[i] with { Top = _headings[i].Top + delta };
        }

        _keep = null;
        return delta;
    }
}
