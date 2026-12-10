// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Document;

namespace Thor.Pdf.Tests.Text;

/// <summary>
/// Chromium draws right-to-left text in visual order (edge-arabic.pdf, built by scripts/build_fixtures.py): extraction
/// gives it back in logical order, numbers and Latin words still left to right.
/// </summary>
public sealed class RightToLeftTextTests
{
    private static string[] Lines()
    {
        using var document = PdfDocument.Open(Path.Combine(AppContext.BaseDirectory, "Fixtures", "edge-arabic.pdf"));
        return document.Pages[0].ExtractText().Split('\n');
    }

    [Fact]
    public void ArabicLine_ComesOutInLogicalOrder() => Assert.Equal("مرحبا بالعالم", Lines()[0]);

    [Fact]
    public void NumbersAndLatinWords_InARightToLeftLine_StayLeftToRight() => Assert.Equal("الفاتورة رقم 2026 بصيغة PDF", Lines()[1]);

    [Fact]
    public void ArabicWord_InALeftToRightLine_TakesItsNumberAlong() => Assert.Equal("Total: مرحبا 15 EUR", Lines()[2]);

    [Fact]
    public void Search_FindsArabicTypedInLogicalOrder()
    {
        using var document = PdfDocument.Open(Path.Combine(AppContext.BaseDirectory, "Fixtures", "edge-arabic.pdf"));
        Assert.NotEmpty(document.Pages[0].Search("بالعالم"));
    }
}
