// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Collections;
using Thor.Pdf.Objects;
using Thor.Pdf.Parsing;

namespace Thor.Pdf.Document;

/// <summary>
/// The pages of a document, found on demand through the /Count entries of the page tree (ISO 32000-1, 7.7.3.2), so that
/// reading one page of a large file does not load the others. When a count proves wrong, the whole tree is walked
/// instead and the list takes the pages that walk finds. Thread-safe.
/// </summary>
internal sealed class PageList : IReadOnlyList<PdfPage>
{
    /// <summary>
    /// A root with up to this many kids has them all counted when <see cref="Count"/> is first read, so that the count is
    /// right before any page is. Counting them at opening made the first page of a 2,000-page file cost 2.5 times as much.
    /// </summary>
    private const int KidsCountedForCount = 64;

    private readonly PdfDocument _document;
    private readonly PdfFileReader _reader;
    private readonly PdfObject _root;
    private readonly object _sync = new();
    private readonly int _count;
    private readonly Dictionary<int, PdfPage> _found = [];

    // For each node descended into, the index just past each kid examined so far, kids taken in order.
    private readonly Dictionary<PdfDictionary, List<int>> _ends = new(ReferenceEqualityComparer.Instance);

    // Every reference counted so far, anywhere in the tree. One met twice is a cycle or a shared kid, which the walk reads once.
    private readonly HashSet<int> _counted = [];

    // Run under the lock; a walk that fails is raised again on later calls rather than repeated.
    private readonly Lazy<PdfPage[]> _walk;

    private bool _rootKidsCounted;

    public PageList(PdfDocument document, PdfFileReader reader)
    {
        _document = document;
        _reader = reader;
        _walk = new Lazy<PdfPage[]>(Walk, LazyThreadSafetyMode.None);
        _root = PageTree.Root(reader);
        if (_root is PdfReference reference)
        {
            _counted.Add(reference.Id.Number);
        }

        _count = RootCount();
        if (_count == 0)
        {
            _ = _walk.Value;
        }
    }

    public int Count
    {
        get
        {
            lock (_sync)
            {
                CountRootKids(KidsCountedForCount);
                return Walked?.Length ?? _count;
            }
        }
    }

    private PdfPage[]? Walked => _walk.IsValueCreated ? _walk.Value : null;

    public PdfPage this[int index] => Find(index) ?? throw new ArgumentOutOfRangeException(nameof(index));

    /// <summary>The page at <paramref name="index"/>, or null when the document has fewer pages.</summary>
    public PdfPage? Find(int index)
    {
        lock (_sync)
        {
            // A page past the root's count is looked for in every kid of the root, which a count too small can hide.
            if (index >= _count)
            {
                CountRootKids(int.MaxValue);
            }

            var walked = Walked;
            if (index < 0 || index >= (walked?.Length ?? _count))
            {
                return null;
            }

            if (walked is not null)
            {
                return walked[index];
            }

            if (_found.TryGetValue(index, out var page))
            {
                return page;
            }

            if (Descend(index) is { } node)
            {
                return _found[index] = new PdfPage(_document, node, index + 1);
            }

            walked = _walk.Value;
            return index < walked.Length ? walked[index] : null;
        }
    }

