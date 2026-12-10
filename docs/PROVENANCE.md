# Provenance of the code

Thor.Pdf is published under the MIT License. This file records where each part of the design comes from, so that
contributors and users can check that no code under an incompatible license was copied.

## Rules for contributors

- Do not copy, translate or paraphrase line by line any code from iText, iTextSharp 5 or later, or PDFsharp 6.5 or later.
  These are licensed under the AGPL-3.0.
- PDFsharp up to 6.2.4 and iTextSharp-LGPL 4.1.6 have permissive or weak-copyleft licenses, but Thor.Pdf does not
  include their code either. Any future reuse of PDFsharp 6.2.4 (MIT) code must keep empira's copyright notice.
- Write new code from the PDF specification. Cite the section in an XML comment when it helps.
- Describe the behavior of another library in words, in an issue or a design note, never by pasting its code.

## Sources by module

| Module | Specification | Other inputs |
| --- | --- | --- |
| `Parsing/PdfLexer`, `PdfObjectParser` | ISO 32000-1, 7.2 and 7.3 | None |
| `Parsing/XrefParser`, `XrefRecovery`, `PdfFileReader`, `ObjectStreamContent` | ISO 32000-1, 7.5 | `/Prev 0` read as the end of the chain, as qpdf does (observed behavior, no code read), after 90 real files of one producer were repaired for it |
| `Document/PageTree`, `PageList` | ISO 32000-1, 7.7.3 (page tree, /Count, inheritable attributes) | None |
| `Filters/*` | ISO 32000-1, 7.4; PNG specification (RFC 2083) for predictors | Test vector of 7.4.4.2 for LZW |
| `Fonts/SimpleEncodings` | ISO 32000-1, Annex D | .NET code pages 1252 and 10000 |
| `Fonts/GlyphList`, `Fonts/CompiledNameTable` | Adobe Glyph List specification (the ITC Zapf Dingbats list applies to the ZapfDingbats font only) | Adobe Glyph List and ITC Zapf Dingbats Glyph List data (BSD-3-Clause) |
| `Fonts/StandardFontMetrics` | ISO 32000-1, 9.6.2.2 | Adobe Core 14 AFM data, see THIRD_PARTY_NOTICES.md |
| `Thor.Pdf.Generators` | Roslyn incremental generator API | None: compiles the three data files above into binary tables, and the CMaps into compressed data |
| `Fonts/CMap`, `CMapParser` | ISO 32000-1, 9.7.5 and 9.10.3; Adobe Technical Note 5014 (`usecmap`) | None |
| `Fonts/PredefinedCMaps` | ISO 32000-1, 9.7.5.2 (Table 118) and 9.10.2 (character of a CID through its ordering) | Adobe cmap-resources (BSD-3-Clause), see THIRD_PARTY_NOTICES.md; the choice among several code points of a CID is a rule of Thor.Pdf |
| `Fonts/SimpleFont`, `CompositeFont`, `Type1Encoding` | ISO 32000-1, 9.6 to 9.8; Adobe Type 1 Font Format | None |
| `Fonts/TrueTypeCmap` | OpenType specification, 'cmap' (formats 4 and 12) and 'maxp' tables | None |
| `Fonts/TexEncodings` | The public layouts of the TeX text encodings: OT1 (Knuth's Computer Modern) and T1 (the Cork encoding of the EC fonts); the `/a<code>` glyph names of pdfTeX's bitmap fonts, seen in real files | None: tables written by hand from the layouts, then checked code by code against TinyTeX's `q-rm-uni.enc` and `q-ec-uni.enc` (read only, nothing copied); `q-ts1-uni.enc` showed which codes TS1 shares with T1. The OT1/T1/TS1 choice from the codes a font uses is a rule of Thor.Pdf |
| `Text/TextInterpreter` | ISO 32000-1, 8.3, 8.4, 9.3, 9.4, 14.9.4; for annotations 12.5.3 (flags), 12.5.5 (appearance streams and their placement); ISO 32000-2, Table 171 (annotation types) | None |
| `Text/TextLayoutEngine` | None: heuristics of Thor.Pdf (columns: a gutter through three lines a side, both sides drawn as separate flows, lines of text on each) | Behavior of iText 9 observed and described in words |
| `Text/TextLayoutEngine.Bidi` | Unicode Standard Annex #9 (bidirectional algorithm), rules W2, N1, N2, I1 and L2 | None |
| `Search/*` | None: design of Thor.Pdf | Behavior of iText 9 observed and described in words |
| `Security/*` | ISO 32000-1, 7.6 (algorithms 1 to 7, crypt filters); ISO 32000-2, 7.6.4.3.3 and 7.6.4.3.4 (algorithms 2.A and 2.B, revision 6), 7.6.4.4 (algorithms 8, 9 and 10, writing revision 6); Adobe extension level 3 (revision 5) | RC4 test vectors from the Wikipedia article on RC4; encrypted fixtures made by qpdf, see below |

| `Drawing/PdfImage`, `PngDecoder` | ISO 32000-1, 8.9 (image XObjects, /SMask, colour key /Mask), 7.4.8 (DCTDecode); ITU-T T.81 (JPEG markers and frame header); PNG specification (ISO/IEC 15948: chunks, filters, Adam7) | The inverted CMYK of JPEG files with an Adobe marker, as Photoshop writes them (common knowledge, no code read) |
| `Drawing/PdfEmbeddedFont`, `EmbeddedFontObjects`, `Fonts/TrueTypeSubset` | ISO 32000-1, 9.6.4 (subset tags), 9.7.4 (CIDFonts, /W, CIDToGIDMap), 9.7.6 (Type 0, Identity-H), 9.8 (font descriptor), 9.9 (FontFile2, FontFile3 /OpenType), 9.10.3 (ToUnicode); OpenType specification (font file layout and checksums, 'head', 'hhea', 'hmtx', 'maxp', 'OS/2' fsType, 'post', 'name', 'loca', 'glyf' composite glyphs) | — |

## Test fixtures made by other tools

`tests/Thor.Pdf.Tests/Fixtures/Images/pil-*` are made by Pillow 12.2.0 (MIT-CMU) from
`Fixtures/src/images.py`, run by hand; Pillow is not a dependency. The tests' own PNG encoder
(`TestSupport/PngWriter.cs`) was checked once against Pillow's decoder: its 24 files of every 8- and 16-bit colour type,
palette depth and interlacing decode to the same samples. `pil-*.decoded` hold Pillow's decoding of the baseline JPEG files, the reference the JPEG decoder of redaction
(`Filters/JpegDecoder.cs`) is checked against. `pil-*.webp` are WebP files made by Pillow, and `pil-*.webp.decoded` Pillow's (libwebp's) RGBA
decoding of them, the reference of the WebP decoders. `Drawing/WebpTables.cs` holds the constant tables of RFC 6386
(VP8 sub-block mode and coefficient probabilities, quantizer steps), copied from the RFC's text.

