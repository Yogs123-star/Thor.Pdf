// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Drawing;

namespace Thor.Pdf.Tests.Drawing;

/// <summary>Arabic joining forms, lam alef, and right-to-left reordering.</summary>
public sealed class ArabicTextTests
{
    private static string Shape(string text) => ArabicText.Shape(text, _ => true);

    [Fact]
    public void Letters_TakeTheFormTheirNeighboursGive()
    {
        // سلام: seen initial, lam medial... then alef final? Lam alef forms the ligature instead, final after seen; meem isolated.
        Assert.Equal("ﺳﻼﻡ", Shape("سلام"));
        // بيت: beh initial, yeh medial, teh final.
        Assert.Equal("ﺑﻴﺖ", Shape("بيت"));
        Assert.Equal("ﺩﺍﺭ", Shape("دار")); // Dal and alef join nothing after them: all isolated.
    }

    [Fact]
    public void LamAlef_IsOneLigature_IsolatedOrFinal()
    {
        Assert.Equal("ﻻ", Shape("لا"));
        Assert.Equal("ﻻ ﻻ ﻻ", Shape("لا لا لا"));
        Assert.Equal("ﺑﻼ", Shape("بلا")); // Beh initial, lam alef final.
    }

    [Fact]
    public void Marks_AreSkippedForJoining_AndKept()
    {
        Assert.Equal("ﺑَﻴﺖ", Shape("بَيت"));
    }

    [Fact]
    public void AFormTheFontLacks_LeavesTheLetter()
    {
        Assert.Equal("سلام", ArabicText.Shape("سلام", c => c < 0xFB00));
    }

    [Fact]
    public void RightToLeftText_IsPutInVisualOrder_NumbersAndLatinKeptLeftToRight()
    {
        Assert.Equal("CBA", ArabicText.Reorder("CBA")); // No right-to-left letter: as it is.
        Assert.Equal("دحاو", ArabicText.Reorder("واحد"));
        Assert.Equal("123 مقر", ArabicText.Reorder("رقم 123"));
        Assert.Equal("Thor ةبتكم", ArabicText.Reorder("مكتبة Thor"));
        Assert.Equal("Price: ﻊﻔﺩ", ArabicText.Reorder("Price: ﺩﻔﻊ")); // Left-to-right paragraph, Arabic word reversed in place.
    }
}
