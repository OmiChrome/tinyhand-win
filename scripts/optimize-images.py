"""Shrink images without changing a single pixel that can be seen.

PNG: most of a hand image is fully transparent, but those pixels still carry leftover colour that
PNG has to store. Nobody can see it: TinyHand premultiplies alpha on load, which turns every pixel
with alpha 0 into 0,0,0,0, and browsers draw a pixel with alpha 0 as nothing. The script sets
those pixels to 0,0,0,0 and recompresses losslessly (oxipng).
JPEG: rewritten losslessly (mozjpeg's jpegtran: progressive, optimised Huffman tables). The
pixels are bit-for-bit the same.
ICO: each PNG frame inside is treated like a PNG.

Before writing anything, the script decodes the result and checks it draws exactly like the
original. Colour profiles and content credentials (C2PA) are kept. Any re-encode breaks a C2PA
hash, so a validator will report the credential as altered, but it still says where the image
came from.

    python -I scripts/optimize-images.py assets/hand_*.png             # in place: .png .jpg .ico
    python -I scripts/optimize-images.py --webp site/assets/hands/*.png   # lossless WebP, PNG removed
    python -I scripts/optimize-images.py --webp --thumbs site/assets/hands/thumbs site/assets/hands/*.png
    python -I scripts/optimize-images.py --avif site/assets/art/dusk.jpg  # adds dusk.avif, keeps the JPEG

Two modes are the exception to "unchanged", and only for the website:
  --thumbs  downscales (192 px tall by default, enough for a 32 px dock icon magnified 1.42x on a
            4x screen), then stores losslessly.
  --avif    lossy, for photos: quality 85 with full-resolution colour keeps film grain and colour
            where WebP and 4:2:0 AVIF smear them. Serve it from <picture> with the JPEG as fallback.
--webp is for the website only too: Windows can't always decode WebP, so the app keeps PNG.

Needs:  pip install pillow numpy pyoxipng mozjpeg-lossless-optimization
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
    sys.exit(f"{e.name} is missing. Run:  pip install pillow numpy pyoxipng mozjpeg-lossless-optimization")

# Chunks that describe the image whatever its pixel format: colour space, density, EXIF, C2PA.
KEEP_CHUNKS = {b"iCCP", b"sRGB", b"gAMA", b"cHRM", b"cICP", b"pHYs", b"eXIf", b"caBX"}
PNG_SIGNATURE = b"\x89PNG\r\n\x1a\n"


class Different(Exception):
    """The result wouldn't draw exactly like the original."""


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


def shrink_png(original: bytes) -> bytes:
    clean = visible(decode(original))
    buf = io.BytesIO()
    Image.fromarray(clean, "RGBA").save(buf, format="PNG", compress_level=1)
    small = oxipng.optimize_from_memory(
        # Zopfli is ~1% smaller but takes a minute per hand instead of two seconds.
        buf.getvalue(), level=4, deflate=oxipng.Deflaters.libdeflater(12), strip=oxipng.StripChunks.all()
    )
    result = with_kept_chunks(original, small)
    if not np.array_equal(visible(decode(result)), clean):
        raise Different("pixels changed")
    for kind, raw in chunks(result):
        if zlib.crc32(raw[4:-4]) != struct.unpack(">I", raw[-4:])[0]:
            raise Different(f"bad {kind.decode()} chunk")
    return result


def shrink_jpeg(original: bytes) -> bytes:
    try:
        import mozjpeg_lossless_optimization
    except ImportError:
        sys.exit("mozjpeg_lossless_optimization is missing. Run:  pip install mozjpeg-lossless-optimization")
    result = mozjpeg_lossless_optimization.optimize(original)
    before, after = Image.open(io.BytesIO(original)), Image.open(io.BytesIO(result))
    if not np.array_equal(np.asarray(before), np.asarray(after)):
        raise Different("pixels changed")
    # jpegtran drops metadata. Only a colour profile or a rotation would change how it looks.
    if before.info.get("icc_profile") or before.getexif().get(0x0112, 1) != 1:
        raise Different("has a colour profile or rotation that would be lost")
    return result