`tests/Thor.Pdf.Tests/Fixtures/Fonts/test-glyf.ttf` and `test-cff.otf`, and their WOFF2 copies `test-glyf.woff2` (glyf,
loca and hmtx transformed) and `test-cff.woff2`, are made by fontTools 4.62.1 (MIT) with Brotli from
`Fixtures/src/fonts.py`, run by hand; fontTools is not a dependency. So are `test-cid.otf` (CID-keyed CFF outlines,
CIDs apart from glyph ids), `test-features.ttf` (a `liga` ligature and `kern` pairs compiled by fontTools' feaLib) and
`test-kern-table.ttf` (`test-glyf.ttf` with a legacy `kern` table). Their glyphs are plain boxes drawn by the script, so
no third-party font is in the repository.

`tests/Thor.Pdf.Tests/Fixtures/Encrypted/*.pdf` are `edge-invoice.pdf` encrypted by qpdf 12.4.2 (Apache-2.0), run
by hand. qpdf is not a dependency: no build step or test runs it. `--static-id --static-aes-iv` make the output
reproducible. From `tests/Thor.Pdf.Tests/Fixtures`, with `ENC="--encrypt --owner-password=owner"`:

| File | Arguments after `qpdf --static-id --static-aes-iv edge-invoice.pdf Encrypted/<file>` |
| --- | --- |
| `rc4-40.pdf` | `--allow-weak-crypto $ENC --user-password= --bits=40 --` |
| `rc4-40-restricted.pdf` | `--allow-weak-crypto $ENC --user-password= --bits=40 --print=n --modify=n --extract=n --annotate=n --` |
| `rc4-128.pdf` | `--allow-weak-crypto $ENC --user-password= --bits=128 --use-aes=n --` |
| `rc4-128-v4.pdf` | `--allow-weak-crypto $ENC --user-password= --bits=128 --use-aes=n --force-V4 --` |
| `rc4-128-user.pdf` | `--allow-weak-crypto $ENC --user-password=user --bits=128 --use-aes=n --` |
| `aes-128.pdf` | `--object-streams=generate $ENC --user-password= --bits=128 --use-aes=y --` |
| `aes-128-clear-metadata.pdf` | `$ENC --user-password= --bits=128 --use-aes=y --cleartext-metadata --` |
| `aes-256-r5.pdf` | `--allow-weak-crypto $ENC --user-password= --bits=256 --force-R5 --` |
| `aes-256-r6.pdf` | `--object-streams=generate $ENC --user-password= --bits=256 --` |
| `aes-256-r6-restricted.pdf` | `$ENC --user-password= --bits=256 --print=low --modify-other=n --extract=n --annotate=n --form=y --assemble=n --accessibility=y --` |
| `aes-256-r6-user.pdf` | `--object-streams=generate $ENC --user-password=user --bits=256 --` |

`tests/Thor.Pdf.Tests/Fixtures/latex-annotations.pdf` is built by pdfTeX (TinyTeX) from `Fixtures/src/latex-annotations.tex`,
like `latex-fr.pdf`: `scripts/build_fixtures.py`, or its `build_latex(tex_bin, "latex-annotations")` alone. Its two
text fields, its FreeText note and its hidden FreeText (`/F 2`) are written with the pdfTeX primitives `\pdfxform` and
`\pdfannot`: their text is only in the appearance streams, in Latin Modern, never in the page content.

`tests/Thor.Pdf.Tests/Fixtures/latex-columns.pdf` is built the same way from `Fixtures/src/latex-columns.tex`
(`build_latex(tex_bin, "latex-columns")`): the `twocolumn` class of LaTeX, a title across the page and a table in the
first column. pdfTeX draws the left column, then the right one, each table row in turn.

`tests/Thor.Pdf.Tests/Fixtures/latex-bitmap.pdf` is built the same way from `Fixtures/src/latex-bitmap.tex`
(`build_latex(tex_bin, "latex-bitmap")`), with TinyTeX as it is, without the cm-super fonts: pdfTeX then draws the EC
fonts of T1 (`ecrm1095`), the TS1 bullet (`tcrm1095`) and, with its map line removed, the OT1 font `cmr10` as Metafont
bitmaps, in Type 3 fonts whose glyphs are named `/a<code>`. The bitmaps come from the EC fonts of Jörg Knappen (free
license, "other-free" in TeX Live's catalogue) and from Knuth's Computer Modern (Knuth's license).

## How other libraries were studied

The study that led to the search feature used [REA](https://github.com/morluto/rea) 6.7.0 to read the metadata and the CIL
call graph of the published NuGet assemblies of iTextSharp 5.5.13.6, iText 9.8.0 and PDFsharp 6.2.4, 6.5.0 and
7.0.0-preview-2, without running them. The public sources of those versions were read to understand the behavior.
The findings were written up in prose, and Thor.Pdf was then written from the specification.

The same agent did the study and wrote the code, so this was not a strict two-team clean room. Have a lawyer review
this process before relying on it commercially.

Three behaviors of iText 9 were deliberately not reproduced:

- Lines are grouped with a tolerance proportional to the font size, rather than by truncating the baseline distance
  to a whole number.
- Words hyphenated at the end of a line are found.
- Glyphs drawn twice to fake bold text are read once.

The iText 9 search tests were run locally against Thor.Pdf as an external check: the test PDFs were not copied into
this repository, and Thor.Pdf returned the same rectangles to within 0.0001 point in the cases compared.
