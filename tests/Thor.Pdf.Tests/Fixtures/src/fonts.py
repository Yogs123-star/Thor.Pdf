# Builds the font fixtures of Fixtures/Fonts with fontTools: one TrueType font (glyf outlines, with a composite glyph)
# and one OpenType font with CFF outlines, both drawing plain boxes whose width depends on the glyph, so that text
# placed with them shows its widths. Made here so that no third-party font enters the repository.
# Run from this folder: python fonts.py
from pathlib import Path
from fontTools.fontBuilder import FontBuilder
from fontTools.pens.ttGlyphPen import TTGlyphPen
from fontTools.pens.t2CharStringPen import T2CharStringPen
from fontTools.ttLib.tables._g_l_y_f import GlyphComponent
from fontTools.ttLib import TTFont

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

# A CID-keyed CFF font: glyph ids are not CIDs (its charset maps glyph 3 to CID 7), as in Source Han and the like.
from fontTools.cffLib import FDArrayIndex, FontDict, FDSelect
cid_names = [".notdef", "cid00001", "cid00002", "cid00007"]
cid_widths = {".notdef": 500, "cid00001": 600, "cid00002": 700, "cid00007": 800}
fb = FontBuilder(1000, isTTF=False)
fb.setupGlyphOrder(cid_names)
charstrings = {}
for n in cid_names:
    pen = T2CharStringPen(cid_widths[n], None)
    box(pen, cid_widths[n])
    charstrings[n] = pen.getCharString()
fb.setupCFF("ThorTestCid-Regular", {"FullName": "ThorTestCid"}, charstrings, {})
top = fb.font["CFF "].cff.topDictIndex[0]
top.ROS = ("Adobe", "Identity", 0)
top.CIDCount = 8
font_dict = FontDict()
font_dict.Private = top.Private
top.FDArray = FDArrayIndex()
top.FDArray.append(font_dict)
top.FDSelect = FDSelect()
top.FDSelect.format = 3
top.FDSelect.gidArray = [0] * len(cid_names)
delattr(top, "Private")
for charstring in top.CharStrings.values():
    charstring.private = font_dict.Private
fb.setupCharacterMap({0x41: "cid00001", 0x42: "cid00002", 0x43: "cid00007"})
fb.setupHorizontalMetrics({n: (cid_widths[n], 50) for n in cid_names})
fb.setupHorizontalHeader(ascent=800, descent=-200)
fb.setupNameTable({"familyName": "ThorTestCid", "styleName": "Regular", "psName": "ThorTestCid-Regular"})
fb.setupOS2(sTypoAscender=800, sTypoDescender=-200, usWinAscent=800, usWinDescent=200, sCapHeight=700, fsType=0)
fb.setupPost()
fb.save(out / "test-cid.otf")

# OpenType features: an f_i ligature (GSUB liga) and kerning pairs (GPOS kern, one pair and one class pair), on the
# TrueType font's boxes. A legacy kern table copy goes in test-kern-table.ttf.
from fontTools.feaLib.builder import addOpenTypeFeaturesFromString
from fontTools.ttLib import newTable
from fontTools.ttLib.tables._k_e_r_n import KernTable_format_0
feature_names = names + ["f_i"]
fb = FontBuilder(1000, isTTF=True)
fb.setupGlyphOrder(feature_names)
glyphs = {}
for n in feature_names:
    pen = TTGlyphPen(None)
    if n not in ("u0020",):
        box(pen, 520 if n == "f_i" else 200 if n == "acute" else width(n))
    glyphs[n] = pen.glyph()
fb.setupGlyf(glyphs)
fb.setupCharacterMap(cmap)
fb.setupHorizontalMetrics({n: (520 if n == "f_i" else width(n), 50) for n in feature_names})
fb.setupHorizontalHeader(ascent=800, descent=-200)
fb.setupNameTable({"familyName": "ThorTestFeatures", "styleName": "Regular", "psName": "ThorTestFeatures-Regular"})
fb.setupOS2(sTypoAscender=800, sTypoDescender=-200, usWinAscent=800, usWinDescent=200, sCapHeight=700, fsType=0)
fb.setupPost()
addOpenTypeFeaturesFromString(fb.font, """
languagesystem DFLT dflt;
languagesystem latn dflt;
feature liga { sub u0066 u0069 by f_i; } liga;
feature kern {
    pos u0041 u0056 -80;
    @LEFT = [u0054 u0057];
    @RIGHT = [u006F u0061];
    enum pos @LEFT @RIGHT -60;
    pos @LEFT @RIGHT -60;
} kern;
""")
fb.save(out / "test-features.ttf")

legacy = TTFont(out / "test-glyf.ttf")
kern = newTable("kern")
kern.version = 0
subtable = KernTable_format_0()
subtable.version, subtable.coverage, subtable.format = 0, 1, 0
subtable.kernTable = {("u0041", "u0056"): -80}
kern.kernTables = [subtable]
legacy["kern"] = kern
legacy.save(out / "test-kern-table.ttf")
