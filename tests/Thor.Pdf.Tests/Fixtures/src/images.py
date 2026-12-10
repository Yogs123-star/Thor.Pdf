# Builds the image fixtures of Fixtures/Images with Pillow, from the sample formulas that ImageTests also uses.
# Run from this folder: python images.py
from pathlib import Path
from PIL import Image

W, H = 13, 7
out = Path(__file__).resolve().parent.parent / "Images"
out.mkdir(exist_ok=True)

def s8(x, y, c):
    return (x * 37 + y * 11 + c * 71) % 256

def s16(x, y, c):
    return (x * 4099 + y * 257 + c * 13001) % 65536

def image(mode, channels, sample):
    img = Image.new(mode, (W, H))
    img.putdata([tuple(sample(x, y, c) for c in range(channels)) if channels > 1 else sample(x, y, 0)
                 for y in range(H) for x in range(W)])
    return img

# PNG written by another encoder than the tests' own, with the filters Pillow picks.
image("RGBA", 4, s8).save(out / "pil-rgba8.png", optimize=True)
image("RGB", 3, s8).save(out / "pil-rgb8.png", optimize=True)
image("I;16", 1, s16).save(out / "pil-gray16.png")
palette = Image.new("P", (W, H))
palette.putpalette([v for i in range(256) for v in ((i * 3) % 256, (i * 5) % 256, (i * 7) % 256)])
palette.putdata([(x + 2 * y) % 256 for y in range(H) for x in range(W)])
palette.save(out / "pil-p8-trns.png", transparency=bytes((i * 40) % 256 for i in range(20)))

# JPEG: the tests read only their frame headers; drawn, they show smooth gradients.
def gradient(mode, channels, progressive=False, name=""):
    img = Image.new(mode, (64, 48))
    img.putdata([tuple((x * 4 + c * 60 + y * 2) % 256 for c in range(channels)) if channels > 1 else (x * 4 + y) % 256
                 for y in range(48) for x in range(64)])
    img.save(out / name, quality=90, progressive=progressive)

gradient("L", 1, name="pil-gray.jpg")
gradient("RGB", 3, progressive=True, name="pil-rgb-progressive.jpg")
gradient("CMYK", 4, name="pil-cmyk.jpg")

# Baseline JPEG with 4:2:0 chroma, and Pillow's decoding of each baseline JPEG (raw samples, CMYK as Pillow gives it):
# the reference the redaction's JPEG decoder is checked against.
def checker():
    img = Image.new("RGB", (64, 48))
    img.putdata([(x * 4, y * 5, (x * y) % 256 if (x // 8 + y // 8) % 2 else 40) for y in range(48) for x in range(64)])
    img.save(out / "pil-rgb-baseline.jpg", quality=90, subsampling=2)

checker()
for name in ("pil-gray.jpg", "pil-cmyk.jpg", "pil-rgb-baseline.jpg"):
    (out / name.replace(".jpg", ".decoded")).write_bytes(Image.open(out / name).tobytes())

# WebP, lossy and lossless, with and without alpha, and Pillow's decoding (RGBA) of each: the reference of the WebP decoders.
def webp_sample(mode):
    img = Image.new(mode, (64, 48))
    img.putdata([(x * 4, y * 5, (x * y) % 256 if (x // 8 + y // 8) % 2 else 40) + ((255 if x < 40 else x * 3),) * (mode == "RGBA")
                 for y in range(48) for x in range(64)])
    return img

webp_sample("RGB").save(out / "pil-lossy.webp", quality=80)
webp_sample("RGBA").save(out / "pil-lossy-alpha.webp", quality=80)
webp_sample("RGB").save(out / "pil-lossless.webp", lossless=True)
webp_sample("RGBA").save(out / "pil-lossless-alpha.webp", lossless=True)
few = Image.new("RGB", (40, 30))
few.putdata([((x // 10) * 80, (y // 10) * 100, 50) for y in range(30) for x in range(40)])
few.save(out / "pil-lossless-palette.webp", lossless=True)
for name in ("pil-lossy.webp", "pil-lossy-alpha.webp", "pil-lossless.webp", "pil-lossless-alpha.webp", "pil-lossless-palette.webp"):
    (out / name.replace(".webp", ".webp.decoded")).write_bytes(Image.open(out / name).convert("RGBA").tobytes())
