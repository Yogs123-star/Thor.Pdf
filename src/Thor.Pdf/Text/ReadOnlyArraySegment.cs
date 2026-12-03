// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Collections;

namespace Thor.Pdf.Text;

/// <summary>
/// A read-only view of part of an array. A page and its lines share one glyph array through such views, so that the
/// lines need no copy of their glyphs. It implements <see cref="IList{T}"/> as read-only, like
/// <see cref="System.Collections.ObjectModel.ReadOnlyCollection{T}"/>, so that LINQ keeps its fast paths for counting
/// and copying.
/// </summary>
internal sealed class ReadOnlyArraySegment<T> : IList<T>, IReadOnlyList<T>
{
    private const string ReadOnlyMessage = "The collection is read-only.";

    private readonly T[] _array;
    private readonly int _offset;

    public ReadOnlyArraySegment(T[] array, int offset, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, array.Length - offset);
        _array = array;
        _offset = offset;
        Count = count;
    }

    public int Count { get; }

    public bool IsReadOnly => true;

    public T this[int index] =>
        (uint)index < (uint)Count ? _array[_offset + index] : throw new ArgumentOutOfRangeException(nameof(index));

    T IList<T>.this[int index]
    {
        get => this[index];
        set => throw new NotSupportedException(ReadOnlyMessage);
    }

    public int IndexOf(T item)
    {
        var index = Array.IndexOf(_array, item, _offset, Count);
        return index < 0 ? -1 : index - _offset;
    }

    public bool Contains(T item) => IndexOf(item) >= 0;

    public void CopyTo(T[] array, int arrayIndex) => Array.Copy(_array, _offset, array, arrayIndex, Count);

    public IEnumerator<T> GetEnumerator()
    {
        for (var i = 0; i < Count; i++)
        {
            yield return _array[_offset + i];
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    void IList<T>.Insert(int index, T item) => throw new NotSupportedException(ReadOnlyMessage);

    void IList<T>.RemoveAt(int index) => throw new NotSupportedException(ReadOnlyMessage);

    void ICollection<T>.Add(T item) => throw new NotSupportedException(ReadOnlyMessage);

    void ICollection<T>.Clear() => throw new NotSupportedException(ReadOnlyMessage);

    bool ICollection<T>.Remove(T item) => throw new NotSupportedException(ReadOnlyMessage);
}
