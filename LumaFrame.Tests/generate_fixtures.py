"""Generate the small, synthetic decoder fixtures using Python 3.11+ and Pillow 12+.

Install Pillow and pillow-heif. The preview photographs are managed separately.
"""

import argparse
import datetime
import io
import struct
import zlib
from pathlib import Path

from PIL import Image, ImageCms, ImageDraw
from pillow_heif import from_pillow


RED = (200, 40, 10, 255)
TEAL = (30, 150, 160, 255)
GOLD = (245, 220, 30, 255)


def png_chunk(name, body):
    return struct.pack(">I", len(body)) + name + body + struct.pack(">I", zlib.crc32(name + body))


def png_rows(width, height, rgba):
    return zlib.compress((b"\0" + bytes(rgba) * width) * height)


def apng_with_poster(path):
    chunks = [
        png_chunk(b"IHDR", struct.pack(">IIBBBBB", 12, 8, 8, 6, 0, 0, 0)),
        png_chunk(b"acTL", struct.pack(">II", 4, 2)),
        png_chunk(b"IDAT", png_rows(12, 8, GOLD)),
    ]
    # Placement, frame color, milliseconds, dispose (none/previous/background), blend.
    frames = [
        (0, 0, 12, 8, RED, 70, 0, 0),
        (2, 2, 4, 3, (0, 100, 240, 128), 110, 2, 1),
        (4, 1, 5, 4, (40, 210, 80, 128), 170, 1, 0),
        (9, 5, 2, 2, (10, 150, 100, 255), 230, 0, 1),
    ]
    for index, (x, y, width, height, rgba, delay, dispose, blend) in enumerate(frames):
        chunks.append(png_chunk(b"fcTL", struct.pack(
            ">IIIIIHHBB", index * 2, width, height, x, y, delay, 1000, dispose, blend,
        )))
        chunks.append(png_chunk(b"fdAT", struct.pack(">I", index * 2 + 1) + png_rows(width, height, rgba)))
    chunks.append(png_chunk(b"IEND", b""))
    path.write_bytes(b"\x89PNG\r\n\x1a\n" + b"".join(chunks))


def srgb_profile():
    profile = bytearray(ImageCms.ImageCmsProfile(ImageCms.createProfile("sRGB")).tobytes())
    profile[24:36] = struct.pack(">6H", 2026, 1, 1, 0, 0, 0)
    profile[84:100] = bytes(16)
    return bytes(profile)


def linear_rgb_profile():
    # Keep the D50-adapted sRGB colorants and replace the shared TRC with linear gamma.
    profile = bytearray(srgb_profile())
    tag_count = struct.unpack_from(">I", profile, 128)[0]
    linear_curve = struct.pack(">4sIHHI", b"para", 0, 0, 0, 65536)
    for position in range(132, 132 + tag_count * 12, 12):
        name, offset, size = struct.unpack_from(">4sII", profile, position)
        if name in (b"rTRC", b"gTRC", b"bTRC"):
            if size < len(linear_curve):
                raise ValueError("Unexpected sRGB TRC storage")
            profile[offset:offset + len(linear_curve)] = linear_curve
            struct.pack_into(">I", profile, position + 8, len(linear_curve))
    srgb = ImageCms.createProfile("sRGB")
    source = ImageCms.ImageCmsProfile(io.BytesIO(profile))
    sample = ImageCms.profileToProfile(Image.new("RGB", (1, 1), (48, 96, 160)), source, srgb)
    if sample.getpixel((0, 0)) != (120, 165, 208):
        raise ValueError("Linear RGB profile did not convert to the expected sRGB sample")
    return bytes(profile)


def riff_chunk(name, payload):
    return name + struct.pack("<I", len(payload)) + payload + (b"\0" if len(payload) & 1 else b"")


def le24(number):
    return number.to_bytes(3, "little")


