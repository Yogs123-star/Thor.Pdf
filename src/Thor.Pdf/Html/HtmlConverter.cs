// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Runtime.ExceptionServices;
using Thor.Pdf.Document;

namespace Thor.Pdf.Html;

/// <summary>Settings of an HTML to PDF conversion.</summary>
public sealed class HtmlConversionOptions
{
    /// <summary>
    /// The directory the style sheets a document links to or imports are read from, and the only one: a file outside
    /// it, or a URL with a scheme other than <c>file:</c>, is not read. Null: none is read by
    /// <see cref="HtmlConverter.Convert"/>, and <see cref="HtmlConverter.ConvertFile"/> reads from the file's directory.
    /// </summary>
    public string? BaseDirectory { get; init; }

    /// <summary>
    /// Directories of TrueType and OpenType fonts and font collections (<c>.ttf</c>, <c>.otf</c>, <c>.ttc</c>), searched with their subdirectories: a <c>font-family</c> or
    /// <c>local()</c> name not given by an <c>@font-face</c> rule is looked for there, and the standard fonts are
    /// replaced by fonts found there (Arial, Liberation Sans or DejaVu Sans for Helvetica, Times New Roman for Times,
    /// Courier New for Courier, and the like), which are embedded. A character no font of the <c>font-family</c> list
    /// shows is taken from another font there that shows it (an emoji from an emoji font) before it is drawn as a
    /// question mark. Null or empty: none, the standard fonts are drawn.
    /// <see cref="SystemFontDirectories"/> are those of the system. A family without a bold or italic face is drawn bold
    /// or slanted, as browsers do.
    /// </summary>
    public IReadOnlyList<string>? FontDirectories { get; init; }

    /// <summary>
    /// The standard the document is written to. <see cref="PdfConformance.PdfA2b"/> and <see cref="PdfConformance.PdfA3b"/>
    /// draw with embedded fonts only,
    /// which needs <see cref="FontDirectories"/> (or <c>@font-face</c> fonts) for the text, and leaves CMYK images out,
    /// showing their <c>alt</c> text.
    /// </summary>
    public PdfConformance Conformance { get; init; }

    /// <summary>
    /// The most decimals a non-whole number keeps in the pages, from 0 to 15; null, the default, keeps the shortest
    /// form that reads back the same. See <see cref="PdfDocument.DrawingDecimals"/>.
    /// </summary>
    public int? DrawingDecimals { get; init; }

    /// <summary>
    /// The Flate level of the streams the conversion compresses; <see cref="System.IO.Compression.CompressionLevel.Optimal"/>
    /// by default. See <see cref="PdfDocument.CompressionLevel"/>.
    /// </summary>
    public System.IO.Compression.CompressionLevel CompressionLevel { get; init; } = System.IO.Compression.CompressionLevel.Optimal;

    /// <summary>
    /// True to write a tagged PDF (ISO 32000-1, 14.8) for assistive technology: each line of text marked as content of
    /// a structure element for its block (a heading <c>H1</c> to <c>H6</c>, a list item <c>LI</c>, a table cell
    /// <c>TD</c> or <c>TH</c>, else a paragraph <c>P</c>) in reading order, under a <c>Document</c> element, with the
    /// document's language from <c>&lt;html lang&gt;</c>; backgrounds, borders and markers are marked as artifacts.
    /// </summary>
    public bool Tagged { get; init; }

    /// <summary>The font directories of the system that exist: Windows' fonts folder, or those of macOS or Linux, the user's included.</summary>
    public static IReadOnlyList<string> SystemFontDirectories
    {
        get
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string[] candidates = OperatingSystem.IsWindows()
                ? [Environment.GetFolderPath(Environment.SpecialFolder.Fonts), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts")]
                : OperatingSystem.IsMacOS()
                    ? ["/System/Library/Fonts", "/Library/Fonts", Path.Combine(home, "Library", "Fonts")]
                    : ["/usr/share/fonts", "/usr/local/share/fonts", Path.Combine(home, ".local", "share", "fonts"), Path.Combine(home, ".fonts")];
            return [.. candidates.Where(directory => directory.Length > 0 && Directory.Exists(directory))];
        }
    }
}

