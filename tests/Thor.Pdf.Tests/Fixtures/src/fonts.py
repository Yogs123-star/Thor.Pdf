# Builds the font fixtures of Fixtures/Fonts with fontTools: one TrueType font (glyf outlines, with a composite glyph)
# and one OpenType font with CFF outlines, both drawing plain boxes whose width depends on the glyph, so that text
# placed with them shows its widths. Made here so that no third-party font enters the repository.
# Run from this folder: python fonts.py
from pathlib import Path
from fontTools.fontBuilder import FontBuilder
from fontTools.pens.ttGlyphPen import TTGlyphPen
from fontTools.pens.t2CharStringPen import T2CharStringPen
from fontTools.ttLib.tables._g_l_y_f import GlyphComponent

out = Path(__file__).resolve().parent.parent / "Fonts"
out.mkdir(exist_ok=True)

# Printable ASCII, then accents (eacute is composite in the TrueType font), euro, Greek, CJK, and a character outside
# the basic plane (mathematical bold capital A) so that the cmap needs format 12.
extra = [0xE9, 0x20AC, 0x3A9, 0x4E2D, 0x1D400]
codes = list(range(0x20, 0x7F)) + extra
names = [".notdef"] + [f"u{c:04X}" for c in codes] + ["acute"]
cmap = {c: f"u{c:04X}" for c in codes}

def width(name):
    if name == ".notdef":
        return 500
    if name == "acute":
        return 0
    c = int(name[1:], 16)
    return 250 if c == 0x20 else 1000 if c >= 0x4E00 else 300 + (c * 37) % 500

def box(pen, w, top=700, bottom=0, left=50):
    pen.moveTo((left, bottom))
    pen.lineTo((left, top))
    pen.lineTo((max(left + 10, w - 50), top))
    pen.lineTo((max(left + 10, w - 50), bottom))
    pen.closePath()

def common(fb, family):
    fb.setupCharacterMap(cmap)
    fb.setupHorizontalMetrics({n: (width(n), 50) for n in names})
    fb.setupHorizontalHeader(ascent=800, descent=-200)
    fb.setupNameTable({"familyName": family, "styleName": "Regular", "psName": family + "-Regular"})
    fb.setupOS2(sTypoAscender=800, sTypoDescender=-200, usWinAscent=800, usWinDescent=200, sCapHeight=700, fsType=0)
    fb.setupPost()

# TrueType outlines.
fb = FontBuilder(1000, isTTF=True)
fb.setupGlyphOrder(names)
glyphs = {}
for n in names:
    pen = TTGlyphPen(None)
    if n == "acute":
        box(pen, 200, top=900, bottom=760, left=100)
    elif n != "u0020" and n != "u00E9":
        box(pen, width(n))
    glyphs[n] = pen.glyph()
# eacute = e + acute, as composite glyphs are: the subset must keep both components.
e = TTGlyphPen(glyphs)
e.addComponent("u0065", (1, 0, 0, 1, 0, 0))
e.addComponent("acute", (1, 0, 0, 1, 80, 0))
glyphs["u00E9"] = e.glyph()
fb.setupGlyf(glyphs)
common(fb, "ThorTestGlyf")
fb.save(out / "test-glyf.ttf")

# CFF outlines.
fb = FontBuilder(1000, isTTF=False)
fb.setupGlyphOrder(names)
charstrings = {}
for n in names:
    pen = T2CharStringPen(width(n), None)
    if n == "acute":
        box(pen, 200, top=900, bottom=760, left=100)
    elif n != "u0020":
        box(pen, width(n))
    charstrings[n] = pen.getCharString()
fb.setupCFF("ThorTestCff-Regular", {"FullName": "ThorTestCff"}, charstrings, {})
common(fb, "ThorTestCff")
fb.save(out / "test-cff.otf")

# WOFF 2.0 copies of both: glyf, loca and hmtx transformed in the TrueType one, no table transformed in the CFF one.
from fontTools.ttLib import woff2
woff2.compress(str(out / "test-glyf.ttf"), str(out / "test-glyf.woff2"), transform_tables={"glyf", "loca", "hmtx"})
woff2.compress(str(out / "test-cff.otf"), str(out / "test-cff.woff2"))
