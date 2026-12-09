// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Model;
using Cos = Thor.Pdf.Objects;

namespace Thor.Pdf.Document;

/// <summary>
/// The page list of a document once a page has been added, removed, moved or rotated. Each page is an object of this
/// document; a page of another document is copied in when it is added, with every object it reaches but the pages and
/// page tree nodes of its document. On save, the page tree is written again as one node holding every page, inherited
/// attributes copied onto each page, and every page object no longer in the list is written as null wherever something
/// still refers to it. Callers hold the document's edit lock.
/// </summary>
internal sealed partial class PageEdits
{
    private readonly PdfDocument _document;
    private readonly EditedObjects _edits;
    private readonly List<Slot> _slots = [];

    /// <summary>The page object numbers of <see cref="_slots"/>, for duplicate checks in constant time.</summary>
    private readonly HashSet<int> _inSlots = [];

    /// <summary>Every page object this list has held: the original pages and every copy made.</summary>
    private readonly HashSet<int> _pagesEverHeld = [];

    /// <summary>For each document pages were copied from: its object numbers to the numbers of their copies here.</summary>
    private readonly Dictionary<PdfDocument, Copies> _copies = new(ReferenceEqualityComparer.Instance);

    private readonly PdfReference _tree;
    private PageView? _view;

    public PageEdits(PdfDocument document, EditedObjects edits, IReadOnlyList<PdfPage> pages)
    {
        _document = document;
        _edits = edits;
        _tree = edits.Add(new PdfDictionary());
        foreach (var page in pages)
        {
            var number = page.Node.Number;
            if (number <= 0 || _pagesEverHeld.Contains(number))
            {
                number = CopyOwnPage(page);
            }
            else if (edits.Get(number) is PdfDictionary dictionary)
            {
                // The page tree is written again as one node: what a page inherited from the others goes on the page.
                Inherit(dictionary, page.Node, value => edits.Copy(value));
            }

            Hold(_slots.Count, new Slot(page, number, page.Rotation));
        }
    }

    /// <summary>The pages in their new order, read from the document each comes from. A snapshot: later edits make a new one.</summary>
    public IReadOnlyList<PdfPage> Pages => _view ??= new PageView([.. _slots]);

