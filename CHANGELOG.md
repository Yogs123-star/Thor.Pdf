# Changelog

All notable changes to Thor.Pdf. The API can still change between preview versions; breaking changes are marked.

## 0.1.0-preview.6 (December 2026)

No breaking change in the API: code written for preview.5 builds as is.

### Added

- Annotations: `PdfDocument.FlattenAnnotations` draws every annotation that is not a link or a form field (free text,
  stamps, ink, highlights, notes) on its page as its appearance shows it, then removes it (#35).
- HTML: a character no font of the `font-family` list shows (an emoji, another script) is taken from another font of
  `FontDirectories` that shows it, as browsers do, before it is drawn as a question mark: `<p>Merci 😊</p>` with
  `SystemFontDirectories` embeds Segoe UI Emoji on Windows. The fonts' `cmap` tables are read once, the first time a
  character is missing, and kept with the font index. (#31)
- Images: `PdfImage.FromBytes` and `FromFile` read TIFF, BMP and GIF, with no dependency and AOT-safe (#32). TIFF:
  the first image, in strips or tiles, bilevel, grey (1 to 16 bits), palette, RGB or CMYK, uncompressed or compressed
  with PackBits, LZW, Deflate or CCITT (modified Huffman, Group 3 1D and 2D, Group 4), with the horizontal predictor,
  an alpha extra sample, the ICC profile and the orientation; a bilevel scan stays one bit a pixel. BMP: 1 to 32 bits,
  RLE8 and RLE4, bit field masks with alpha, bottom-up or top-down. GIF: the first frame, interlaced or not, its
  transparent colour as a soft mask. The HTML converter takes them too, under the same pixel budget as PNG and WebP.

### Fixed

- Forms: `Form.Flatten()` gives the appearance it draws on the page `/Type /XObject` and `/Subtype /Form`. An
  appearance stream without them was drawn as is, and readers that check `/Subtype` skipped it: the value was gone.
  Text extraction also reads a page form whose `/Subtype` is missing when it has a `/BBox`.

## 0.1.0-preview.5 (December 2026)

No breaking change in the API: code written for preview.4 builds as is. Some behaviour changes, marked below.

### Added

- Annotations: `AddUnderline`, `AddStrikeOut` and `AddSquiggly` mark text like `AddHighlight`; `AddNote` adds a sticky
  note and `AddInk` a freehand drawing, each with its appearance.
- Forms: `Form.AddPushButton` (opens a web address, or does nothing) and `Form.AddResetButton`.
- PDF/A: `PdfConformance.PdfA2u` and `PdfA3u`. **Behaviour change:** an opened PDF/A-2 or PDF/A-3 file of level B or U
  now reports that level in `Conformance` (it was `None`), with its output intent: what is drawn into it is checked,
  and saving it encrypted is refused, as for a created PDF/A document.
- Signatures: `PdfSignatureOptions.Chain` (intermediate certificates in the CMS), `TimestampServer` (an RFC 3161 time
  stamp added to the signature), `Certification` (a DocMDP certification signature) and `RsaPss`.
  `PdfDocument.AddValidationData` fills the document security store (`/DSS`) with certificates, CRLs and OCSP
  responses, for long-term validation. `PdfSignature.Timestamp` and `Certification` report them when reading;
  RSA-PSS and DSA signatures are now checked instead of reported as unsupported.
- Images: an ICC profile in a JPEG (APP2), PNG (iCCP) or WebP (ICCP) is embedded and the image drawn under it
  (`/ICCBased`), which PDF/A takes under any output intent; the `gAMA` of a PNG without profile is applied to its
  samples. **Behaviour change:** the EXIF orientation of a JPEG, PNG or WebP is applied when the image is drawn, and
  `PdfImage.Width` and `Height` are those of the image shown upright (a portrait photo taken with a phone is no
  longer drawn on its side).
- HTML/CSS: attribute selectors (`[a]`, `=`, `~=`, `|=`, `^=`, `$=`, `*=`, `i` flag), structural and state
  pseudo-classes (`:first-child`, `:nth-child()`, `:nth-of-type()`, `:not()`, `:is()`, `:where()`, `:empty`,
  `:checked`, `:lang()`…; `:hover` and the like never match a page), and the `+` and `~` combinators;
  `min-width`, `max-width`, `min-height`, `max-height` (images keep their proportions); colours with alpha painted
  through an opacity; `position: relative` offsets; column flex containers with `align-items` and `align-self`;
  margins of flex and grid items. **Behaviour change:** a `var()` that refers to nothing now unsets the property, as
  in browsers, instead of keeping the earlier declaration; and rules whose selectors were dropped as unknown before
  (`a:hover`, `p[title]`, `h1 + p`…) now apply.
- Text: embedded fonts form their standard ligatures (GSUB `liga`) and kern pairs (GPOS `kern`, or a legacy `kern`
  table): measured, line-broken and drawn with them (`TJ`), ligatures read back as their characters. **Behaviour
  change:** text drawn with such a font is a little narrower or wider than before. CID-keyed CFF fonts (Source Han
  and the like) are drawn by CID instead of refused. `PdfDocument.DrawParagraph` paginates a paragraph as
  `DrawTable` paginates a table.
- SVG: `image` elements (JPEG, PNG, WebP, loaded as the page's images are, fitted by `preserveAspectRatio`); style
  sheets, the drawing's own `style` elements and the page's, over presentation attributes; `mix-blend-mode`;
  `word-spacing`.
- Drawing: `PdfCanvas.SetBlendMode(PdfBlendMode)`.

## 0.1.0-preview.4 (December 2026)

No breaking change: code written for preview.3 builds as is.

### Added

- Text extraction puts right-to-left lines (Arabic, Hebrew) back in logical order, numbers and Latin words left to
  right; Chromium's Arabic was read in visual order.

- `PdfSaveOptions.Linearize` writes a linearized file (ISO 32000-1, Annex F): first page first, page offset, shared
  object and outline hint tables; `qpdf --check-linearization` finds no error.

- WebP images (`PdfImage.FromFile`, `FromBytes`, and HTML `<img>`): lossy (VP8, RFC 6386) and lossless (VP8L, RFC 9649)
  decoders written for the library, alpha drawn as a soft mask.

- Arabic: embedded fonts draw Arabic letters in their joined presentation forms, lam alef as one ligature, and
  right-to-left text in visual order (Hebrew too).
- HTML: `HtmlConversionOptions.Tagged` writes a tagged PDF: structure tree (headings, paragraphs, list items, cells)
  over marked content, artifacts for backgrounds and borders, the document language.

- HTML layout: flexbox in rows (grow, shrink, basis, wrap, `justify-content`, `align-items`, gaps), CSS grid columns
  (`grid-template-columns` with `fr`, lengths, percentages, `auto`, `repeat()`, `minmax()`; `grid-column: span`;
  gaps), `float` and `clear`, and `position: absolute` (with `relative` ancestors as containing blocks).

- Signatures: visible signatures (`PdfSignatureOptions.Rectangle`, `PageIndex`, `Text`, `Font`), and an empty field
  with a rectangle gets the appearance; encrypted documents can be signed, the signature's `/Contents` left in clear.
- PDF/A: `PdfDocument.Create(conformance, iccProfile, outputCondition)` writes under a CMYK (print) or gray output
  intent, under which CMYK colours and images are drawn and RGB ones refused.
- `PdfDocument.DrawTable(...)` draws a table across as many new pages as it needs, header rows repeated.
- Redaction cuts baseline JPEG images under an area instead of removing them whole (decoded, cleared, stored with Flate).

- Bookmarks: `PdfDocument.Outline` reads them, named destinations and `GoTo` actions followed to their page;
  `AddOutlineItem(title, pageIndex, parent)` adds one, nested or not.
- Links and highlights: `PdfPage.Links` reads link annotations (address or page); `AddLink` adds a link to an address
  or a page; `AddHighlight(pageIndex, quads, color, note)` adds a highlight with its appearance, fit for
  `PdfSearchHit.Quads`.
- Images: `PdfPage.GetImages()` lists the images a page draws (form XObjects included) with their size, colour space,
  filter and placement; `PdfPageImage.ToFile()` gives JPEG and JPEG 2000 data as stored, and gray, RGB and indexed
  images as PNG.
- Fonts: `PdfEmbeddedFont.FromFile(path, collectionIndex)` and `FromBytes(data, collectionIndex)` read a font of a
  collection (`.ttc`); the one-argument forms take its first font instead of refusing the file.
- `PdfSaveOptions.CompressStreams` Flate-compresses the streams an opened file stores without a filter (XMP aside).
- HTML: CSS custom properties and `var()` (with fallbacks, inherited, in shorthands too), and the `:root` selector.
- Forms: multi-select list boxes (`AddListBox(..., options, values)`, `PdfFormField.SetValues`, `Values`,
  `IsMultiSelect`); dotted names such as `client.nom` create the field under its parents instead of being refused.

- PDF/A-3b: `PdfConformance.PdfA3b`, for `PdfDocument.Create` and `HtmlConversionOptions.Conformance`. It draws as
  PDF/A-2b does and also allows embedded files of any type, which is what Factur-X and ZUGFeRD invoices need.
- Attachments: `PdfDocument.AddAttachment(name, data, mimeType, description, relationship)` embeds a file, lists it in
  the `/EmbeddedFiles` name tree and associates it with the document (`/AF`, `/AFRelationship`);
  `PdfDocument.Attachments` lists the embedded files of any document, with their name, MIME type, description,
  relationship and data. A PDF/A-2b document refuses attachments.
- Merging: a page copied from another document (`AddPage`, `InsertPage`) brings its form fields into this document's
  form (a root field whose name is taken becomes `name_2`), and on save the bookmarks of that document pointing to the
  pages added are appended after this document's own, named destinations included.

### Fixed

- A signature in an encrypted document had its `/Contents` decrypted when read, so a valid signature written by another
  tool was reported `Malformed`.

## 0.1.0-preview.3 (December 2026)

**This preview breaks code written for preview.2.** The public API is now frozen for 1.0: names will not change again
before then. Three changes to make when you upgrade:

| preview.2 | preview.3 |
|---|---|
| `UseObjectStreams = null` / `true` / `false` | `ObjectStreams = PdfObjectStreams.AsOpened` / `Always` / `Never` |
| `document.Add(obj)` | `document.AddObject(obj)` |
| `form.AddTextField(page: 0, ...)` (named argument) | `form.AddTextField(pageIndex: 0, ...)` |

### Changed (API frozen for 1.0)

- **Breaking:** `PdfSaveOptions.UseObjectStreams` (`bool?`) is replaced by `ObjectStreams`, of the new enum
  `PdfObjectStreams`: `AsOpened` (the default, what `null` did), `Always` (`true`) or `Never` (`false`).
- **Breaking:** the first parameter of `PdfForm.AddTextField`, `AddCheckBox`, `AddRadioGroup`, `AddComboBox`,
  `AddListBox` and `AddSignatureField` is renamed `pageIndex`: it counts from 0, unlike `PdfPage.Number`. Only calls
  that name the argument change.
- **Breaking:** `PdfDocument.Add(PdfObject)` is renamed `AddObject`, beside `GetObject` and `SetObject`.

### Fixed

- A check box or radio button created with `AddCheckBox` or `AddRadioGroup` and then flattened now reads back as ✔
  or ● in `ExtractText`: its on-state appearance also carries the ZapfDingbats mark as invisible text.

## 0.1.0-preview.2 (December 2026)

### HTML to PDF

- **Vertical writing**: `writing-mode` (`vertical-rl`, `vertical-lr`, `sideways-rl`, `sideways-lr`, `tb-rl`) and
  `text-orientation`, in HTML and in SVG text. CJK, kana, Hangul and full-width characters stand upright, drawn with
  the font's vertical metrics; the rest is turned on its side. A vertical box is not yet broken across pages.
- **SVG filters drawn exactly** when their primitives chain into what PDF can paint: `feColorMatrix`,
  `feComponentTransfer`, `feFlood` composited `in` or `atop` the drawing, `feOffset`, and `feBlend` with the
  `BackgroundImage` as a PDF blend mode, in linearRGB or sRGB.
- **SVG drawings**, in the page or read as images: shapes, paths, groups, `use` and `symbol`, transforms, `viewBox`,
  fill and stroke, drawn as vector paths.
- SVG gradients drawn as native PDF shadings, for fills and strokes, with `spreadMethod` and `stop-opacity`.
- SVG `text`, `tspan` and `textPath` in the page's fonts: `x`, `y`, `dx`, `dy` and `rotate` lists, `textLength`,
  `text-anchor`, `letter-spacing`, a missing bold or italic imitated.
- SVG `clipPath` and `mask` as clips and soft masks; `feDropShadow` and blurs, approached by a few faint copies.
- `letter-spacing` in HTML text.
- Fonts: WOFF2 fonts, font collections (`.ttc`), and bold and italic imitated when a family lacks them.
- System fonts are indexed once per process and fonts are shared across conversions, so converting many documents
  is faster.
- Tables: a row is kept whole across pages, in nested tables too; header (`thead`) and footer (`tfoot`) rows repeat
  on each page; a heading just before a table stays with its first rows.
- Text in `white-space: nowrap` that overflows its line is broken instead of running off the page.

### Writing

- **AES-256 encryption on save** (revision 6): `PdfSaveOptions.Encryption`. `RemoveEncryption = true` saves an
  encrypted document in clear.
- Object streams are kept on save when the opened file had some. **Breaking:** `PdfSaveOptions.UseObjectStreams` is
  now a `bool?`; `null` (the default) keeps what the file had.
- Canvas API: linear and radial gradients (`PaintLinearGradient`, `PaintRadialGradient`) and luminosity soft masks
  (`SetSoftMask`).
- `PdfTextRun.LetterSpacing` for `DrawParagraph`.

### Reading

- `PdfDocument.ExtractText` no longer fills the page cache, so extracting a whole document once uses less memory.

### Performance

- One AES instance per thread for object encryption: AES-256 about 40 % faster.
- Fewer allocations per element in HTML conversion and per `PdfOutput`.

### Project

- Samples in `samples/`: HTML invoice, form filling, merging, text extraction. CI builds and runs them.
- Issue templates, `CONTRIBUTING.md`, and a publishing workflow with NuGet Trusted Publishing.

## 0.1.0-preview.1 (3 December 2026)

First preview: reading, text extraction and search, document creation and editing, forms, signatures, redaction,
PDF/A-2b, and HTML to PDF.
