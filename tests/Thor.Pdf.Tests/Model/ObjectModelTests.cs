// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Model;

namespace Thor.Pdf.Tests.Model;

public sealed class ObjectModelTests
{
    [Fact]
    public void Names_CompareByValueAndRefuseCharactersAboveLatin1()
    {
        Assert.Equal(new PdfName("Type"), new PdfName("Type"));
        Assert.NotEqual(new PdfName("Type"), new PdfName("type"));
        Assert.Equal("é", new PdfName("é").Value);
        Assert.Throws<ArgumentException>(() => new PdfName("€"));
    }

    [Fact]
    public void TextStrings_UseAsciiWhenTheyCanAndUtf16Otherwise()
    {
        var ascii = new PdfString("Hello (1)\n");
        Assert.Equal("Hello (1)\n"u8.ToArray(), ascii.Bytes.ToArray());
        Assert.Equal("Hello (1)\n", ascii.Text);

        var accented = new PdfString("Été 20 €");
        Assert.Equal(new byte[] { 0xFE, 0xFF, 0x00, 0xC9 }, accented.Bytes[..4].ToArray());
        Assert.Equal("Été 20 €", accented.Text);
        Assert.False(accented.IsHex);
    }

    [Fact]
    public void ByteStrings_KeepTheirBytesAndForm()
    {
        byte[] bytes = [0, 1, 0xFF];
        var value = new PdfString(bytes, isHex: true);
        bytes[0] = 9;
        Assert.Equal(new byte[] { 0, 1, 0xFF }, value.Bytes.ToArray());
        Assert.True(value.IsHex);
    }

    [Fact]
    public void Numbers_TellIntegersFromRealsAndRefuseNonFiniteValues()
    {
        Assert.True(new PdfNumber(12).IsInteger);
        Assert.False(new PdfNumber(12.0).IsInteger);
        Assert.Equal(0.5, new PdfNumber(0.5).Value);
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfNumber(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfNumber(double.PositiveInfinity));
    }

    [Fact]
    public void Dictionaries_SetGetAndRemoveEntriesByName()
    {
        var dictionary = new PdfDictionary { ["Type"] = new PdfName("Catalog"), ["Count"] = new PdfNumber(3) };
        Assert.Equal(new PdfName("Catalog"), dictionary["Type"]);
        Assert.Null(dictionary["Missing"]);
        Assert.Equal(2, dictionary.Count);
        dictionary["Count"] = null;
        Assert.False(dictionary.ContainsKey("Count"));
        Assert.True(dictionary.Remove("Type"));
        Assert.Empty(dictionary);
        Assert.Throws<ArgumentException>(() => dictionary["€"] = PdfNull.Instance);
    }

    [Fact]
    public void Dictionaries_KeepTheOrderOfTheirEntries()
    {
        var dictionary = new PdfDictionary { ["B"] = PdfBoolean.True, ["A"] = PdfBoolean.False };
        Assert.Equal(["B", "A"], dictionary.Keys);
    }

    [Fact]
    public void Arrays_AreLists()
    {
        var array = new PdfArray { new PdfNumber(1), new PdfNumber(2) };
        array.Insert(0, PdfNull.Instance);
        array.RemoveAt(2);
        Assert.Equal([PdfNull.Instance, new PdfNumber(1)], array);
        Assert.Equal(new PdfNumber(1), array[1]);
    }

    [Fact]
    public void Streams_SetDataCompressedAndReadItBack()
    {
        var stream = new PdfStream();
        stream.SetData("BT ET"u8);
        Assert.Equal(new PdfName("FlateDecode"), stream.Dictionary["Filter"]);
        Assert.Equal("BT ET"u8.ToArray(), stream.GetData());

        stream.SetData("plain"u8, compress: false);
        Assert.False(stream.Dictionary.ContainsKey("Filter"));
        Assert.Equal("plain"u8.ToArray(), stream.RawData.ToArray());
    }

    [Fact]
    public void References_CompareByNumberAndGeneration()
    {
        Assert.Equal(new PdfReference(4, 0), new PdfReference(4, 0));
        Assert.NotEqual(new PdfReference(4, 0), new PdfReference(4, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfReference(0, 0));
    }
}