def shrink_ico(original: bytes) -> bytes:
    reserved, kind, count = struct.unpack("<HHH", original[:6])
    if reserved != 0 or kind != 1:
        raise Different("not an icon file")
    entries, frames = [], []
    for i in range(count):
        entry = original[6 + 16 * i:22 + 16 * i]
        size, offset = struct.unpack("<II", entry[8:16])
        frame = original[offset:offset + size]
        # Small frames can be BMP; only PNG frames are recompressed.
        if frame.startswith(PNG_SIGNATURE):
            smaller = shrink_png(frame)
            frame = smaller if len(smaller) < len(frame) else frame
        entries.append(entry[:8])
        frames.append(frame)
    out = [original[:6]]
    offset = 6 + 16 * count
    for entry, frame in zip(entries, frames):
        out.append(entry + struct.pack("<II", len(frame), offset))
        offset += len(frame)
    return b"".join(out + frames)


def encode_webp(clean: np.ndarray) -> bytes:
    buf = io.BytesIO()
    Image.fromarray(clean, "RGBA").save(buf, format="WEBP", lossless=True, quality=100, method=6, exact=True)
    result = buf.getvalue()
    if not np.array_equal(visible(decode(result)), clean):
        raise Different("WebP didn't round-trip")
    return result


def encode_avif(original: bytes, quality: int) -> bytes:
    image = Image.open(io.BytesIO(original))
    buf = io.BytesIO()
    image.convert("RGB").save(
        buf, format="AVIF", quality=quality, speed=1, subsampling="4:4:4", icc_profile=image.info.get("icc_profile")
    )
    return buf.getvalue()


SHRINK = {".png": shrink_png, ".jpg": shrink_jpeg, ".jpeg": shrink_jpeg, ".ico": shrink_ico}


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--webp", action="store_true", help="write lossless .webp next to each PNG and delete the PNG")
    parser.add_argument("--thumbs", metavar="DIR", help="with --webp: write lossless WebP thumbnails into DIR, keep the PNG")
    parser.add_argument("--height", type=int, default=192, help="thumbnail height in pixels (default 192)")
    parser.add_argument("--avif", action="store_true", help="write a lossy .avif next to each photo, keep the original")
    parser.add_argument("--quality", type=int, default=85, help="AVIF quality (default 85)")
    parser.add_argument("--check", action="store_true", help="report savings without writing anything")
    parser.add_argument("files", nargs="+")
    args = parser.parse_args()
    if args.thumbs and not args.webp:
        parser.error("--thumbs needs --webp")

    files = sorted({Path(p) for pattern in args.files for p in (glob.glob(pattern) or [pattern])})
    before = after = 0
    for path in files:
        original = path.read_bytes()
        try:
            if args.avif:
                out, result = path.with_suffix(".avif"), encode_avif(original, args.quality)
            elif args.thumbs:
                # Pillow resizes RGBA in premultiplied form, so invisible colour can't bleed into the edges.
                image = Image.fromarray(visible(decode(original)), "RGBA")
                size = (max(1, round(image.width * args.height / image.height)), args.height)
                out = Path(args.thumbs) / path.with_suffix(".webp").name
                result = encode_webp(visible(np.asarray(image.resize(size, Image.LANCZOS))))
            elif args.webp:
                out, result = path.with_suffix(".webp"), encode_webp(visible(decode(original)))
            elif path.suffix.lower() in SHRINK:
                out, result = path, SHRINK[path.suffix.lower()](original)
                if len(result) >= len(original):
                    result = original  # already as small as this gets
            else:
                print(f"{path}: skipped, not a .png, .jpg or .ico")
                continue
        except Different as e:
            print(f"{path}: {e}, nothing written", file=sys.stderr)
            return 1

        before += len(original)
        after += len(result)
        print(f"{path}: {len(original) / 1024:,.0f} KB -> {out.name} {len(result) / 1024:,.0f} KB")
        if args.check or result is original:
            continue
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_bytes(result)
        if args.webp and not args.thumbs:
            path.unlink()

    if before:
        print(f"total: {before / 1e6:.2f} MB -> {after / 1e6:.2f} MB ({100 * (1 - after / before):.0f}% smaller)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