def webp_frame_chunk(x, y, width, height, rgba, duration, flags):
    assert x % 2 == 0 and y % 2 == 0
    stream = io.BytesIO()
    Image.new("RGBA", (width, height), rgba).save(stream, format="WEBP", lossless=True, exact=True, method=6)
    webp = stream.getvalue()
    assert webp[12:16] == b"VP8L"
    header = b"".join(le24(value) for value in (x // 2, y // 2, width - 1, height - 1, duration))
    return riff_chunk(b"ANMF", header + bytes([flags]) + webp[12:])


def animated_webp(path):
    chunks = [
        riff_chunk(b"VP8X", b"\x12\0\0\0" + le24(11) + le24(7)),
        riff_chunk(b"ANIM", struct.pack("<IH", 0, 3)),
        webp_frame_chunk(0, 0, 12, 8, (46, 89, 149, 255), 90, 2),
        webp_frame_chunk(2, 2, 4, 4, (230, 40, 10, 128), 110, 1),
        webp_frame_chunk(2, 2, 2, 2, (75, 150, 220, 128), 170, 0),
    ]
    payload = b"WEBP" + b"".join(chunks)
    path.write_bytes(b"RIFF" + struct.pack("<I", len(payload)) + payload)


def patch_avif_movie(source_path, finite_path, total_plays):
    # Pillow emits a repeating, version-1 edit list. Set the track and movie
    # duration to three times the original 420 ms edit-list segment.
    movie = bytearray(source_path.read_bytes())
    edit = movie.index(b"elst") + 4
    if movie[edit:edit + 8] != b"\x01\x00\x00\x01\x00\x00\x00\x01":
        raise ValueError("The AVIF encoder did not generate one repeating version-1 edit")
    segment, = struct.unpack_from(">Q", movie, edit + 8)
    if segment != 420:
        raise ValueError("Unexpected AVIF segment duration or timescale")
    fixed_mp4_time = int(datetime.datetime(2026, 1, 1, tzinfo=datetime.UTC).timestamp()) + 2082844800
    for name in (b"mvhd", b"tkhd", b"mdhd"):
        offset = movie.index(name) + 4
        if movie[offset] != 1:
            raise ValueError(f"Expected a version-1 {name!r} box")
        struct.pack_into(">QQ", movie, offset + 4, fixed_mp4_time, fixed_mp4_time)
    source_path.write_bytes(movie)
    for name, duration_offset in ((b"mvhd", 24), (b"tkhd", 28)):
        offset = movie.index(name) + 4
        if struct.unpack_from(">Q", movie, offset + duration_offset)[0] != 2**64 - 1:
            raise ValueError(f"Expected an indefinite {name!r} duration")
        struct.pack_into(">Q", movie, offset + duration_offset, segment * total_plays)
    finite_path.write_bytes(movie)


def variant_ico(path):
    assets = [(16, RED), (32, GOLD), (256, TEAL)]
    entries = []
    payloads = []
    offset = 6 + 16 * len(assets)
    for size, rgba in assets:
        stream = io.BytesIO()
        Image.new("RGBA", (size, size), rgba).save(stream, format="PNG")
        payload = stream.getvalue()
        encoded_size = size % 256
        entries.append(struct.pack("<BBBBHHII", encoded_size, encoded_size, 0, 0, 1, 32, len(payload), offset))
        payloads.append(payload)
        offset += len(payload)
    path.write_bytes(struct.pack("<HHH", 0, 1, len(assets)) + b"".join(entries + payloads))


def write_svgs(output):
    svg = '<svg xmlns="http://www.w3.org/2000/svg" width="42" height="26" viewBox="0 0 42 26">{}</svg>\n'
    elements = (
        '<defs><rect id="swatch" width="12" height="17" fill="#3082d0"/></defs>'
        '<use href="#swatch" x="4" y="4" opacity="0.5"/>'
        '<rect x="22" y="4" width="16" height="17" fill="#d06020"/>'
    )
    (output / "shapes.svg").write_text(svg.format(elements), encoding="utf-8", newline="\n")
    (output / "viewbox.svg").write_text(
        '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 36 20">'
        '<rect width="36" height="20" fill="#218755"/></svg>\n', encoding="utf-8", newline="\n",
    )
    unsafe = {
        "script": '<script type="application/ecmascript">void 0</script>',
        "event": '<rect onload="void 0" width="15" height="15"/>',
        "external": '<image href="https://example.invalid/fixture.png" width="12" height="12"/>',
        "foreign-object": '<foreignObject width="10" height="10"><p xmlns="http://www.w3.org/1999/xhtml">Test</p></foreignObject>',
        "css-import": '<style>@import url("https://example.invalid/fixture.css");</style>',
    }
    for name, xml in unsafe.items():
        (output / f"unsafe-{name}.svg").write_text(svg.format(xml), encoding="utf-8", newline="\n")
    (output / "unsafe-dtd.svg").write_text(
        '<!DOCTYPE svg [<!ENTITY sample "fixture">]>\n' + svg.format('<title>&sample;</title>'),
        encoding="utf-8", newline="\n",
    )


def generate(output):
    output.mkdir(parents=True, exist_ok=True)
    jpeg = Image.new("RGB", (48, 24), (205, 43, 29))
    ImageDraw.Draw(jpeg).rectangle((0, 0, 23, 23), fill=(28, 78, 211))
    exif = jpeg.getexif()
    exif[274] = 6
    exif[271] = "LumaFrame fixture camera"
    jpeg.save(output / "progressive-oriented.jpeg", progressive=True, quality=96, subsampling=0,
              exif=exif, icc_profile=srgb_profile())
    Image.new("RGB", (24, 16), (48, 96, 160)).save(
        output / "linear-icc.jpg", progressive=True, quality=100, subsampling=0, icc_profile=linear_rgb_profile(),
    )

    transparent = Image.new("RGBA", (18, 10), (32, 100, 220, 0))
    draw = ImageDraw.Draw(transparent)
    draw.rectangle((2, 2, 7, 7), fill=(36, 140, 231, 64))
    draw.rectangle((10, 2, 15, 7), fill=GOLD)
    transparent.save(output / "straight-alpha.png")
    palette = (0, 0, 0, *RED[:3], *TEAL[:3], *GOLD[:3]) + (0,) * 756
    indexed = Image.new("P", (16, 8), 1)
    indexed.putpalette(palette)
    ImageDraw.Draw(indexed).rectangle((8, 0, 15, 7), fill=2)
    indexed.save(output / "indexed-alpha.png", transparency=bytes([0, 255, 96, 255]), bits=2)
    Image.new("I;16", (11, 9), 32768).save(output / "grayscale16.png")

    apng_with_poster(output / "poster-disposal.apng")
    frames = [Image.new("RGBA", (12, 8), color) for color in (RED, TEAL, GOLD)]
    frames[0].save(output / "first-frame.png", save_all=True, append_images=frames[1:],
                   duration=[60, 120, 180], loop=0, disposal=[0, 0, 0], blend=[0, 0, 0])

    gif_frames = []
    for color, rect in [(1, (0, 0, 5, 7)), (2, (2, 2, 4, 5)), (3, (7, 0, 11, 7))]:
        frame = Image.new("P", (12, 8), 0)
        frame.putpalette(palette)
        ImageDraw.Draw(frame).rectangle(rect, fill=color)
        gif_frames.append(frame)
    gif_frames[0].save(output / "disposal.gif", save_all=True, append_images=gif_frames[1:],
                       transparency=0, disposal=[1, 3, 1], loop=2, duration=[80, 140, 210], optimize=False)
    gif_frames[0].save(output / "infinite.gif", save_all=True, append_images=gif_frames[1:],
                       transparency=0, disposal=[1, 3, 1], loop=0, duration=[80, 140, 210], optimize=False)
    gif_frames[0].save(output / "play-once.gif", save_all=True, append_images=gif_frames[1:],
                       transparency=0, disposal=[1, 3, 1], duration=[80, 140, 210], optimize=False)

    animated_webp(output / "partial.webp")
    transparent.save(output / "lossless.webp", lossless=True, exact=True, method=6)
    Image.new("RGB", (40, 32), (174, 63, 193)).save(output / "lossy.webp", quality=90)

    avif_frames = [Image.new("RGB", (40, 32), color[:3]) for color in (RED, TEAL, GOLD)]
    avif_frames[0].save(output / "sequence.avif", save_all=True, append_images=avif_frames[1:],
                        duration=[80, 130, 210], quality=95, speed=8, subsampling="4:4:4", max_threads=2)
    patch_avif_movie(output / "sequence.avif", output / "finite-sequence.avifs", total_plays=3)
    transparent.save(output / "alpha.avif", quality=100, speed=8, subsampling="4:4:4", max_threads=2)
    heic = Image.new("RGB", (48, 32), (45, 105, 190))
    ImageDraw.Draw(heic).rectangle((24, 0, 47, 31), fill=(186, 69, 40))
    from_pillow(heic).save(output / "two-colors.heic", quality=92)

    rgb = Image.new("RGB", (19, 13), RED[:3])
    ImageDraw.Draw(rgb).rectangle((0, 8, 18, 12), fill=GOLD[:3])
    rgb.save(output / "rows-24bit.bmp")
    indexed.save(output / "indexed.bmp")
    pages = [Image.new("RGBA", size, color) for size, color in
             [((40, 28), RED), ((23, 17), (36, 140, 231, 64)), ((31, 21), TEAL)]]
    pages[0].save(output / "different-pages.tiff", save_all=True, append_images=pages[1:], compression="tiff_lzw")

    variant_ico(output / "small-first.ico")
    write_svgs(output)
    Image.new("RGB", (1536, 1024), (24, 108, 178)).save(output / "large-landscape.png", optimize=True)
    (output / "truncated.png").write_bytes((output / "straight-alpha.png").read_bytes()[:21])
    (output / "truncated.jpg").write_bytes((output / "progressive-oriented.jpeg").read_bytes()[:87])
    (output / "invalid.avif").write_bytes(struct.pack(">I4s4sI4s", 20, b"ftyp", b"avif", 0, b"mif1"))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=Path(__file__).resolve().parent / "Fixtures")
    generate(parser.parse_args().output)