    public int Count => _slots.Count;

    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is past the end.</exception>
    public void Insert(int index, PdfPage page)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index, _slots.Count);
        int number;
        if (ReferenceEquals(page.Document, _document))
        {
            number = page.Node.Number;
            if (number <= 0 || _inSlots.Contains(number))
            {
                number = CopyOwnPage(page);
            }
        }
        else
        {
            number = CopyForeignPage(page);
        }

        Hold(index, new Slot(page, number, page.Rotation));
    }

    /// <summary>Adds a page with nothing on it, empty resources and a media box of the given size, at the end.</summary>
    public void AddBlank(double width, double height)
    {
        var mediaBox = new PdfArray([new PdfNumber(0), new PdfNumber(0), new PdfNumber(width), new PdfNumber(height)]);
        var page = new PdfDictionary { ["Type"] = new PdfName("Page"), ["MediaBox"] = mediaBox, ["Resources"] = new PdfDictionary() };
        var number = _edits.Add(page).Number;
        var node = new PageNode(
            (Cos.PdfDictionary)ModelConversion.ToInternal(page),
            (Cos.PdfDictionary)ModelConversion.ToInternal(new PdfDictionary()),
            (Cos.PdfArray)ModelConversion.ToInternal(mediaBox),
            CropBox: null,
            Rotate: 0,
            number);
        Hold(_slots.Count, new Slot(new PdfPage(_document, node, _slots.Count + 1), number, 0));
    }

    /// <summary>The number of the page object at <paramref name="index"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is out of range.</exception>
    public int NumberAt(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _slots.Count);
        return _slots[index].Number;
    }

    public void RemoveAt(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _slots.Count);
        _inSlots.Remove(_slots[index].Number);
        _slots.RemoveAt(index);
        _view = null;
    }

    public void Move(int from, int to)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(from);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(from, _slots.Count);
        ArgumentOutOfRangeException.ThrowIfNegative(to);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(to, _slots.Count);
        var slot = _slots[from];
        _slots.RemoveAt(from);
        _slots.Insert(to, slot);
        _view = null;
    }

    public void SetRotation(int index, int rotation)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _slots.Count);
        if (rotation % 90 != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(rotation), rotation, "A page turns by quarter turns: 0, 90, 180 or 270 degrees.");
        }

        _slots[index] = _slots[index] with { Rotation = ((rotation % 360) + 360) % 360 };
        _view = null;
    }

    /// <summary>Writes the page tree into the edits, and returns the objects to write as null: the pages no longer held.</summary>
    public HashSet<int> Apply()
    {
        WriteOutlines();
        var kids = new PdfArray();
        foreach (var slot in _slots)
        {
            if (_edits.Get(slot.Number) is not PdfDictionary page)
            {
                continue; // The page object was replaced by something else through SetObject: it is no page any more.
            }

            page["Type"] = new PdfName("Page");
            page["Parent"] = _tree;
            page["Rotate"] = slot.Rotation == 0 ? null : new PdfNumber(slot.Rotation);
            kids.Add(new PdfReference(slot.Number, 0));
        }

        _edits.Set(_tree.Number, new PdfDictionary { ["Type"] = new PdfName("Pages"), ["Kids"] = kids, ["Count"] = new PdfNumber(kids.Count) });
        if (_edits.Get(_edits.RootNumber) is PdfDictionary catalog)
        {
            catalog["Pages"] = _tree;
        }

        var removed = new HashSet<int>(_pagesEverHeld);
        foreach (var copies in _copies.Values)
        {
            // Pages and page tree nodes of other documents that something copied refers to, never added themselves.
            removed.UnionWith(copies.Reserved);
        }

        removed.ExceptWith(_inSlots);
        return removed;
    }

    private void Hold(int index, Slot slot)
    {
        _slots.Insert(index, slot);
        _inSlots.Add(slot.Number);
        _pagesEverHeld.Add(slot.Number);
        _view = null;
    }

    /// <summary>
    /// A copy of a page of this document under a new number, as edited, its references kept (so the copy shares its
    /// annotations with the page), its inherited attributes on it.
    /// </summary>
    private int CopyOwnPage(PdfPage page)
    {
        var read = page.Node.Number > 0 && _edits.GetInternal(page.Node.Number) is Cos.PdfDictionary edited ? edited : page.Node.Page;
        var copy = (PdfDictionary)_edits.Copy(read);
        Inherit(copy, page.Node, value => _edits.Copy(value));
        return _edits.Add(copy).Number;
    }

    private int CopyForeignPage(PdfPage page)
    {
        var source = page.Document;
        if (!_copies.TryGetValue(source, out var copies))
        {
            copies = new Copies();
            _copies[source] = copies;
            try
            {
                ReadOutline(source, copies);
            }
            catch (PdfException)
            {
                // A broken outline costs the bookmarks of this document, not its pages.
            }
        }

        // Undone if the copy fails, so that a later copy does not take a placeholder that was never filled.
        var mapped = new List<int>();
        var filled = new List<int>();
        try
        {
            return CopyForeignPage(page, source, copies, mapped, filled);
        }
        catch
        {
            foreach (var sourceNumber in mapped)
            {
                copies.Numbers.Remove(sourceNumber);
            }

            copies.Reserved.UnionWith(filled);
            throw;
        }
    }

    private int CopyForeignPage(PdfPage page, PdfDocument source, Copies copies, List<int> mapped, List<int> filled)
    {
        var sourceNumber = page.Node.Number;

        // A page another copied page links to already has its number: the copy takes it, once.
        int number;
        if (sourceNumber > 0 && copies.Numbers.TryGetValue(sourceNumber, out var reserved) && copies.Reserved.Remove(reserved))
        {
            number = reserved;
            filled.Add(reserved);
        }
        else
        {
            number = _edits.Add(PdfNull.Instance).Number;
            if (sourceNumber > 0 && copies.Numbers.TryAdd(sourceNumber, number))
            {
                mapped.Add(sourceNumber);
            }
        }

        var pending = new Queue<(Cos.PdfObject Source, int Target)>();
        var read = sourceNumber > 0 && source.ReadForCopy(sourceNumber) is Cos.PdfDictionary edited ? edited : page.Node.Page;
        var copy = (PdfDictionary)ToPublic(source, read);
        copy["Parent"] = null; // Removed before remapping: it would bring the source's whole page tree along.
        Remap(copy, reference => MapReference(source, reference, copies, pending, mapped));
        Inherit(copy, page.Node, value => Remap(ToPublic(source, value), reference => MapReference(source, reference, copies, pending, mapped)));
        _edits.Set(number, copy);

        Drain(source, copies, pending, mapped);
        JoinFields(source, copy, copies, pending, mapped);
        Drain(source, copies, pending, mapped);
        return number;
    }

    /// <summary>Copies every object queued, and those they reach, iteratively: annotation chains and form fields can be long.</summary>
    private void Drain(PdfDocument source, Copies copies, Queue<(Cos.PdfObject Source, int Target)> pending, List<int> mapped)
    {
        while (pending.TryDequeue(out var next))
        {
            var target = Remap(ToPublic(source, next.Source), reference => MapReference(source, reference, copies, pending, mapped));
            _edits.Set(next.Target, target);
        }
    }

    private static PdfObject ToPublic(PdfDocument source, Cos.PdfObject value) =>
        ModelConversion.ToPublic(value, source.Reader, source.Reader.Options.MaxDecodedStreamBytes);

    /// <summary>
    /// The reference here for a reference of the source: a new number the first time, given once per source object.
    /// A page or page tree node of the source is not copied: its number is kept for it, in case it is added later.
    /// </summary>
    private PdfReference MapReference(PdfDocument source, PdfReference reference, Copies copies, Queue<(Cos.PdfObject, int)> pending, List<int> mapped)
    {
        if (copies.Numbers.TryGetValue(reference.Number, out var known))
        {
            return new PdfReference(known, 0);
        }

        var target = _edits.Add(PdfNull.Instance).Number;
        copies.Numbers[reference.Number] = target;
        mapped.Add(reference.Number);
        var value = source.ReadForCopy(reference.Number);
        if (value is Cos.PdfDictionary dictionary && dictionary.Get("Type") is Cos.PdfName { Value: "Page" or "Pages" })
        {
            copies.Reserved.Add(target); // Filled if that page is added later; written as null otherwise.
        }
        else
        {
            pending.Enqueue((value, target));
        }

        return new PdfReference(target, 0);
    }

    /// <summary>Puts on <paramref name="page"/> the attributes it inherited from the page tree, when it lacks them.</summary>
    private static void Inherit(PdfDictionary page, PageNode node, Func<Cos.PdfObject, PdfObject> copy)
    {
        if (!page.ContainsKey("Resources"))
        {
            page["Resources"] = copy(node.Resources);
        }

        if (!page.ContainsKey("MediaBox") && node.MediaBox is { } mediaBox)
        {
            page["MediaBox"] = copy(mediaBox);
        }

        if (!page.ContainsKey("CropBox") && node.CropBox is { } cropBox)
        {
            page["CropBox"] = copy(cropBox);
        }
    }

    /// <summary>Replaces every reference held directly in <paramref name="value"/>, in place, and returns it.</summary>
    private static PdfObject Remap(PdfObject value, Func<PdfReference, PdfReference> map)
    {
        var pending = new Stack<PdfObject>();
        pending.Push(value);
        while (pending.TryPop(out var current))
        {
            switch (current)
            {
                case PdfArray array:
                    for (var i = 0; i < array.Count; i++)
                    {
                        if (array[i] is PdfReference reference)
                        {
                            array[i] = map(reference);
                        }
                        else
                        {
                            pending.Push(array[i]);
                        }
                    }

                    break;
                case PdfDictionary dictionary:
                    foreach (var key in dictionary.Keys.ToArray())
                    {
                        if (dictionary[key] is PdfReference reference)
                        {
                            dictionary[key] = map(reference);
                        }
                        else
                        {
                            pending.Push(dictionary[key]!);
                        }
                    }

                    break;
                case PdfStream stream:
                    pending.Push(stream.Dictionary);
                    break;
            }
        }

        return value is PdfReference top ? map(top) : value;
    }

    /// <param name="Page">The page as read, from the document it comes from.</param>
    /// <param name="Number">The number of its page object in this document.</param>
    /// <param name="Rotation">Its rotation: 0, 90, 180 or 270.</param>
    private sealed record Slot(PdfPage Page, int Number, int Rotation);

    private sealed class Copies
    {
        public Dictionary<int, int> Numbers { get; } = [];

        /// <summary>Numbers given to source pages that copied objects refer to, while those pages are not added.</summary>
        public HashSet<int> Reserved { get; } = [];

        /// <summary>The bookmarks of that document, read when its first page was copied.</summary>
        public List<OutlineItem> Outline { get; set; } = [];
    }

    /// <summary>The pages of a snapshot of the slots, each made on first read.</summary>
    private sealed class PageView(Slot[] slots) : IReadOnlyList<PdfPage>
    {
        private readonly PdfPage?[] _pages = new PdfPage?[slots.Length];

        public int Count => slots.Length;

        public PdfPage this[int index]
        {
            get
            {
                if (Volatile.Read(ref _pages[index]) is { } made)
                {
                    return made;
                }

                var slot = slots[index];
                var page = new PdfPage(slot.Page.Document, slot.Page.Node with { Rotate = slot.Rotation }, index + 1);
                return Interlocked.CompareExchange(ref _pages[index], page, null) ?? page;
            }
        }

        public IEnumerator<PdfPage> GetEnumerator()
        {
            for (var i = 0; i < slots.Length; i++)
            {
                yield return this[i];
            }
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