    public IEnumerator<PdfPage> GetEnumerator()
    {
        // Indexed rather than over a snapshot: a walk started by a lying count changes what follows.
        for (var i = 0; Find(i) is { } page; i++)
        {
            yield return page;
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>The /Count of the root when it can be trusted until proven wrong; 0 to walk the tree at once.</summary>
    private int RootCount()
    {
        if (_reader.Resolve(_root) is not PdfDictionary node || PageTree.KidsOf(node, _reader) is not { } kids)
        {
            return 0;
        }

        // More kids than pages is a count too small, unless some kids hold no page: the walk is right either way.
        var count = node.GetInt("Count", _reader, 0);
        if (count is <= 0 or > PageTree.MaxPages || kids.Count > count)
        {
            return 0;
        }

        return count;
    }

    /// <summary>Counts every kid of the root, once, when there are at most <paramref name="maxKids"/>; walks the tree if they do not hold the root's count.</summary>
    private void CountRootKids(int maxKids)
    {
        if (_rootKidsCounted || Walked is not null || _reader.Resolve(_root) is not PdfDictionary node
            || PageTree.KidsOf(node, _reader) is not { } kids || kids.Count > maxKids)
        {
            return;
        }

        _rootKidsCounted = true;
        if (FindKid(node, kids, _count - 1, _count).Kid < 0)
        {
            _ = _walk.Value;
        }
    }

    private PdfPage[] Walk()
    {
        var nodes = PageTree.Collect(_reader, _root);
        var pages = new PdfPage[nodes.Count];
        for (var i = 0; i < pages.Length; i++)
        {
            pages[i] = _found.TryGetValue(i, out var page) && ReferenceEquals(page.Node.Page, nodes[i].Page)
                ? page
                : new PdfPage(_document, nodes[i], i + 1);
        }

        _found.Clear();
        _ends.Clear();
        _counted.Clear();
        return pages;
    }

    /// <summary>Goes down the tree to the page at <paramref name="index"/>; null when a count or a node proves wrong.</summary>
    private PageNode? Descend(int index)
    {
        var inherited = default(InheritedAttributes);
        var current = _root;
        var remaining = index;
        var total = _count;
        while (true)
        {
            // Every node below the root was counted once, as a kid, so a cycle shows up as a reference counted twice.
            if (_reader.Resolve(current) is not PdfDictionary node)
            {
                return null;
            }

            inherited = inherited.Apply(node, _reader);
            if (PageTree.KidsOf(node, _reader) is not { } kids)
            {
                return remaining == 0 ? inherited.ToPage(node, current) : null;
            }

            var (kid, before, size) = FindKid(node, kids, remaining, total);
            if (kid < 0)
            {
                return null;
            }

            remaining -= before;
            total = size;
            current = kids[kid];
        }
    }

    /// <summary>
    /// The kid holding the page <paramref name="remaining"/> pages into a node of <paramref name="total"/> pages, the pages
    /// before it and its own; -1 when none does, or when the kids counted so far prove the total wrong.
    /// </summary>
    private (int Kid, int Before, int Size) FindKid(PdfDictionary node, PdfArray kids, int remaining, int total)
    {
        if (!_ends.TryGetValue(node, out var ends))
        {
            _ends[node] = ends = [];
        }

        // Kids are counted up to the page asked for. Once they reach the total, the others are counted too: they must hold no page.
        while (ends.Count < kids.Count && (ends.Count == 0 || ends[^1] <= remaining || ends[^1] == total))
        {
            var kid = kids[ends.Count];
            if (kid is PdfReference reference && !_counted.Add(reference.Id.Number))
            {
                return (-1, 0, 0);
            }

            var size = PagesIn(kid);
            var end = (ends.Count == 0 ? 0L : ends[^1]) + size;
            // No node holds more pages than its parent counted for it, which also keeps the sums within an int.
            if (size < 0 || end > total)
            {
                return (-1, 0, 0);
            }

            ends.Add((int)end);
        }

        // Every kid counted: they must hold the total, or the pages asked for past theirs would be looked for in vain.
        if (ends.Count == kids.Count && (ends.Count == 0 ? 0 : ends[^1]) != total)
        {
            return (-1, 0, 0);
        }

        var low = 0;
        var high = ends.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (ends[middle] > remaining)
            {
                high = middle;
            }
            else
            {
                low = middle + 1;
            }
        }

        var before = low == 0 ? 0 : ends[low - 1];
        return low < ends.Count ? (low, before, ends[low] - before) : (-1, 0, 0);
    }

    /// <summary>How many pages a kid holds: 1 for a page, its /Count for a node, 0 for what the walk skips, -1 for an unusable count.</summary>
    private int PagesIn(PdfObject kid)
    {
        if (_reader.Resolve(kid) is not PdfDictionary node)
        {
            return 0;
        }

        return PageTree.KidsOf(node, _reader) is null ? 1 : node.GetInt("Count", _reader, -1) is var count and >= 0 ? count : -1;
    }
}
