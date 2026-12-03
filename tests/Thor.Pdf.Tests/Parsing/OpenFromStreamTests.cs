// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Tests.TestSupport;

namespace Thor.Pdf.Tests.Parsing;

/// <summary>A document opened from a stream reads it from its position to its end, whatever length the stream reports.</summary>
public sealed class OpenFromStreamTests
{
    private const string Text = "From a stream";

    private static readonly byte[] Prefix = Encoding.ASCII.GetBytes("Bytes before the document.\n");

    private static readonly byte[] Pdf = TestDocuments.Create([TestDocuments.TextAt(72, 700, Text)]);

    /// <summary>The length each stream reports, from the start of the PDF: null for an unseekable stream.</summary>
    public static TheoryData<long?> ReportedLengths => [Pdf.Length, null, 0, Pdf.Length - 100, Pdf.Length + 100, long.MaxValue / 2];

    [Theory]
    [MemberData(nameof(ReportedLengths))]
    public void ReadToEnd_GivesEveryByteFromThePositionToTheEnd(long? reportedLength)
    {
        using var stream = PositionedStream(reportedLength);
        Assert.Equal(Pdf, PdfDocument.ReadToEnd(stream));
        Assert.Equal(-1, stream.ReadByte());
    }

    [Theory]
    [MemberData(nameof(ReportedLengths))]
    public async Task ReadToEndAsync_GivesEveryByteFromThePositionToTheEnd(long? reportedLength)
    {
        await using var stream = PositionedStream(reportedLength);
        Assert.Equal(Pdf, await PdfDocument.ReadToEndAsync(stream, CancellationToken.None));
        Assert.Equal(-1, stream.ReadByte());
    }

    [Fact]
    public async Task AStreamPositionedPastItsEnd_GivesNoBytes()
    {
        await using var stream = new ReportingStream(Pdf, Pdf.Length) { Position = Pdf.Length + 10 };
        Assert.Empty(PdfDocument.ReadToEnd(stream));
        Assert.Empty(await PdfDocument.ReadToEndAsync(stream, CancellationToken.None));
    }

    [Fact]
    public async Task Open_AndOpenAsync_ReadTheDocumentOfAStream()
    {
        using (var stream = PositionedStream(Pdf.Length))
        using (var document = PdfDocument.Open(stream))
        {
            Assert.Equal(Text, document.Pages[0].ExtractText());
        }

        await using var unseekable = PositionedStream(null);
        using var fromAsync = await PdfDocument.OpenAsync(unseekable);
        Assert.Equal(Text, fromAsync.Pages[0].ExtractText());
    }

    [Fact]
    public async Task OpenAsync_WithACancelledToken_Throws()
    {
        await using var stream = PositionedStream(Pdf.Length);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PdfDocument.OpenAsync(stream, cancellationToken: new CancellationToken(canceled: true)));
    }

    /// <summary>A seekable stream is read straight into an array of its length: 1,055,352 bytes for this file. The copy through a MemoryStream allocated twice the file (2,108,728 bytes), three times when read in chunks.</summary>
    [OptimizedBuildFact]
    public void OpeningFromASeekableStream_CopiesTheFileOnce()
    {
        var builder = new TestPdfBuilder();
        builder.AddStream(new byte[1 << 20]);
        var font = string.Create(CultureInfo.InvariantCulture, $"<< /F1 {builder.Add(TestDocuments.MonoFont())} 0 R >>");
        var pdf = TestDocuments.CreatePages(builder, font, [TestDocuments.TextAt(72, 700, Text)]);
        OpenFromMemory(pdf);

        var before = GC.GetAllocatedBytesForCurrentThread();
        OpenFromMemory(pdf);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(bytes < pdf.Length * 1.1, string.Create(CultureInfo.InvariantCulture, $"{bytes} bytes allocated to open a file of {pdf.Length} bytes."));
    }

    private static void OpenFromMemory(byte[] pdf)
    {
        using var stream = new MemoryStream(pdf, writable: false);
        using var document = PdfDocument.Open(stream);
    }

    private static ReportingStream PositionedStream(long? reportedLength)
    {
        var stream = new ReportingStream([.. Prefix, .. Pdf], reportedLength + Prefix.Length);
        stream.ReadExactly(new byte[Prefix.Length]);
        return stream;
    }

    /// <summary>
    /// A read-only stream that reports the length it is given, right or wrong, and cannot seek without one. It gives at
    /// most 7 bytes per read, as a network stream gives what has arrived.
    /// </summary>
    private sealed class ReportingStream(byte[] data, long? length) : Stream
    {
        private const int MaxBytesPerRead = 7;

        private readonly MemoryStream _inner = new(data, writable: false);

        public override bool CanRead => true;

        public override bool CanSeek => length is not null;

        public override bool CanWrite => false;

        public override long Length => length ?? throw new NotSupportedException();

        public override long Position
        {
            get => CanSeek ? _inner.Position : throw new NotSupportedException();
            set => Seek(value, SeekOrigin.Begin);
        }

        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, Math.Min(count, MaxBytesPerRead));

        public override long Seek(long offset, SeekOrigin origin) => CanSeek ? _inner.Seek(offset, origin) : throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
