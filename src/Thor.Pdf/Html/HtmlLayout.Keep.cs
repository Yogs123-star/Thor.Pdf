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

    // Each change of a list counter, with the value before it, so that a table row laid out again counts its items once.
    private readonly List<(HtmlElement List, int? Before)> _counterChanges = [];

    /// <summary>
    /// How much had been laid out when a kept block or a table row started, the boxes then waiting for their top, and
    /// the markers and anchors waiting for a line.
    /// </summary>
    private sealed record Snapshot(
        int Texts, int Boxes, int Markers, int Anchors, int Headings, int Open, Box[] Awaiting,
        PendingMarker[] PendingMarkers, List<HtmlElement> PendingAnchors, int PendingAnchorCount, int Counters);

    private Snapshot TakeSnapshot() => new(
        _texts.Count, _boxes.Count, _markers.Count, _anchorOrder.Count, _headings.Count, _open.Count, [.. _awaitingTop],
        [.. _pendingMarkers], _pendingAnchors, _pendingAnchors.Count, _counterChanges.Count);

    /// <summary>Takes back what was laid out since <paramref name="snapshot"/>, to lay it out again elsewhere.</summary>
    private void Rollback(Snapshot snapshot)
    {
        _texts.RemoveRange(snapshot.Texts, _texts.Count - snapshot.Texts);
        _boxes.RemoveRange(snapshot.Boxes, _boxes.Count - snapshot.Boxes);
        _markers.RemoveRange(snapshot.Markers, _markers.Count - snapshot.Markers);
        _headings.RemoveRange(snapshot.Headings, _headings.Count - snapshot.Headings);
        _open.RemoveRange(snapshot.Open, _open.Count - snapshot.Open);
        for (var i = _anchorOrder.Count - 1; i >= snapshot.Anchors; i--)
        {
            _anchors.Remove(_anchorOrder[i]);
        }

        _anchorOrder.RemoveRange(snapshot.Anchors, _anchorOrder.Count - snapshot.Anchors);
        UndoCounters(snapshot.Counters);
        foreach (var box in snapshot.Awaiting)
        {
            box.Top = null;
        }

        _awaitingTop.Clear();
        _awaitingTop.AddRange(snapshot.Awaiting);
        _pendingMarkers.Clear();
        _pendingMarkers.AddRange(snapshot.PendingMarkers);
        _pendingAnchors = snapshot.PendingAnchors;
        _pendingAnchors.RemoveRange(snapshot.PendingAnchorCount, _pendingAnchors.Count - snapshot.PendingAnchorCount);
    }

    /// <summary>Gives the list counters back the values they had when <paramref name="count"/> changes had been made.</summary>
    private void UndoCounters(int count)
    {
        for (var i = _counterChanges.Count - 1; i >= count; i--)
        {
            if (_counterChanges[i] is (var list, { } before))
            {
                _listCounters[list] = before;
            }
            else
            {
                _listCounters.Remove(_counterChanges[i].List);
            }
        }

        _counterChanges.RemoveRange(count, _counterChanges.Count - count);
    }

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
