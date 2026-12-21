<p align="center">
  <img src="https://raw.githubusercontent.com/Yogs123-star/Thor.Pdf/main/icon.png" alt="Thor.Pdf logo" width="160">
</p>

<p align="center"><em>HTML to PDF, extraction and editing for .NET. No browser, no dependency beyond .NET.</em></p>

# Thor.Pdf

[![NuGet](https://img.shields.io/nuget/vpre/Thor.Pdf?label=NuGet)](https://www.nuget.org/packages/Thor.Pdf) [![CI](https://github.com/Yogs123-star/Thor.Pdf/actions/workflows/ci.yml/badge.svg)](https://github.com/Yogs123-star/Thor.Pdf/actions/workflows/ci.yml)

Thor.Pdf is an MIT-licensed PDF library for .NET 10. It turns HTML and CSS into PDF with its own layout engine: no
browser, no Chromium, no external process, and it runs under Native AOT. It also reads PDF files, extracts text in
reading order with the position of every character and searches it, and creates and edits documents: pages,
drawing, text, images and tables, form filling and creation, digital signatures, true redaction, PDF/A-2b and 2u, and
PDF/A-3b and 3u with embedded files (Factur-X invoices). It has no dependency beyond .NET.

It is written from the PDF specification (ISO 32000-1). It contains no code from iText or PDFsharp. See
[docs/PROVENANCE.md](docs/PROVENANCE.md).

> **Status: preview.** The API can still change between versions. Read the known limits below before relying on a
> feature.
>
> **Feedback wanted.** Try it on your own files and tell us what breaks: a PDF whose text comes out wrong, HTML that
> renders differently than expected, or a Native AOT build that fails. [Open an issue](https://github.com/Yogs123-star/Thor.Pdf/issues/new/choose)
> with the file attached. Ready-to-run programs are in [samples/](samples).

## Performance

Measured on 10 December 2026 with BenchmarkDotNet 0.15.2 (3 warmup and 15 measured iterations), on an Intel Core
i9-10920X with 32 GB of memory, Windows 11 and .NET 10.0.13. The versions compared are iText 9.8.1 with pdfHTML 6.3.4,
qpdf 12.4.2, and Chromium 153 (the Playwright build, driven by PuppeteerSharp 26). Times are means; lower is better.

**Text extraction, against iText 9** (same bytes in memory; iText with `PdfTextExtractor`)

| Document | Thor.Pdf, all pages | iText 9, all pages | Thor.Pdf, first page | iText 9, first page | Memory, all pages (Thor.Pdf / iText) |
|---|---|---|---|---|---|
| 200 pages, Helvetica | 64.2 ms | 90.8 ms | 0.45 ms | 2.02 ms | 55 / 243 MB |
| 200 pages, CID font | 92.9 ms | 380.9 ms | 0.61 ms | 4.06 ms | 60 / 723 MB |
| 2,000 small pages | 35.4 ms | 135.4 ms | 0.38 ms | 10.46 ms | 25 / 325 MB |
| A LaTeX document | 0.46 ms | 1.27 ms | 0.34 ms | 0.87 ms | 0.32 / 2.5 MB |
| An invoice printed by Edge | 0.39 ms | 4.19 ms | 0.38 ms | 4.18 ms | 0.23 / 8 MB |

**Search and writing, against iText 9**

| Operation | Thor.Pdf | iText 9 |
|---|---|---|
| Open 200 pages and find every "lorem ipsum" with its position (8,000 hits) | 80.1 ms, 64 MB | 2,648 ms, 4.3 GB |
| Draw 20 pages (rectangles, lines of text, a paragraph) and save | 4.5 ms | 12.0 ms |

**File operations, against iText 9 and qpdf** (file to file; qpdf is a process started each time, which alone takes 30.9 ms)

| Operation | Thor.Pdf | iText 9 | qpdf |
|---|---|---|---|
| Save 200 pages again | 2.2 ms | 3.7 ms | 50.3 ms |
| Save 200 pages in object streams | 2.4 ms | 4.1 ms | 50.7 ms |
| Repair 2,000 pages with wrong stream lengths | 23.0 ms | 39.7 ms | 229.2 ms |
| Repair 2,000 pages with no cross-reference data and no trailer | 20.9 ms | fails | fails |
| Open an AES-256 file with its owner password and save it in clear | 5.3 ms | 14.6 ms | 80.2 ms |
| Encrypt 200 pages with AES-256 | 5.1 ms (revision 6) | 4.3 ms (revision 5) | 78.7 ms (revision 6) |

**HTML to PDF, against iText pdfHTML and Chromium** (HTML in memory to PDF in memory; the browser and its tab are
started once, outside the measure; all three give the same page count)

| Page | Pages | Thor.Pdf | iText pdfHTML | Chromium |
|---|---|---|---|---|
| Invoice | 1 | 1.1 ms | 41.6 ms | 160.7 ms |
| Report, 40 sections with lists and tables | 11 | 15.8 ms | 249.8 ms | 250.5 ms |
| Table of 2,000 rows, header repeated | 45 | 149 ms | 1,885 ms | 830 ms |
| 200 SVG charts | 25 | 38.8 ms | 267.6 ms | 227.0 ms |
| 100 PNG images | 8 | 1.7 ms | 51.9 ms | 90.6 ms |

Encrypting costs Thor.Pdf about 0.8 ms more than iText because it writes revision 6, whose password hashing (ISO 32000-2,
algorithm 2.B) is slow on purpose; iText 9 writes revision 5, deprecated by PDF 2.0 for its single SHA-256. These
numbers measure speed only, not rendering fidelity: Chromium applies all of CSS, Thor.Pdf and pdfHTML a subset.
The library's own benchmarks are in [benchmarks/Thor.Pdf.Benchmarks](benchmarks/Thor.Pdf.Benchmarks). The comparison
project is kept outside the repository, because iText is licensed under the AGPL. Which jobs these tools do and
Thor.Pdf does not, job by job, is in [docs/COMPATIBILITY.md](docs/COMPATIBILITY.md).

## Installation

```
dotnet add package Thor.Pdf --prerelease
```

Thor.Pdf targets `net10.0`.

## Quick start: HTML to PDF

```csharp
using Thor.Pdf.Html;

const string html = """
    <style>
      @page { size: A4; margin: 2cm }
      body { font-family: sans-serif; font-size: 11pt }
      h1 { color: #1a4d8f; border-bottom: 1px solid #ccc }
      table { border-collapse: collapse; width: 100% }
      td, th { border: 1px solid #999; padding: 4pt 8pt }
    </style>
    <h1>Invoice 2026-0042</h1>
    <table>
      <tr><th>Item</th><th>Qty</th><th>Price</th></tr>
      <tr><td>Annual licence</td><td>3</td><td>1,250.00 €</td></tr>
    </table>
    """;

using var document = HtmlConverter.Convert(html);
document.Save("invoice.pdf");
```

`HtmlConverter.ConvertFile("page.html")` reads a file and the style sheets and images next to it. What the converter
handles:

- **HTML**: a parser that accepts any text as browsers do, with HTML 4 named entities and UTF-8, UTF-16 and
  windows-1252 input.
- **CSS**: `<style>`, `<link rel="stylesheet">`, `@import` and `style` attributes; type, class, id, `:root`,
  descendant and child selectors; custom properties and `var()`, with fallbacks; the box model (margins, padding,
  borders, backgrounds), fonts, colours, `text-align`, `line-height`, `letter-spacing`, `text-decoration`,
  `white-space` (a word too wide for its line breaks at its no-break spaces, then between characters), page breaks;
  `@page` size and margins.
- **Vertical writing**: `writing-mode` (`vertical-rl`, `vertical-lr`, `sideways-rl`, `sideways-lr`, and the SVG 1.1
  `tb-rl`) and `text-orientation`: a vertical box is laid out on its own and drawn turned, its lines from right to left
  (or left to right), as high as it is given or as its longest line, as wide as its lines. CJK, kana, Hangul and
  full-width characters stand upright, drawn with the font's vertical form (an `Identity-V` font sharing the
  horizontal one's glyphs, with `vhea`/`vmtx` advances as `/W2`), the rest turned on its side.
- **Tables**: `colspan`, `rowspan`, `border-collapse`, `border-spacing`, `vertical-align`, and the old presentation
  attributes (`bgcolor`, `cellpadding`, `align`…); a row is not cut between two pages when it fits on one, in tables
  nested in cells too, the header (`thead`) and footer (`tfoot`) rows repeat on each page, an auto-width table too wide
  for its content shrinks to the page, and a heading just before a table stays with its first rows.
- **Layout**: flexbox in rows (`flex-grow`, `flex-shrink`, `flex-basis`, `flex-wrap`, `justify-content`,
  `align-items`, `gap`), CSS grid columns (`grid-template-columns` with lengths, percentages, `fr`, `auto`, `repeat()`
  and `minmax()`, `grid-column: span n`, gaps), `float` and `clear`, and `position: absolute` in the nearest positioned
  ancestor or on the page; flex lines and grid rows are kept whole across pages, as table rows are.
- **Lists, images, links, bookmarks**: numbered and bulleted lists; JPEG, PNG, WebP, TIFF, BMP and GIF images, from files or base64
  `data:` URLs; internal and external links; a bookmark outline built from the headings.
- **SVG**: drawings written in the page or read as images (`.svg` files, `data:` URLs), drawn as vector paths: shapes
  and paths, groups, `use` and `symbol`, transforms, `viewBox`, fill and stroke (colour, opacity, width, dashes, caps,
  joins, fill rule), as attributes or in a `style` attribute; linear and radial gradients as native PDF shadings, for
  fills and strokes, with `spreadMethod` and `stop-opacity`; `text`, `tspan` and `textPath` (`x`, `y`, `dx`, `dy` and
  `rotate` lists placing each character, `textLength` and `lengthAdjust`, `text-anchor`, `letter-spacing`, font family,
  size, weight and style, a missing bold or italic imitated) in the same fonts as the page's text; `clipPath` and `mask` (with its
  region) as clips and soft masks; vertical text (`writing-mode`, `text-orientation`); shadows (`feDropShadow`, or a
  blurred `SourceAlpha` merged under the drawing) and blurs, approached by a few faint copies; filters drawn exactly
  when their primitives chain into what PDF can paint: `feColorMatrix` (all four types), `feComponentTransfer`, an
  `feFlood` composited `in` or `atop` the drawing (a recolouring), `feOffset`, and `feBlend` with the
  `BackgroundImage` as a PDF blend mode, in linearRGB or sRGB as `color-interpolation-filters` says.
- **Fonts**: `@font-face` with TrueType, OpenType, WOFF and WOFF2 fonts, embedded as subsets; `FontDirectories` (for
  example `HtmlConversionOptions.SystemFontDirectories`) to draw with the fonts installed on the machine, collections
  (`.ttc`) included, instead of the 14 standard PDF fonts; bold and italic imitated when a family lacks them.
- **PDF/A-2 and PDF/A-3, levels B and U**: `Conformance = PdfConformance.PdfA2b` (or `PdfA2u`, `PdfA3b`, `PdfA3u`) writes an archival file, with every
  font embedded.
- **Safe by default**: only files under `BaseDirectory` are read, never the network.

The limits of the converter are listed under [Known limits of writing](#known-limits-of-writing).

## Quick start: read and search

```csharp
using Thor.Pdf.Document;
using Thor.Pdf.Search;

using var document = PdfDocument.Open("invoice.pdf");

foreach (var hit in document.Search("total due", new PdfSearchOptions { IgnoreDiacritics = true }))
{
    Console.WriteLine($"Page {hit.PageNumber}: {hit.Context}");
    foreach (var area in hit.Rectangles)
    {
        // PDF user space: points, origin at the bottom-left of the page.
        Console.WriteLine($"  highlight {area.Left:F1},{area.Bottom:F1} to {area.Right:F1},{area.Top:F1}");
    }
}

string text = document.Pages[0].ExtractText();
```

To draw highlights over a rendered page, convert each rectangle with `PdfPage.ToDisplayRectangle`. It returns
coordinates from the top-left of the visible page, with the page rotation applied.

## Quick start: create a document

```csharp
using Thor.Pdf.Document;
using Thor.Pdf.Drawing;

using var document = PdfDocument.Create();
int page = document.AddBlankPage(595, 842); // A4, in points

using (var canvas = document.DrawOnPage(page))
{
    canvas.DrawText("Hello", PdfStandardFont.HelveticaBold, 24, 72, 760);
    canvas.DrawParagraph("A paragraph broken into lines to fit the width given.",
        PdfStandardFont.TimesRoman, 12, x: 72, top: 730, width: 451);
    canvas.SetFillColor(PdfColor.Rgb(0.2, 0.4, 0.8)).Rectangle(72, 600, 200, 80).Fill();
    canvas.DrawImage(PdfImage.FromFile("logo.png"), 300, 600, 120, 80);
}

document.Save("hello.pdf");
```

`PdfEmbeddedFont.FromFile` loads a TrueType or OpenType font, embedded as a subset, for text the 14 standard fonts
cannot show. `DrawTable` lays out simple tables. A `PdfTextRun` of `DrawParagraph` can set its `LetterSpacing`.

Gradients and soft masks paint over the current clip, so clip to a shape first:

```csharp
canvas.SaveState().Rectangle(72, 500, 200, 80).Clip()
    .PaintLinearGradient(72, 0, 272, 0, [new(0, PdfColor.Rgb(1, 0, 0)), new(1, PdfColor.Rgb(0, 0, 1))])
    .RestoreState();

// A fade: what is drawn after the mask shows where the mask is white.
canvas.SaveState()
    .SetSoftMask(72, 400, 272, 480, mask => mask.PaintLinearGradient(72, 0, 272, 0,
        [new(0, PdfColor.Gray(1)), new(1, PdfColor.Gray(0))]))
    .SetFillColor(PdfColor.Rgb(0.2, 0.4, 0.8)).Rectangle(72, 400, 200, 80).Fill()
    .RestoreState();
```

`PaintRadialGradient` paints between two circles.

## What else it writes

| Feature | Entry point |
| --- | --- |
| Edit pages of an existing file | `AddPage`, `InsertPage`, `RemovePage`, `MovePage`, `SetPageRotation`, `DrawOnPage` |
| Merge files | `AddPage(other.Pages[i])`: the page comes with its form fields, joined to this document's form (a name already taken gets `_2`, `_3`…), and the bookmarks of its file that point to the pages added follow it |
| Save | `Save(path or stream, PdfSaveOptions)`: whole file, linearized for fast web view (`Linearize = true`), or an incremental update (`Incremental = true`); object streams (`ObjectStreams = PdfObjectStreams.Always`, and by default when the opened file had some) |
| Encryption | `PdfSaveOptions.Encryption = new PdfEncryption(userPassword, ownerPassword, permissions)`: AES-256, revision 6. `RemoveEncryption = true` writes an encrypted document in clear. Both need the owner password of a document opened encrypted; a document saved without them keeps its own encryption |
| Metadata | `document.Info`, `GetXmpMetadata`, `SetXmpMetadata` |
| Fill forms | `document.Form.Find("name")?.SetValue("...")`, `SetChecked`, `Form.Flatten()` |
| Create form fields | `Form.AddTextField`, `AddCheckBox`, `AddRadioGroup`, `AddComboBox`, `AddListBox`, `AddSignatureField`; `AddPushButton(pageIndex, name, rectangle, caption, uri)` and `AddResetButton` |
| Sign | `document.Sign(stream, certificate, PdfSignatureOptions)`: detached CMS, SHA-256, RSA (PKCS #1 v1.5 or `RsaPss`) or ECDSA; visible with `Rectangle` (and `Text`, `Font`); encrypted documents too. `Chain` adds the intermediate certificates, `TimestampServer` an RFC 3161 time stamp, `Certification` makes it a certification (DocMDP) signature; `AddValidationData(certificates, crls, ocspResponses)` fills the security store (LTV) |
| Check signatures | `document.Signatures`: status (RSA, RSA-PSS, ECDSA, DSA), certificate, whether each covers the whole file, time stamp, certification level |
| Redact | `document.Redact(pageIndex, areas)`: the content under the areas is removed from the file, not just covered |
| PDF/A-2b, 2u, 3b and 3u | `PdfDocument.Create(PdfConformance.PdfA2b)`, `PdfA2u`, `PdfA3b` or `PdfA3u`: XMP identification, sRGB output intent, embedded fonts enforced; `Create(conformance, iccProfile, condition)` for a CMYK (print) or gray intent. An opened file reports the level it declares in `Conformance`, and what is drawn into it is checked |
| Tables over pages | `document.DrawTable(pageIndex, rows, columnWidths, font, size, x, top, bottom, headerRows)`: new pages as needed, header repeated |
| Bookmarks | `document.Outline` reads them (named destinations followed); `AddOutlineItem(title, pageIndex, parent)` adds one |
| Links and annotations | `page.Links` reads the links; `AddLink(pageIndex, area, uri)` or `AddLink(pageIndex, area, targetPageIndex)` adds one; `AddHighlight(pageIndex, hit.Quads, color, note)` highlights what a search found, and `AddUnderline`, `AddStrikeOut`, `AddSquiggly` mark it the same way; `AddNote(pageIndex, position, text)` adds a sticky note, `AddInk(pageIndex, strokes, color, width)` a freehand drawing |
| Images | `page.GetImages()`: size, colour space, filter and placement of each image drawn; `ToFile()` gives JPEG as stored, or a PNG |
| Attachments | `document.AddAttachment(name, data, mimeType, description, relationship)` embeds a file and associates it with the document; `document.Attachments` lists them. With `PdfA3b`, this is a Factur-X or ZUGFeRD invoice |
| Output size | `DrawingDecimals` (decimals kept in drawn numbers), `CompressionLevel` (Flate level, `Optimal` by default), and `PdfSaveOptions.CompressStreams` to compress the streams an opened file stores uncompressed |

Redaction areas use the same coordinates as `PdfSearchHit.Rectangles`, so a search can feed a redaction directly.

## Native AOT

The library is marked `IsAotCompatible`: the trim, AOT and single-file analyzers run on every build and their
warnings fail it. Font data and CMaps are compiled into the assembly by a source generator, so nothing is parsed by
reflection at runtime. `tests/Thor.Pdf.AotSmoke` is a small program that CI publishes trimmed and runs: it writes,
draws, reads and converts HTML.

## Reading pages in parallel

A `PdfDocument` is thread-safe. To extract pages on every core, take an array of the pages first:

```csharp
PdfPage[] pages = document.Pages.ToArray();
var texts = new string[pages.Length];
Parallel.For(0, pages.Length, i => texts[i] = pages[i].ExtractText());
```

Pages are found on demand, so `Pages` itself is a lazy list. Given to `Parallel.ForEach`, its pages are taken one at
a time from a shared enumerator, which was up to 30 % slower on a document of 2,000 small pages. `ToArray` finds
every page, even when the page tree declares a wrong count: size anything by the array, not by an earlier
`Pages.Count`.

## What the search handles

| Situation | Behavior |
| --- | --- |
| Case | Ignored by default; `CaseSensitive = true` to match it |
| Accents | `IgnoreDiacritics = true` makes "ecole" match "école" |
| Ligatures such as "ﬁ" | Always matched by their letters |
| Typographic apostrophes and dashes | Always matched by their plain forms |
| Phrases across a line break | Matched by default; `MatchAcrossLines = false` to prevent it |
| Words hyphenated at the end of a line | Matched by default, with one rectangle per line |
| Whole words | `WholeWord = true` |
| Regular expressions | `UseRegex = true`, with a timeout (`RegexTimeout`, 2 seconds by default) |
| Rotated text | Matched; `Quads` follow the text direction |
| Fake bold, text drawn twice | Read once |
| Large documents | Searched page by page as the results are enumerated; `SearchAsync` reads pages on the thread pool and can be cancelled |

## What the reader supports

- Classic cross-reference tables, cross-reference streams, object streams and incremental updates.
- Damaged files: the cross-reference data is rebuilt by scanning the file (`PdfDocument.WasRepaired`).
- Filters: Flate (with PNG and TIFF predictors), LZW, ASCIIHex, ASCII85, RunLength.
- Fonts: Type 1, TrueType, Type 3 and Type 0 (CID) fonts; Standard, WinAnsi and MacRoman encodings; `/Differences`;
  ToUnicode CMaps; embedded CMaps and their `usecmap`; the 59 predefined CJK CMaps of ISO 32000-1 (Japanese, Chinese,
  Korean: Shift-JIS, EUC, GBK, Big5, UHC, UCS-2, UTF-16…), with the text of their CIDs when a font has no ToUnicode
  (Adobe's data, compressed in the assembly, read once per process on first use: about 20 to 80 ms and 1 to 2.5 MB
  per character collection); built-in encodings of embedded Type 1 fonts; metrics of the 14 standard fonts;
  the glyph names of ZapfDingbats (ticked check boxes read as ✔); for Type 0 TrueType fonts without ToUnicode, the
  Unicode cmap of the embedded font.
- Content: text state operators, form XObjects, inline images, `/ActualText`.
- Columns: lines a gutter splits are read column by column when the file draws each column as a flow of its own (as
  TeX and word processors do) and each side holds at least three lines of text. Tables, drawn row by row, and labels
  facing short values keep being read line by line across the page.
- Annotations and form fields: the normal appearance (`/AP /N`) of each visible annotation is read with the page text,
  placed in its rectangle, so extraction and search see filled fields, FreeText notes and stamps. Annotations flagged
  Hidden or NoView are skipped. Appearances count against the limits of their page. A field filled over printed
  text, such as a comb field over dot leaders, is read as a line of its own after that text.
- Limits against hostile files, set in `PdfOpenOptions`: decoded size per stream and per page, operators and glyphs
  per page, form XObject depth. Nesting, reference chains and the q/Q stack are bounded too. A page that breaks a
  limit raises `PdfLimitExceededException`; `PdfSearchOptions.OnPageError` lets a search skip it and go on.
- `PdfOpenOptions.CachePageText = false` keeps memory flat when searching very large documents once.
- Encrypted documents of the standard security handler: RC4 40 and 128 bits, AES-128 and AES-256 (revisions 2 to 6).
  The empty user password is tried first; give the user or owner password in `PdfOpenOptions.Password` otherwise.
  A wrong or missing password raises `PdfEncryptedDocumentException`. `PdfDocument.Permissions` reports what the
  author allows (printing, copying, changes…); Thor.Pdf does not enforce it, each application decides.

## Not supported yet when reading

- Documents encrypted with certificates (public-key security handler) raise `PdfEncryptedDocumentException`.
- CMaps outside ISO 32000-1, Table 118 (UTF-32, JIS 2004, Adobe-KR…) are read as 2-byte codes; about a hundred
  Japan1 CIDs (JIS 2004 forms) and the CIDs Adobe gives no Unicode value have no text without ToUnicode.
- Fonts without a ToUnicode CMap give U+FFFD for glyphs they cannot name: simple fonts whose glyph names are not
  standard, and Type 0 fonts whose embedded font has no Unicode cmap or is a CFF font.
- Annotations without an appearance stream are not read, nor fields whose viewer must build it (`/NeedAppearances`);
  annotation metadata (`/Contents`, field names and values) has no API of its own.
- Inline images (`BI` … `EI`) are not listed by `GetImages`; CMYK, Lab, CCITT and JBIG2 images give their samples,
  not a file; soft masks and `/Decode` arrays are not applied to the PNG written. No rendering of pages to images.
- Columns that a file draws in another order than column by column, or whose lines never share a baseline across
  the gutter, are read line by line across; at most 16 gutters are split per page and writing direction. A table drawn
  column by column whose cells average 15 characters or more is read column by column, and right-to-left columns are
  read left column first.
- Right-to-left lines (Arabic, Hebrew) are put back in logical order by a simplified bidi algorithm: letters, digits
  and neutrals only, no explicit embeddings, no bracket pairing or mirrored brackets.

## Known limits of writing

[docs/COMPATIBILITY.md](docs/COMPATIBILITY.md) sets these limits against what iText, qpdf, PdfPig, PDFsharp, QuestPDF
and Chromium do.

- Drawing: the canvas API has Device colour spaces only (no ICC or tiling patterns; gradients are linear
  and radial shadings painted over the clip, not fill colours, and soft masks are luminosity ones); no GSUB/GPOS
  shaping beyond standard ligatures (`liga`) and pair kerning (`kern`, or a legacy `kern` table), so Indic scripts
  are not laid out and Arabic uses the font's presentation forms (joined forms and lam alef, right-to-left text put in
  visual order by a simplified bidi algorithm); `PdfDocument.DrawParagraph` and `DrawTable` go on to new pages,
  `PdfCanvas.DrawParagraph` draws on one.
- Images: JPEG, PNG and WebP (lossy, lossless, with alpha; an animation gives its first frame); the PNG `cHRM`
  chunk is ignored, and a gray PNG of fewer than 8 bits keeps its samples under a `gAMA` chunk. TIFF, BMP and GIF give
  their first image or frame; a TIFF compressed with JPEG, JPEG 2000 or another codec than PackBits, LZW, Deflate and
  CCITT is refused, and so are planar (separate-plane) and YCbCr, Lab or floating-point TIFFs, BigTIFF and CCITT
  uncompressed mode; a BMP holding a JPEG or PNG is refused.
- Forms: no JavaScript actions (formatting, calculation, validation); XFA is ignored and removed when flattening; a
  push button opens a web address or resets the form, and its caption is drawn in Helvetica (so not in PDF/A).
- Signatures: revocation data is not fetched (give the CRLs or OCSP responses to `AddValidationData`), and whether a
  certificate or time stamp authority is trusted is left to the caller; signing with DSA is not offered (DSA signatures
  are checked).
- Redaction: the structure tree, bookmarks, metadata and embedded font programs are left untouched, so a font subset
  can still hold the glyphs of removed text; progressive JPEG, JPEG 2000, JBIG2, CCITT and inline images under an area
  are removed whole (baseline JPEG is cut and stored again with Flate).
- PDF/A: PDF/A-2b, 2u, 3b and 3u (not 2a, 3a or 1); an existing PDF is not converted, and an opened PDF/A file is not
  checked as a whole, only what is drawn, attached or saved from then on; device colours must match the output intent (sRGB by default, or the ICC profile given to
  `Create`), and the HTML converter writes under sRGB only. A PDF/A-2 document
  refuses attachments (its embedded files must be PDF/A themselves): use PDF/A-3b or 3u. The Factur-X XMP extension schema
  is not written for you: give it with `SetXmpMetadata`.
- HTML: no pseudo-elements (`::before`, `::after`), and a percentage `min-`/`max-height` or `top`/`bottom` is not
  read; `Tagged = true` writes a flat structure (headings, paragraphs, list items, cells), without Figure elements for
  images. A column flex container does not share out free height (`justify-content`), auto margins of flex items
  count as 0, and `grid-row` and line-based placement are not read; text beside a float is narrowed block by block,
  not line by line, and a container grows to hold its floats; `fixed` is taken as `absolute`.
  Vertical writing: a vertical box is not broken across pages (a whole vertical document is one page high), the links,
  anchors and headings inside it are lost, a horizontal box inside it is laid out vertically, and no vertical glyph
  forms (`vert`) are applied, so upright punctuation such as 。 and 、 keeps its horizontal place in its cell and
  brackets are turned rather than swapped; fonts without `vmtx` advance one em, and glyphs are centred rather than
  placed by `VORG`. SVG: no markers or patterns, and an `image` of an SVG file is not drawn; a blur is a few copies, not a true
  Gaussian (PDF cannot blur); filters with `feTurbulence`, `feMorphology`, `feConvolveMatrix`, lighting, `feImage`,
  `feTile`, `feDisplacementMap`, a flood alone (which fills the filter region), a blend with anything but the
  background, or `primitiveUnits="objectBoundingBox"` leave the drawing as it is; colour steps map each colour, so
  where shapes of a filtered group overlap they blend before the filter rather than after; vertical text on a
  `textPath` is not turned; inline drawings get no border or background.

## Build and test

```
dotnet build Thor.Pdf.slnx
dotnet test tests/Thor.Pdf.Tests/Thor.Pdf.Tests.csproj
dotnet run -c Release --project benchmarks/Thor.Pdf.Benchmarks
```

The real-world test files are rebuilt with `scripts/build_fixtures.py`, which needs pdfLaTeX and Microsoft Edge.

`src/Thor.Pdf.Generators` is a source generator that runs during the build. It compiles the glyph list and the
standard font metrics in `src/Thor.Pdf/Resources` into binary tables inside `Thor.Pdf.dll`, so nothing is parsed at
runtime. It targets netstandard2.0, as Roslyn requires, and is not part of the NuGet package. To regenerate
`standard14.txt` from the Adobe AFM files, run `scripts/gen_metrics.py`.

## License

MIT. Embedded data files keep their own permissive terms: see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

Not affiliated with the Thor.Core package.