/// <summary>
/// Converts HTML and its CSS into a PDF document, as a browser prints it: the HTML is read as browsers read it, its
/// styles cascade, and its boxes are laid out in pages. The page size and margins come from <c>@page</c> (A4 with half
/// an inch of margin when it says nothing). The <c>title</c> becomes the document's title.
/// </summary>
/// <remarks>
/// Blocks, text, lists, tables and images (JPEG, PNG and SVG drawings) are laid out; links become link annotations and headings the
/// document outline. Text is drawn in the fonts of <c>@font-face</c> rules, else in those of the font directories of
/// <see cref="HtmlConversionOptions.FontDirectories"/>, else in the 14 standard fonts, a character none can show being
/// taken from another font of the font directories, else a question mark.
/// </remarks>
public static class HtmlConverter
{
    private const int LayoutStackSize = 64 << 20;

    /// <summary>Converts <paramref name="html"/> into a new PDF document, which the caller saves and disposes.</summary>
    /// <param name="html">The HTML. Any text is accepted, as browsers accept it.</param>
    /// <param name="options">The settings; null for the defaults.</param>
    /// <returns>The document, one page or more.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="html"/> is null.</exception>
    /// <exception cref="ArgumentException">The options' base directory is not a valid path.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The options' conformance is unknown.</exception>
    /// <exception cref="InvalidOperationException">
    /// The document would take more than 100 000 pages, or is PDF/A and has text that no embedded font can draw.
    /// </exception>
    public static PdfDocument Convert(string html, HtmlConversionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(html);
        return Render(html, options?.BaseDirectory, options);
    }

    /// <summary>
    /// Converts the HTML file at <paramref name="path"/> into a new PDF document. The file is read in the encoding of
    /// its byte order mark, else of its <c>meta charset</c>, else UTF-8.
    /// </summary>
    /// <param name="path">The file's path.</param>
    /// <param name="options">The settings; null for the defaults.</param>
    /// <returns>The document, one page or more.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="path"/>, or the options' base directory, is not a valid path.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">Reading the file is not allowed.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The options' conformance is unknown.</exception>
    /// <exception cref="InvalidOperationException">
    /// The document would take more than 100 000 pages, or is PDF/A and has text that no embedded font can draw.
    /// </exception>
    public static PdfDocument ConvertFile(string path, HtmlConversionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        var html = HtmlResources.DecodeHtml(File.ReadAllBytes(path));
        return Render(html, options?.BaseDirectory ?? Path.GetDirectoryName(Path.GetFullPath(path)), options);
    }

    private static PdfDocument Render(string html, string? baseDirectory, HtmlConversionOptions? options)
    {
        var conformance = options?.Conformance ?? PdfConformance.None;
        var pdfA = conformance != PdfConformance.None;
        var pdf = PdfDocument.Create(conformance);
        try
        {
            pdf.DrawingDecimals = options?.DrawingDecimals;
            pdf.CompressionLevel = options?.CompressionLevel ?? System.IO.Compression.CompressionLevel.Optimal;
            var document = HtmlDocument.Parse(html);
            var resources = new HtmlResources(baseDirectory);
            var styles = HtmlStyles.Compute(document, resources);
            var fonts = new HtmlFonts(styles.AtRules.FontFaces, resources, new HtmlFontIndex(options?.FontDirectories ?? []), embeddedOnly: pdfA);
            var layout = new HtmlLayout(document, styles, fonts, resources, rgbOnly: pdfA) { Tagged = options?.Tagged ?? false };
            // The layout recurses once a nesting level, up to HtmlDocument.MaxDepth levels: more than a default stack holds.
            ExceptionDispatchInfo? failure = null;
            var thread = new Thread(
                () =>
                {
                    try
                    {
                        layout.Render(pdf);
                    }
                    catch (Exception e)
                    {
                        failure = ExceptionDispatchInfo.Capture(e);
                    }
                },
                LayoutStackSize);
            thread.Start();
            thread.Join();
            if (pdfA && failure?.SourceException is ArgumentException { ParamName: "font" } refused)
            {
                // Only a standard font, the fallback of a chain with no embedded font, is refused by the document.
                throw new InvalidOperationException(
                    $"The document cannot be {conformance}: some of its text has no embedded font to be drawn in. Give fonts in HtmlConversionOptions.FontDirectories or @font-face rules. {refused.Message}",
                    refused);
            }

            failure?.Throw();
            return pdf;
        }
        catch
        {
            pdf.Dispose();
            throw;
        }
    }
}
