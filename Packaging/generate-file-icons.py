"""Build the file-association ICOs from the existing application logo (Pillow)."""

import os
import re
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

PACKAGING = Path(__file__).resolve().parent
SIZES = (16, 20, 24, 32, 40, 48, 64, 128, 256)
LOGO = PACKAGING.parent / "LumaFrame.Desktop/Assets/LumaFrame.png"
FONT = Path(os.environ["WINDIR"]) / "Fonts/segoeuib.ttf"


# Native 16px glyphs keep the labels crisp in Explorer's Details view.
PIXEL_GLYPHS = {
    "A": ("010", "101", "111", "101", "101"),
    "B": ("110", "101", "110", "101", "110"),
    "C": ("011", "100", "100", "100", "011"),
    "E": ("111", "100", "110", "100", "111"),
    "F": ("111", "100", "110", "100", "100"),
    "G": ("011", "100", "101", "101", "011"),
    "H": ("101", "101", "111", "101", "101"),
    "I": ("1", "1", "1", "1", "1"),
    "J": ("011", "001", "001", "101", "010"),
    "M": ("101", "111", "111", "101", "101"),
    "N": ("101", "111", "111", "111", "101"),
    "O": ("010", "101", "101", "101", "010"),
    "P": ("110", "101", "110", "100", "100"),
    "S": ("011", "100", "010", "001", "110"),
    "T": ("111", "010", "010", "010", "010"),
    "V": ("101", "101", "101", "101", "010"),
    "W": ("101", "101", "111", "111", "101"),
}
NARROW_GLYPHS = {
    "C": ("01", "10", "10", "10", "01"),
    "E": ("11", "10", "11", "10", "11"),
    "F": ("11", "10", "11", "10", "10"),
}


def draw_small_label(image, label):
    narrow = NARROW_GLYPHS if len(label) == 5 else {}
    glyphs = [narrow.get(letter, PIXEL_GLYPHS[letter]) for letter in label]
    width = sum(len(glyph[0]) + 1 for glyph in glyphs) - 1
    x = (image.width - width + 1) // 2
    for glyph in glyphs:
        for row, pixels in enumerate(glyph):
            for column, pixel in enumerate(pixels):
                if pixel == "1":
                    image.putpixel((x + column, 10 + row), (255, 255, 255, 255))
        x += len(glyph[0]) + 1


def draw_icon(label, size, logo):
    scale = 6
    edge = scale * size
    image = Image.new("RGBA", (edge, edge))
    draw = ImageDraw.Draw(image)

    def point(x, y):
        return (round(x * edge), round(y * edge))

    def polygon(points, color):
        draw.polygon([point(*pair) for pair in points], fill=color)

    paper = [(0.15, 0.04), (0.65, 0.04), (0.85, 0.24), (0.85, 0.94),
             (0.15, 0.94)]
    polygon(paper, "#818999")
    polygon([(0.175, 0.065), (0.64, 0.065), (0.825, 0.25),
             (0.825, 0.91), (0.175, 0.91)], "#F2F5FA")
    polygon([(0.65, 0.04), (0.85, 0.24), (0.65, 0.24)], "#C6CFDF")

    logo_size = round(edge * 0.5)
    image.alpha_composite(logo.resize((logo_size, logo_size), Image.Resampling.LANCZOS),
                          point(0.235, 0.155))

    if size == 16:
        image = image.resize((size, size), Image.Resampling.LANCZOS)
        badge = ImageDraw.Draw(image)
        badge.rectangle((0, 10, 15, 15), fill="#24354F")
        draw_small_label(image, label)
        return image

    left, top = point(0.01 if size <= 24 else 0.035, 0.625)
    right, bottom = point(0.99 if size <= 24 else 0.965, 0.94)
    draw.rounded_rectangle((left, top, right - 1, bottom - 1),
                           radius=max(1, round(0.058 * edge)), fill="#24354F")

    font = ImageFont.truetype(FONT, round(edge * (0.26 if size <= 24 else 0.225)))
    x0, y0, x1, y1 = font.getbbox(label)
    text = Image.new("RGBA", (x1 - x0, y1 - y0))
    ImageDraw.Draw(text).text((-x0, -y0), label, fill="white", font=font)
    label_width = min(text.width, right - left - 2 * scale)
    if label_width != text.width:
        text = text.resize((label_width, text.height), Image.Resampling.LANCZOS)
    image.alpha_composite(text, ((left + right - text.width) // 2,
                                 (top + bottom - text.height) // 2))
    return image.resize((size, size), Image.Resampling.LANCZOS)


def main():
    extensions = re.findall(r'^#emit RegisterImageExtension\("([a-z]+)"\)$',
                            (PACKAGING / "LumaFrame.iss").read_text("utf-8-sig"), re.M)
    if not extensions or len(extensions) != len(set(extensions)):
        raise ValueError("Expected a nonempty list of unique installer extensions.")

    out = PACKAGING / "FileIcons"
    out.mkdir(exist_ok=True)
    logo = Image.open(LOGO).convert("RGBA")
    for extension in extensions:
        frames = [draw_icon(extension.upper(), size, logo) for size in SIZES]
        frames[-1].save(out / f"{extension}.ico", sizes=[frame.size for frame in frames],
                        append_images=frames[:-1])


if __name__ == "__main__":
    main()
