// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Objects;
using Thor.Pdf.Parsing;
using Thor.Pdf.Writing;

namespace Thor.Pdf.Tests.Writing;

public sealed class PdfObjectWriterTests
{
    private static string Write(PdfObject value) => Encoding.Latin1.GetString(PdfObjectWriter.ToBytes(value));

    private static PdfObject Parse(string text) => new PdfObjectParser(new PdfLexer(Encoding.Latin1.GetBytes(text))).ReadObject();

    private static PdfObject RoundTrip(PdfObject value) => new PdfObjectParser(new PdfLexer(PdfObjectWriter.ToBytes(value))).ReadObject();

    [Theory]
    [InlineData(0.0, true, "0")]
    [InlineData(-17.0, true, "-17")]
    [InlineData(123456789012.0, true, "123456789012")]
    [InlineData(0.1, false, "0.1")]
    [InlineData(-2.5, false, "-2.5")]
    [InlineData(3.0, false, "3.0")]
    [InlineData(0.0000001, false, "0.0000001")]
    [InlineData(1e20, false, "100000000000000000000.0")]
    [InlineData(1e20, true, "100000000000000000000.0")]
    [InlineData(-0.0, true, "-0")]
    [InlineData(-0.0, false, "-0.0")]
    [InlineData(1e16, true, "10000000000000000.0")]
    public void Numbers_AreWrittenWithoutExponents(double value, bool isInteger, string expected) =>
        Assert.Equal(expected, Write(new PdfNumber(value, isInteger)));

    [Theory]
    [InlineData(3.0)]
    [InlineData(1e20)]
    [InlineData(1e-7)]
    public void Reals_ReadBackAsReals(double value) =>
        Assert.False(Assert.IsType<PdfNumber>(RoundTrip(new PdfNumber(value, false))).IsInteger);

    [Fact]
    public void AStrayKeyword_IsWrittenAsNull() => Assert.Equal("[1 null]", Write(new PdfArray([PdfNumber.Integer(1), new PdfKeyword("]")])));

    [Fact]
    public void ANumberThatIsNotFinite_IsWrittenAsZero() => Assert.Equal("0", Write(new PdfNumber(double.NaN, false)));

    [Theory]
    [InlineData(0.3)]
    [InlineData(33.3)]
    [InlineData(-9.7)]
    [InlineData(1.0 / 3)]
    [InlineData(612.000001)]
    public void Reals_ReadBackToTheSameDouble(double value) =>
        Assert.Equal(value, Assert.IsType<PdfNumber>(RoundTrip(new PdfNumber(value, false))).Value);

    [Theory]
    [InlineData("Type", "/Type")]
    [InlineData("", "/")]
    [InlineData("A B", "/A#20B")]
    [InlineData("a#b", "/a#23b")]
    [InlineData("x(y)/z%", "/x#28y#29#2Fz#25")]
    [InlineData("é", "/#E9")]
    public void Names_EscapeDelimitersWhitespaceAndNonAscii(string value, string expected)
    {
        Assert.Equal(expected, Write(new PdfName(value)));
        Assert.Equal(value, Assert.IsType<PdfName>(Parse(expected + " ")).Value);
    }

    [Fact]
    public void ACharacterOutsideLatin1_IsOneQuestionMarkInAName() =>
        Assert.Equal("/A?B?", Write(new PdfName("A😀BĀ")));

    [Fact]
    public void LiteralStrings_EscapeParenthesesBackslashesAndLineEnds()
    {
        byte[] bytes = [.. "a(b)c\\d\re\nf"u8, 0, 0xFF];
        var written = Write(new PdfString(bytes, isHex: false));
        Assert.Equal("(a\\(b\\)c\\\\d\\re\\nf\0ÿ)", written);
        Assert.Equal(bytes, Assert.IsType<PdfString>(RoundTrip(new PdfString(bytes, false))).Bytes);
    }

    [Fact]
    public void HexStrings_StayHexadecimal()
    {
        var written = Write(new PdfString([0x00, 0xAB, 0x7F], isHex: true));
        Assert.Equal("<00AB7F>", written);
        var read = Assert.IsType<PdfString>(Parse(written));
        Assert.True(read.IsHex);
        Assert.Equal(new byte[] { 0x00, 0xAB, 0x7F }, read.Bytes);
    }

    [Fact]
    public void ArraysAndDictionaries_ReadBackAsWritten()
    {
        const string source = "<< /A [1 2.5 (x) <0A> /N true false null [ ] << >>] /B << /C 7 0 R >> >>";
        var written = Write(Parse(source));
        Assert.Equal("<</A [1 2.5 (x) <0A> /N true false null [] <<>>] /B <</C 7 0 R>>>>", written);
        Assert.Equal(written, Write(Parse(written)));
    }

    [Fact]
    public void References_AreMappedByTheCaller()
    {
        var value = Parse("[3 0 R 4 1 R]");
        var bytes = PdfObjectWriter.ToBytes(value, id => id.Number == 3 ? new PdfReference(new ObjectId(1, 0)) : PdfNull.Instance);
        Assert.Equal("[1 0 R null]", Encoding.Latin1.GetString(bytes));
    }

    [Fact]
    public void Streams_GetTheirExactLengthAndKeepTheirBytes()
    {
        byte[] data = [.. "BT endstream ET"u8, 0x0D];
        var dictionary = Assert.IsType<PdfDictionary>(Parse("<< /Length 99 0 R /Filter /FlateDecode >>"));
        var written = PdfObjectWriter.ToBytes(new PdfStream(dictionary, data));
        Assert.Equal(
            "<</Length 16 /Filter /FlateDecode>>\nstream\nBT endstream ET\r\nendstream",
            Encoding.Latin1.GetString(written));
        var read = Assert.IsType<PdfStream>(new PdfObjectParser(new PdfLexer(written)).ReadObject());
        Assert.Equal(data, read.RawData.ToArray());
    }
}
