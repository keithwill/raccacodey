# Makes Raccacodey's icon from its SVG. It isn't part of the build: the files it writes are checked in, so that
# building needs neither Python nor Edge. Run it again after changing the SVG, from the repository's root:
#
#   python tools/make-icon.py                  uses Edge at its usual place on Windows
#   python tools/make-icon.py --edge <path>    another Edge or Chrome
#
# It needs Pillow (pip install pillow). Pillow can't draw an SVG, so Edge renders it in headless mode at each size,
# and Pillow packs the sizes into one .ico. It reads Raccacodey.App/Icon/raccacodey.svg, and writes
#
#   Raccacodey.App/Icon/raccacodey.ico   16, 20, 24, 32, 40, 48, 64, 128 and 256 pixels, for Windows
#   Raccacodey.App/Icon/raccacodey.png   256 pixels, for Linux

import argparse
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parent.parent
ICON_FOLDER = ROOT / "Raccacodey.App" / "Icon"
SVG = ICON_FOLDER / "raccacodey.svg"
ICO = ICON_FOLDER / "raccacodey.ico"
PNG = ICON_FOLDER / "raccacodey.png"

SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]
DEFAULT_EDGE = r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"

# Edge's headless window has a minimum size, so each size is drawn in the top left corner of a larger page and cut
# out afterwards.
PAGE_SIZE = 400


def render(edge: str, svg: Path, size: int, work: Path) -> Image.Image:
    page = work / f"icon-{size}.html"
    page.write_text(
        "<!DOCTYPE html><html><head><style>html, body { margin: 0; background: transparent; }"
        "img { display: block; }</style></head>"
        f'<body><img src="{svg.as_uri()}" width="{size}" height="{size}"></body></html>',
        encoding="utf-8",
    )
    shot = work / f"icon-{size}.png"
    subprocess.run(
        [
            edge,
            "--headless",
            "--disable-gpu",
            "--hide-scrollbars",
            "--force-device-scale-factor=1",
            "--default-background-color=00000000",
            f"--user-data-dir={work / 'edge-profile'}",
            f"--window-size={PAGE_SIZE},{PAGE_SIZE}",
            f"--screenshot={shot}",
            page.as_uri(),
        ],
        check=True,
        capture_output=True,
        timeout=60,
    )
    image = Image.open(shot).convert("RGBA").crop((0, 0, size, size))
    image.load()

    # Without a transparent background the icon would sit on a square, so stop rather than write that.
    corner = image.getpixel((0, 0))
    if corner[3] != 0:
        sys.exit(f"Edge didn't give a transparent background at {size} pixels: the corner is {corner}.")
    return image


def main() -> None:
    parser = argparse.ArgumentParser(description="Makes Raccacodey's .ico and .png from its SVG.")
    parser.add_argument("--edge", default=DEFAULT_EDGE, help="the path of Edge or Chrome")
    args = parser.parse_args()

    if not Path(args.edge).is_file():
        sys.exit(f"Edge isn't at {args.edge}. Give its path with --edge.")

    work = Path(tempfile.mkdtemp(prefix="raccacodey-icon-"))
    try:
        images = [render(args.edge, SVG, size, work) for size in SIZES]
    finally:
        shutil.rmtree(work, ignore_errors=True)

    largest = images[-1]
    largest.save(PNG, format="PNG", optimize=True)
    # Pillow takes the sizes of an .ico from the first image and the others given, using each as it is.
    largest.save(ICO, format="ICO", sizes=[(s, s) for s in SIZES], append_images=images[:-1])
    print(f"Wrote {ICO.relative_to(ROOT)} and {PNG.relative_to(ROOT)}.")


if __name__ == "__main__":
    main()
