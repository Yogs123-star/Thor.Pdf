"""Rebuilds the real-world PDF fixtures used by the Thor.Pdf tests.

Usage: python scripts/build_fixtures.py --tex-bin DIR --edge PATH --lm-fonts DIR --dejavu-fonts DIR
Requires pdfLaTeX with the lm package, and Microsoft Edge or Google Chrome for HTML printing.
Only fonts under free licenses are used (Latin Modern, GUST Font License; DejaVu Sans, Bitstream Vera license),
so the PDFs can be redistributed.
"""
import argparse
import base64
import os
import shutil
import subprocess
import tempfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
FIXTURES = os.path.join(ROOT, "tests", "Thor.Pdf.Tests", "Fixtures")
SOURCES = os.path.join(FIXTURES, "src")


def build_latex(tex_bin, name):
    work = tempfile.mkdtemp(prefix="thorpdf-tex-")
    shutil.copy(os.path.join(SOURCES, name + ".tex"), work)
    env = dict(os.environ, SOURCE_DATE_EPOCH="1767225600", FORCE_SOURCE_DATE="1")
    subprocess.run([os.path.join(tex_bin, "pdflatex"), "-interaction=nonstopmode", name + ".tex"], cwd=work, check=True, env=env)
    shutil.copy(os.path.join(work, name + ".pdf"), FIXTURES)


def build_html(edge, name, fonts, regular, bold, mime):
    def data_url(file):
        with open(os.path.join(fonts, file), "rb") as font:
            return "data:" + mime + ";base64," + base64.b64encode(font.read()).decode("ascii")

    with open(os.path.join(SOURCES, name + ".html"), encoding="utf-8") as source:
        html = source.read()
    html = html.replace("FONT_REGULAR", data_url(regular)).replace("FONT_BOLD", data_url(bold))
    work = tempfile.mkdtemp(prefix="thorpdf-html-")
    page = os.path.join(work, name + ".html")
    with open(page, "w", encoding="utf-8") as target:
        target.write(html)
    output = os.path.join(FIXTURES, name + ".pdf")
    subprocess.run([edge, "--headless", "--disable-gpu", "--no-pdf-header-footer", "--print-to-pdf=" + output, "file:///" + page.replace("\\", "/")], check=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--tex-bin", required=True)
    parser.add_argument("--edge", required=True)
    parser.add_argument("--lm-fonts", required=True)
    parser.add_argument("--dejavu-fonts", required=True, help="folder holding DejaVuSans.ttf and DejaVuSans-Bold.ttf")
    arguments = parser.parse_args()
    build_latex(arguments.tex_bin, "latex-fr")
    build_latex(arguments.tex_bin, "latex-annotations")
    build_latex(arguments.tex_bin, "latex-columns")
    build_latex(arguments.tex_bin, "latex-bitmap")
    build_latex(arguments.tex_bin, "latex-form")
    build_html(arguments.edge, "edge-invoice", arguments.lm_fonts, "lmroman10-regular.otf", "lmroman10-bold.otf", "font/otf")
    build_html(arguments.edge, "edge-truetype", arguments.dejavu_fonts, "DejaVuSans.ttf", "DejaVuSans-Bold.ttf", "font/ttf")
    build_html(arguments.edge, "edge-arabic", arguments.dejavu_fonts, "DejaVuSans.ttf", "DejaVuSans-Bold.ttf", "font/ttf")
    print("Fixtures written to", FIXTURES)
