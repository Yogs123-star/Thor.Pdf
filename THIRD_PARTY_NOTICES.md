# Third-party notices

Thor.Pdf is released under the MIT License (see `LICENSE`). It includes the data below, whose own terms apply. The
source files are kept in the repository; at build time, the `Thor.Pdf.Generators` source generator compiles their
content into `Thor.Pdf.dll` as read-only binary tables, or for the CMaps as compressed data.

## Adobe Glyph List and ITC Zapf Dingbats Glyph List

Files: `src/Thor.Pdf/Resources/glyphlist.txt` and `src/Thor.Pdf/Resources/zapfdingbats.txt`, unmodified, from [adobe-type-tools/agl-aglfn](https://github.com/adobe-type-tools/agl-aglfn) (`zapfdingbats.txt` taken at commit `4036a9c`). Used to map glyph names to Unicode, the second for the ZapfDingbats font only. The compiled form in `Thor.Pdf.dll` holds the same entries, sorted by name. Both files carry the notice below; the header of `glyphlist.txt` is quoted, and that of `zapfdingbats.txt` differs only by its name, "ITC Zapf Dingbats Glyph List".

```
Copyright 2002-2019 Adobe (http://www.adobe.com/).

Redistribution and use in source and binary forms, with or
without modification, are permitted provided that the
following conditions are met:

Redistributions of source code must retain the above
copyright notice, this list of conditions and the following
disclaimer.

Redistributions in binary form must reproduce the above
copyright notice, this list of conditions and the following
disclaimer in the documentation and/or other materials
provided with the distribution.

Neither the name of Adobe nor the names of its contributors
may be used to endorse or promote products derived from this
software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND
CONTRIBUTORS "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES,
INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF
MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR
CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT
NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION)
HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN
CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR
OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
-----------------------------------------------------------
Name:          Adobe Glyph List
Table version: 2.0
Date:          September 20, 2002
URL:           https://github.com/adobe-type-tools/agl-aglfn

Format: two semicolon-delimited fields:
  (1) glyph name--upper/lowercase letters and digits
  (2) Unicode scalar value--four uppercase hexadecimal digits
```

## Adobe CMap resources

Files: `src/Thor.Pdf/Resources/CMaps/*`, the 59 predefined CMaps of ISO 32000-1, Table 118 (all but Identity-H and Identity-V), unmodified, from [adobe-type-tools/cmap-resources](https://github.com/adobe-type-tools/cmap-resources) at commit `f5cf3bc`. Used to read the codes of CJK fonts and to give their CIDs Unicode text. The compiled form in `Thor.Pdf.dll` holds each file compressed with Deflate, line ends normalized; nothing else is changed. Each file keeps its own copyright header; the license of the repository reads:

```
Copyright 1990-2023 Adobe. All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:

Redistributions of source code must retain the above copyright notice,
this list of conditions and the following disclaimer.

Redistributions in binary form must reproduce the above copyright
notice, this list of conditions and the following disclaimer in the
documentation and/or other materials provided with the distribution.

Neither the name of Adobe nor the names of its contributors may be
used to endorse or promote products derived from this software without
specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
HOLDER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## Adobe Core 14 font metrics

File: `src/Thor.Pdf/Resources/standard14.txt`. **Modified**: it is derived from the Adobe Core 14 AFM files, keeping only font names, ascenders, descenders, bounding boxes, and glyph codes, names and widths. It was generated by `scripts/gen_metrics.py` from the copies distributed with Apache PDFBox. Used to position text drawn with the 14 standard fonts when a PDF omits their widths.

The original notice of the Core 14 AFM ReadMe, reproduced without modification:

> This file and the 14 PostScript(R) AFM files it accompanies may be used, copied, and distributed for any purpose and without charge, with or without modification, provided that all copyright notices are retained; that the AFM files are not distributed without this file; that all modifications to this file or any of the AFM files are prominently noted in the modified file(s); and that this paragraph is not modified.

Copyright notices of the AFM files:

- Copyright (c) 1985, 1987, 1988, 1989, 1997 Adobe Systems Incorporated. All Rights Reserved.ITC Zapf Dingbats is a registered trademark of International Typeface Corporation.
- Copyright (c) 1985, 1987, 1989, 1990, 1993, 1997 Adobe Systems Incorporated.  All Rights Reserved.Times is a trademark of Linotype-Hell AG and/or its subsidiaries.
- Copyright (c) 1985, 1987, 1989, 1990, 1997 Adobe Systems Incorporated.  All Rights Reserved.Helvetica is a trademark of Linotype-Hell AG and/or its subsidiaries.
- Copyright (c) 1985, 1987, 1989, 1990, 1997 Adobe Systems Incorporated. All rights reserved.
- Copyright (c) 1989, 1990, 1991, 1992, 1993, 1997 Adobe Systems Incorporated.  All Rights Reserved.
- Copyright (c) 1989, 1990, 1991, 1993, 1997 Adobe Systems Incorporated.  All Rights Reserved.

## Test fixtures

The files in `tests/Thor.Pdf.Tests/Fixtures` embed subsets of the Latin Modern fonts, distributed under the [GUST Font License](https://www.gust.org.pl/projects/e-foundry/licenses), and `edge-truetype.pdf` and `edge-arabic.pdf` embed subsets of DejaVu Sans, distributed under the [Bitstream Vera Fonts license with the DejaVu changes in the public domain](https://dejavu-fonts.github.io/License.html). They are used by the tests only and are not part of the NuGet package.
