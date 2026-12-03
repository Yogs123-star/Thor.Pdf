// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers;
using System.Numerics;

namespace Thor.Pdf.Text;

/// <summary>Finds glyphs drawn twice at the same place, a common way to fake bold, so that they are read once.</summary>
internal static partial class TextLayoutEngine
{
    private const double DuplicateToleranceRatio = 0.2;
    private const double DuplicateCellSize = 8;

    /// <summary>Glyphs of a line closer than the tolerance that <see cref="HasNoPossibleTwin"/> compares before giving up.</summary>
    private const int MaxCloseGlyphs = 8;

    /// <summary>
    /// Drops glyphs drawn again with the same text at almost the same place, and glyphs without text. Writes the
    /// indices of the glyphs kept to <paramref name="kept"/>, in drawing order, and returns their number, with the
    /// number of characters of their text in <paramref name="characters"/>.
    /// </summary>
    /// <remarks>
    /// Glyphs kept are indexed by the 8-point cell of their baseline start. The tolerance never exceeds a cell, so a
    /// twin lies in the same cell or in a neighbouring one; a neighbour is searched only when the glyph lies closer
    /// to that side than the tolerance.
    /// </remarks>
    private static int RemoveDuplicates(ReadOnlySpan<EmittedGlyph> glyphs, int[] kept, out int characters)
    {
        if (HasNoPossibleTwin(glyphs))
        {
            return KeepAllWithText(glyphs, kept, out characters);
        }

        var capacity = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(16, 2 * glyphs.Length));
        var columns = ArrayPool<long>.Shared.Rent(capacity);
        var rows = ArrayPool<long>.Shared.Rent(capacity);
        var heads = ArrayPool<int>.Shared.Rent(capacity);
        var previous = ArrayPool<int>.Shared.Rent(glyphs.Length);
        try
        {
            var cells = new CellIndex(columns.AsSpan(0, capacity), rows.AsSpan(0, capacity), heads.AsSpan(0, capacity), previous);
            var count = 0;
            characters = 0;
            for (var index = 0; index < glyphs.Length; index++)
            {
                ref readonly var glyph = ref glyphs[index];
                if (glyph.IsWhitespace ? glyph.Text.Length > 0 : IndexUnlessTwin(glyphs, in glyph, cells, kept, count))
                {
                    kept[count++] = index;
                    characters += glyph.Text.Length;
                }
            }

            return count;
        }
        finally
        {
            ArrayPool<long>.Shared.Return(columns);
            ArrayPool<long>.Shared.Return(rows);
            ArrayPool<int>.Shared.Return(heads);
            ArrayPool<int>.Shared.Return(previous);
        }
    }

    /// <summary>
    /// True when the drawing order shows that no glyph can be the twin of one drawn before it, as on most pages drawn
    /// in reading order. The filter would then keep every glyph with text, and is skipped.
    /// </summary>
    /// <remarks>
    /// <para>
    /// In drawing order, every glyph but whitespace either follows the previous one on its line, further right, or
    /// starts a new line, at least its own tolerance below every glyph before it; every glyph of a line lies at least
    /// its tolerance below every glyph of the earlier lines; and no glyph of its line closer than its tolerance along
    /// X has the same text. A twin needs the same text and both starts within the tolerance: two glyphs of different
    /// lines are too far apart along Y, two glyphs of a line too far along X, since X only grows along the line, or
    /// differ in text.
    /// </para>
    /// <para>
    /// Rounding is monotonic, so the differences the twin test computes are at least the ones checked here. Each test
    /// is written so that a NaN fails it and leads to the full filter, as does a run of more than
    /// <see cref="MaxCloseGlyphs"/> glyphs closer than the tolerance.
    /// </para>
    /// </remarks>
    private static bool HasNoPossibleTwin(ReadOnlySpan<EmittedGlyph> glyphs)
    {
        var previousX = double.PositiveInfinity;
        var lowest = double.PositiveInfinity;
        var lowestBeforeLine = double.PositiveInfinity;
        var lineStart = 0;
        for (var index = 0; index < glyphs.Length; index++)
        {
            ref readonly var glyph = ref glyphs[index];
            if (glyph.IsWhitespace)
            {
                continue;
            }

            var tolerance = Math.Min(DuplicateToleranceRatio * Math.Max(glyph.FontSize, 1), DuplicateCellSize);
            var (x, y) = (glyph.BaselineStart.X, glyph.BaselineStart.Y);
            if (x > previousX)
            {
                if (!(lowestBeforeLine - y >= tolerance) || HasSameTextClose(glyphs[lineStart..index], in glyph, tolerance))
                {
                    return false;
                }
            }
            else if (lowest - y >= tolerance)
            {
                lowestBeforeLine = lowest;
                lineStart = index;
            }
            else
            {
                return false;
            }

            previousX = x;
            lowest = Math.Min(lowest, y);
        }

        return true;
    }

    /// <summary>
    /// True when a glyph of <paramref name="line"/>, drawn before <paramref name="glyph"/> with X growing, has its text
    /// and starts closer than the tolerance along X, or when more than <see cref="MaxCloseGlyphs"/> glyphs are that close.
    /// </summary>
    private static bool HasSameTextClose(ReadOnlySpan<EmittedGlyph> line, in EmittedGlyph glyph, double tolerance)
    {
        var close = 0;
        for (var i = line.Length - 1; i >= 0; i--)
        {
            ref readonly var other = ref line[i];
            if (other.IsWhitespace)
            {
                continue;
            }

            if (glyph.BaselineStart.X - other.BaselineStart.X >= tolerance)
            {
                return false;
            }

            if (++close > MaxCloseGlyphs || string.Equals(other.Text, glyph.Text, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>What <see cref="RemoveDuplicates"/> keeps when no glyph has a twin: every glyph with text.</summary>
    private static int KeepAllWithText(ReadOnlySpan<EmittedGlyph> glyphs, int[] kept, out int characters)
    {
        var count = 0;
        characters = 0;
        for (var index = 0; index < glyphs.Length; index++)
        {
            if (glyphs[index].Text.Length > 0)
            {
                kept[count++] = index;
                characters += glyphs[index].Text.Length;
            }
        }

        return count;
    }

    /// <summary>
    /// The cell of a coordinate, and the neighbouring cells (-1 below, +1 above) that may hold a coordinate closer than
    /// <paramref name="tolerance"/>. The cell borders are exact multiples of the cell size, and rounding is monotonic:
    /// when the distance to a border, as computed, reaches the tolerance, so does the distance to any point beyond it.
    /// </summary>
    private static (long Cell, int Low, int High) Neighbours(double value, double tolerance)
    {
        var cell = Math.Floor(value / DuplicateCellSize);
        var border = cell * DuplicateCellSize;
        return ((long)cell, value - border < tolerance ? -1 : 0, border + DuplicateCellSize - value < tolerance ? 1 : 0);
    }

    /// <summary>
    /// True when no glyph kept so far is a twin of <paramref name="glyph"/>; the glyph is then indexed in its cell as
    /// glyph number <paramref name="count"/>. The slot of its cell is found once, for the search and the insertion.
    /// </summary>
    private static bool IndexUnlessTwin(ReadOnlySpan<EmittedGlyph> glyphs, in EmittedGlyph glyph, CellIndex cells, int[] kept, int count)
    {
        var tolerance = Math.Min(DuplicateToleranceRatio * Math.Max(glyph.FontSize, 1), DuplicateCellSize);
        var column = Neighbours(glyph.BaselineStart.X, tolerance);
        var row = Neighbours(glyph.BaselineStart.Y, tolerance);
        var slot = cells.Find(column.Cell, row.Cell);
        if (HasTwinNear(glyphs, in glyph, tolerance, cells, kept, column, row, slot))
        {
            return false;
        }

        cells.Add(slot, column.Cell, row.Cell, count);
        return true;
    }

    /// <summary>
    /// Searches the cell, whose slot is <paramref name="slot"/>, and the neighbours <see cref="Neighbours"/> selected.
    /// Cell numbers add without overflow checks, so the cell of a huge coordinate, clamped to the range of
    /// <see cref="long"/>, is still searched.
    /// </summary>
    private static bool HasTwinNear(ReadOnlySpan<EmittedGlyph> glyphs, in EmittedGlyph glyph, double tolerance, CellIndex cells, int[] kept, (long Cell, int Low, int High) column, (long Cell, int Low, int High) row, int slot)
    {
        for (var dx = column.Low; dx <= column.High; dx++)
        {
            for (var dy = row.Low; dy <= row.High; dy++)
            {
                var first = dx == 0 && dy == 0 ? cells.FirstAt(slot) : cells.First(column.Cell + dx, row.Cell + dy);
                for (var entry = first; entry >= 0; entry = cells.Next(entry))
                {
                    if (IsTwin(in glyph, in glyphs[kept[entry]], tolerance))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool IsTwin(in EmittedGlyph a, in EmittedGlyph b, double tolerance) =>
        string.Equals(a.Text, b.Text, StringComparison.Ordinal)
        && Math.Abs(a.BaselineStart.X - b.BaselineStart.X) < tolerance
        && Math.Abs(a.BaselineStart.Y - b.BaselineStart.Y) < tolerance
        && Math.Abs(a.BaselineEnd.X - b.BaselineEnd.X) < tolerance
        && Math.Abs(a.BaselineEnd.Y - b.BaselineEnd.Y) < tolerance
        && (a.Direction.X * b.Direction.X) + (a.Direction.Y * b.Direction.Y) > 0.99;

    /// <summary>
    /// The glyphs kept so far, by cell: an open-addressing hash table from a cell to the last glyph kept in it, each
    /// glyph pointing to the one kept before it in the same cell. It lives in arrays rented by the caller; the table
    /// has a power-of-two size, at least twice the number of glyphs, so that probes stay short.
    /// </summary>
    private readonly ref struct CellIndex
    {
        private readonly Span<long> _columns;
        private readonly Span<long> _rows;

        /// <summary>One more than the index of the last glyph kept in the slot's cell; 0 for an empty slot.</summary>
        private readonly Span<int> _heads;

        /// <summary>For each glyph kept, one more than the index of the previous glyph of its cell; 0 for the first.</summary>
        private readonly Span<int> _previous;
        private readonly int _shift;

        public CellIndex(Span<long> columns, Span<long> rows, Span<int> heads, Span<int> previous)
        {
            heads.Clear();
            _columns = columns;
            _rows = rows;
            _heads = heads;
            _previous = previous;
            _shift = 64 - BitOperations.Log2((uint)heads.Length);
        }

        /// <summary>The index of the last glyph kept in the cell, or -1.</summary>
        public int First(long column, long row) => FirstAt(Find(column, row));

        /// <summary>The index of the last glyph kept in the cell of a slot found by <see cref="Find"/>, or -1.</summary>
        public int FirstAt(int slot) => _heads[slot] - 1;

        /// <summary>The index of the glyph kept before <paramref name="index"/> in its cell, or -1.</summary>
        public int Next(int index) => _previous[index] - 1;

        /// <summary>Adds glyph <paramref name="index"/> to its cell, at the slot <see cref="Find"/> gave for that cell with no insertion since.</summary>
        public void Add(int slot, long column, long row, int index)
        {
            _columns[slot] = column;
            _rows[slot] = row;
            _previous[index] = _heads[slot];
            _heads[slot] = index + 1;
        }

        /// <summary>The slot of the cell, or the empty slot where it belongs. Fibonacci hashing, then linear probing.</summary>
        public int Find(long column, long row)
        {
            var hash = unchecked(((ulong)column * 0x9E3779B97F4A7C15UL) ^ ((ulong)row * 0xC2B2AE3D27D4EB4FUL));
            var slot = (int)(hash >> _shift);
            while (_heads[slot] != 0 && (_columns[slot] != column || _rows[slot] != row))
            {
                slot = (slot + 1) & (_heads.Length - 1);
            }

            return slot;
        }
    }
}
