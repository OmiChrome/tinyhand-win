"""Shrink PNG images without changing a single pixel that can be seen.

Most of a hand image is fully transparent, but those pixels still carry leftover colour that PNG
has to store. Nobody can see it: TinyHand premultiplies alpha on load, which turns every pixel
with alpha 0 into 0,0,0,0, and browsers draw a pixel with alpha 0 as nothing. This script sets
those pixels to 0,0,0,0, recompresses losslessly (oxipng), and checks that every
pixel with alpha above 0 is unchanged before it writes anything.

Colour profiles and content credentials (C2PA) are kept. Any re-encode breaks a C2PA hash, so
a validator will report the credential as altered, but it still says where the image came from.

    python -I scripts/optimize-images.py assets/hand_*.png            # PNG in place
    python -I scripts/optimize-images.py --webp --thumbs site/assets/hands/thumbs site/assets/hands/*.png
    python -I scripts/optimize-images.py --webp site/assets/hands/*.png  # lossless WebP, PNG removed

Thumbnails are the one exception to "unchanged": they're downscaled (192 px tall by default,
enough for a 32 px dock icon magnified 1.42x on a 4x screen) and then stored losslessly.

--webp is for the website only: Windows can't always decode WebP, so the app keeps PNG.
Needs Pillow, numpy and pyoxipng:  pip install pillow numpy pyoxipng
"""
import argparse
import glob
import io
import struct
import sys
import zlib
from pathlib import Path

try:
    import numpy as np
    import oxipng
    from PIL import Image
except ImportError as e:
    sys.exit(f"{e.name} is missing. Run:  pip install pillow numpy pyoxipng")

# Chunks that describe the image whatever its pixel format: colour space, density, EXIF, C2PA.
KEEP_CHUNKS = {b"iCCP", b"sRGB", b"gAMA", b"cHRM", b"cICP", b"pHYs", b"eXIf", b"caBX"}


def chunks(data: bytes):
    pos = 8
    while pos < len(data):
        (length,) = struct.unpack(">I", data[pos:pos + 4])
        yield data[pos + 4:pos + 8], data[pos:pos + 12 + length]
        pos += 12 + length


def with_kept_chunks(original: bytes, new: bytes) -> bytes:
    """Put the original's colour and provenance chunks into the new file, before its image data."""
    kept = [raw for kind, raw in chunks(original) if kind in KEEP_CHUNKS]
    out = [new[:8]]
    for kind, raw in chunks(new):
        if kind in KEEP_CHUNKS:
            continue
        if kind == b"IDAT" and kept:
            out += kept
            kept = []
        out.append(raw)
    return b"".join(out)


def visible(rgba: np.ndarray) -> np.ndarray:
    """What gets drawn: the same pixels with every alpha-0 pixel set to 0,0,0,0."""
    out = rgba.copy()
    out[rgba[..., 3] == 0] = 0
    return out


def decode(data: bytes) -> np.ndarray:
    return np.asarray(Image.open(io.BytesIO(data)).convert("RGBA"))


def optimize_png(original: bytes, clean: np.ndarray) -> bytes:
    buf = io.BytesIO()
    Image.fromarray(clean, "RGBA").save(buf, format="PNG", compress_level=1)
    small = oxipng.optimize_from_memory(
        # Zopfli is ~1% smaller but takes a minute per hand instead of two seconds.
        buf.getvalue(), level=4, deflate=oxipng.Deflaters.libdeflater(12), strip=oxipng.StripChunks.all()
    )
    return with_kept_chunks(original, small)


def encode_webp(clean: np.ndarray) -> bytes:
    buf = io.BytesIO()
    Image.fromarray(clean, "RGBA").save(buf, format="WEBP", lossless=True, quality=100, method=6, exact=True)
    return buf.getvalue()


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--webp", action="store_true", help="write lossless .webp next to each PNG and delete the PNG")
    parser.add_argument("--thumbs", metavar="DIR", help="with --webp: write lossless WebP thumbnails into DIR, keep the PNG")
    parser.add_argument("--height", type=int, default=192, help="thumbnail height in pixels (default 192)")
    parser.add_argument("--check", action="store_true", help="report savings without writing anything")
    parser.add_argument("files", nargs="+")
    args = parser.parse_args()
    if args.thumbs and not args.webp:
        parser.error("--thumbs needs --webp")

    files = sorted({Path(p) for pattern in args.files for p in (glob.glob(pattern) or [pattern])})
    before = after = 0
    for path in files:
        original = path.read_bytes()
        source = decode(original)
        clean = visible(source)

        if args.thumbs:
            # Pillow resizes RGBA in premultiplied form, so invisible colour can't bleed into the edges.
            image = Image.fromarray(clean, "RGBA")
            size = (max(1, round(image.width * args.height / image.height)), args.height)
            thumb = visible(np.asarray(image.resize(size, Image.LANCZOS)))
            result = encode_webp(thumb)
            if not np.array_equal(visible(decode(result)), thumb):
                print(f"{path}: thumbnail didn't round-trip, nothing written", file=sys.stderr)
                return 1
            before += len(original)
            after += len(result)
            print(f"{path}: {image.height} px -> {args.height} px thumbnail, {len(result) / 1024:,.0f} KB")
            if not args.check:
                Path(args.thumbs).mkdir(parents=True, exist_ok=True)
                (Path(args.thumbs) / path.with_suffix(".webp").name).write_bytes(result)
            continue

        result = encode_webp(clean) if args.webp else optimize_png(original, clean)

        # Never write anything that would draw differently from the original.
        if not np.array_equal(visible(decode(result)), clean):
            print(f"{path}: result differs from the original, left as is", file=sys.stderr)
            return 1
        if not args.webp and len(result) >= len(original):
            result = original  # already as small as this gets
        if not args.webp:
            for kind, raw in chunks(result):
                if zlib.crc32(raw[4:-4]) != struct.unpack(">I", raw[-4:])[0]:
                    print(f"{path}: bad {kind.decode()} chunk, left as is", file=sys.stderr)
                    return 1

        before += len(original)
        after += len(result)
        print(f"{path}: {len(original) / 1024:,.0f} KB -> {len(result) / 1024:,.0f} KB")
        if args.check:
            continue
        if args.webp:
            path.with_suffix(".webp").write_bytes(result)
            path.unlink()
        elif result is not original:
            path.write_bytes(result)

    if before:
        print(f"total: {before / 1e6:.1f} MB -> {after / 1e6:.1f} MB ({100 * (1 - after / before):.0f}% smaller)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
