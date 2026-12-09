# Functional coverage against other PDF tools

This page answers one question: which everyday PDF jobs Thor.Pdf can do, and which other tools do that it does not.
It measures coverage, not speed; speed is in the [README](../README.md#performance).

Of 73 jobs, Thor.Pdf does 42: 2 that no other tool here does, 40 that others do too. 29 are done by another tool and
not by Thor.Pdf; they are the work list at the end. 2 are done by none of them.

## How it was measured

- **Tools**: Thor.Pdf (main, 0.1.0-preview.3), iText 9.8.1 with pdfHTML 6.3.4 and pdfSweep 5.0.8, qpdf 12.4.2,
  PdfPig 0.1.16, PDFsharp 6.2.4 (the last MIT release), QuestPDF 2026.9.2 (community licence), and Chromium 1243
  driven by PuppeteerSharp for HTML. Each tool is used through its documented API, with the options a user would set
  (system fonts for HTML, the owner password where a tool requires it).
- **Inputs**: the real files under `tests/Thor.Pdf.Tests/Fixtures` (pdfLaTeX, Edge, qpdf-encrypted variants), and
  files made for the case by another tool: damaged copies, a signed copy and a tampered one, bookmarks and links,
  an attachment, Chromium's Japanese and Arabic PDFs.
- **Checks** never trust the tool under test. Every output must pass `qpdf --check`. Text is read back by PdfPig and
  iText (either one finding it is enough). PDF/A is validated by veraPDF. A signature passes when .NET's `SignedCms`
  verifies its CMS over its `/ByteRange`. Positions are compared with the baseline and size PdfPig reports.
- **Legend**: ✅ done; ❌ tried and failed (wrong result, exception, invalid file); ➖ no API for it; blank: outside
  what the tool is for (qpdf does not write HTML, QuestPDF does not read).

The harness is kept outside this repository, because iText and pdfSweep are licensed under the AGPL.

## Matrix

| Job | Thor.Pdf | iText 9 | qpdf | PdfPig | PDFsharp | QuestPDF | Chromium | Who does it |
|---|---|---|---|---|---|---|---|---|
| **HTML to PDF** | | | | | | | | |
| Invoice (table, tfoot, €) | ✅ | ✅ |  |  |  |  | ✅ | Thor.Pdf and others |
| 250-row report, header repeated on each page | ✅ | ✅ |  |  |  |  | ✅ | Thor.Pdf and others |
| PNG, JPEG and inline SVG | ✅ | ✅ |  |  |  |  | ✅ | Thor.Pdf and others |
| WebP image | ❌ | ❌ |  |  |  |  | ✅ | **others only** |
| `float: right` box beside the text | ❌ | ✅ |  |  |  |  | ✅ | **others only** |
| Two columns with `display: flex` | ❌ | ✅ |  |  |  |  | ✅ | **others only** |
| Three columns with `display: grid` | ❌ | ✅ |  |  |  |  | ✅ | **others only** |
| Stamp with `position: absolute` | ❌ | ✅ |  |  |  |  | ✅ | **others only** |
| CSS custom properties (`var()`) | ❌ | ✅ |  |  |  |  | ✅ | **others only** |
| Arabic shaping (lam-alef ligature) | ❌ | ❌ |  |  |  |  | ✅ | **others only** |
| Japanese with a system `.ttc` font | ✅ | ✅ |  |  |  |  | ✅ | Thor.Pdf and others |
| Links, and bookmarks from the headings | ✅ | ✅ |  |  |  |  | ✅ | Thor.Pdf and others |
| Tagged PDF (accessibility) | ❌ | ✅ |  |  |  |  | ✅ | **others only** |
| HTML to PDF/A-2b | ✅ | ✅ |  |  |  |  | ➖ | Thor.Pdf and others |
| **Creating with the API** | | | | | | | | |
| Text, PNG with alpha, JPEG | ✅ | ✅ |  | ✅ | ✅ | ✅ |  | Thor.Pdf and others |
| Embedded TrueType font, Greek, Cyrillic, € | ✅ | ✅ |  | ✅ | ✅ | ✅ |  | Thor.Pdf and others |
| Font from a `.ttc` collection | ❌ | ✅ |  | ➖ | ❌ | ✅ |  | **others only** |
| OpenType CFF font (`.otf`) | ✅ | ✅ |  | ❌ |  |  |  | Thor.Pdf and others |
| CMYK JPEG | ✅ | ✅ |  | ✅ | ❌ | ✅ |  | Thor.Pdf and others |
| 200-row table across pages, header repeated (API) | ➖ | ✅ |  |  | ➖ | ✅ |  | **others only** |
| **Forms** | | | | | | | | |
| Read form fields | ✅ | ✅ | ✅ | ❌ | ✅ |  |  | Thor.Pdf and others |
| Fill text fields and a check box | ✅ | ✅ | ➖ | ➖ | ✅ |  |  | Thor.Pdf and others |
| Flatten a filled form | ✅ | ✅ | ❌ |  | ❌ |  |  | Thor.Pdf and others |
| Create text, check box, radio and combo fields | ✅ | ✅ |  | ➖ | ➖ | ➖ |  | Thor.Pdf and others |
| Multi-select list box with two values | ➖ | ✅ |  |  |  |  |  | **others only** |
| Create hierarchical fields (`client.nom`) | ❌ | ✅ |  |  |  |  |  | **others only** |
| **Encryption** | | | | | | | | |
| Encrypt with AES-256 | ✅ | ✅ | ✅ | ➖ | ✅ |  |  | Thor.Pdf and others |
| Open 11 encrypted variants (RC4 40/128, AES 128/256) | ✅ | ✅ | ✅ | ✅ | ✅ |  |  | Thor.Pdf and others |
| Remove encryption | ✅ | ✅ | ✅ | ➖ | ✅ |  |  | Thor.Pdf and others |
| Read permissions | ✅ | ✅ | ✅ | ➖ | ✅ |  |  | Thor.Pdf and others |
| **PDF/A** | | | | | | | | |
| Create a PDF/A-2b file | ✅ | ✅ |  |  | ❌ | ✅ |  | Thor.Pdf and others |
| PDF/A-3b with an attached XML (Factur-X) | ➖ | ✅ |  |  | ➖ | ✅ |  | **others only** |
| Existing PDF (Edge invoice) copied into PDF/A-2b | ✅ | ✅ | ➖ |  |  |  |  | Thor.Pdf and others |
| PDF/A-2b for print (CMYK output intent and image) | ❌ | ✅ |  |  |  |  |  | **others only** |
| **Signatures** | | | | | | | | |
| Sign (invisible signature) | ✅ | ✅ | ➖ | ➖ | ✅ |  |  | Thor.Pdf and others |
| Sign with a visible appearance | ➖ | ✅ |  |  | ✅ |  |  | **others only** |
| Two successive signatures | ✅ | ✅ |  |  | ❌ |  |  | Thor.Pdf and others |
| Sign an encrypted PDF | ❌ | ✅ |  |  | ✅ |  |  | **others only** |
| Verify a signature, detect tampering | ✅ | ✅ | ➖ | ➖ | ➖ |  |  | Thor.Pdf and others |
| Edit a signed PDF without breaking the signature | ✅ | ✅ | ➖ |  | ❌ |  |  | Thor.Pdf and others |
| **Pages and assembly** | | | | | | | | |
| Merge three PDFs | ✅ | ✅ | ✅ | ✅ | ✅ |  |  | Thor.Pdf and others |
| Merge and keep the form fields | ❌ | ✅ | ✅ | ❌ | ❌ |  |  | **others only** |
| Merge and keep the bookmarks | ❌ | ✅ | ❌ | ❌ | ❌ |  |  | **others only** |
| Extract two pages to a new file | ✅ | ✅ | ✅ | ✅ | ✅ |  |  | Thor.Pdf and others |
| Rotate and reorder pages | ✅ | ✅ | ✅ |  | ✅ |  |  | Thor.Pdf and others |
| Watermark every page of an existing PDF | ✅ | ✅ | ✅ | ✅ | ✅ |  |  | Thor.Pdf and others |
| Compress a file stored uncompressed | ❌ | ✅ | ✅ |  | ❌ |  |  | **others only** |
| Linearize (fast web view) | ➖ | ➖ | ✅ |  | ➖ |  |  | **others only** |
| Attach a file to an existing PDF | ➖ | ✅ | ✅ | ➖ | ✅ |  |  | **others only** |
| Add bookmarks to an existing PDF | ➖ | ✅ | ➖ | ✅ | ✅ |  |  | **others only** |
| Add a web link to an existing page | ➖ | ✅ |  |  | ✅ |  |  | **others only** |
| Highlight a found word (review annotation) | ➖ | ✅ |  |  | ➖ |  |  | **others only** |
| Change title and author | ✅ | ✅ | ➖ |  | ✅ |  |  | Thor.Pdf and others |
| **Reading** | | | | | | | | |
| French text with ligatures | ✅ | ✅ |  | ✅ | ➖ |  |  | Thor.Pdf and others |
| Reading order on two columns | ✅ | ❌ |  | ✅ | ➖ |  |  | Thor.Pdf and others |
| Bitmap Type 3 fonts without ToUnicode (TeX) | ✅ | ❌ |  | ❌ | ➖ |  |  | Thor.Pdf only |
| Text rotated 30° | ✅ | ✅ |  | ✅ | ➖ |  |  | Thor.Pdf and others |
| Japanese (CID font from Chromium) | ✅ | ✅ |  | ✅ | ➖ |  |  | Thor.Pdf and others |
| Arabic in logical order | ❌ | ❌ |  | ❌ | ➖ |  |  | none |
| Extract the images of a page | ➖ | ✅ | ➖ | ✅ | ➖ |  |  | **others only** |
| Read the links of a page | ➖ | ✅ | ✅ | ✅ | ✅ |  |  | **others only** |
| Read the bookmarks | ➖ | ✅ | ✅ | ✅ | ✅ |  |  | **others only** |
| Read an attached file | ➖ | ✅ | ✅ | ✅ | ➖ |  |  | **others only** |
| Read title, author and XMP | ✅ | ✅ |  | ✅ | ❌ |  |  | Thor.Pdf and others |
| Search a word and get its rectangle | ✅ | ❌ |  |  |  |  |  | Thor.Pdf only |
| **Damaged files** | | | | | | | | |
| Cross-reference offsets all wrong | ✅ | ✅ | ✅ | ✅ | ❌ |  |  | Thor.Pdf and others |
| Truncated file (xref and trailer lost) | ✅ | ❌ | ✅ | ❌ | ❌ |  |  | Thor.Pdf and others |
| Wrong stream `/Length` | ✅ | ✅ | ✅ | ✅ | ✅ |  |  | Thor.Pdf and others |
| Repair, then save a clean file | ✅ | ✅ | ✅ |  | ❌ |  |  | Thor.Pdf and others |
| **Redaction** | | | | | | | | |
| Redact an area | ✅ | ✅ | ➖ |  | ➖ |  |  | Thor.Pdf and others |
| Redact every occurrence of a term | ✅ | ✅ |  |  |  |  |  | Thor.Pdf and others |
| Redact half of a JPEG, keep the rest | ❌ | ✅ |  |  |  |  |  | **others only** |
| **Rendering** | | | | | | | | |
| Render a page to PNG | ➖ | ➖ | ➖ | ➖ | ➖ |  |  | none |

## What Thor.Pdf does not do yet

Each line is a job another tool here does. They are the work list for coming releases.

- **HTML layout**: `float`, `display: flex`, `display: grid`, `position: absolute`, CSS custom properties (`var()`),
  WebP images, Arabic shaping (and the shaping of other complex scripts), tagged PDF for accessibility.
- **Fonts in the drawing API**: `PdfEmbeddedFont.FromFile` refuses `.ttc` collections, which the HTML converter
  accepts.
- **Tables in the drawing API**: `DrawTable` does not break across pages or repeat its header.
- **Forms**: a list box with several selected values; creating hierarchical fields (`client.nom` as a kid of
  `client`).
- **PDF/A**: PDF/A-3b and embedded files (Factur-X, ZUGFeRD); a CMYK output intent for print, so CMYK images.
- **Signatures**: a visible appearance; signing an encrypted document. The signature that iText writes into an
  AES-256 document is reported `Malformed` by `document.Signatures`, while its CMS verifies.
- **Assembly**: pages copied into another document lose the form fields and the bookmarks; no linearization; saving
  does not compress the streams an opened file stores uncompressed.
- **Annotations and attachments**: no API to add or read bookmarks, links, highlights or embedded files (they can be
  reached through `Catalog`, `GetObject` and `AddObject`).
- **Reading**: no API to extract images.
- **Redaction**: an image under the area is removed whole, where pdfSweep removes only the covered part.

Done by none of the tools tested: extracting Arabic in logical order from Chromium's PDF (all three readers return the
words in visual order), and rendering a page to an image.

