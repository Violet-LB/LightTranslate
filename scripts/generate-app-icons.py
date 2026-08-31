from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter, ImageFont


ROOT = Path(__file__).resolve().parents[1]
OUTPUT = ROOT / "src" / "LightTranslate.App" / "Assets"
OUTPUT.mkdir(parents=True, exist_ok=True)

MASTER_SIZE = 256
SCALE = 4
ICON_SIZES = [
    (16, 16),
    (20, 20),
    (24, 24),
    (32, 32),
    (40, 40),
    (48, 48),
    (64, 64),
    (128, 128),
    (256, 256),
]


def find_font(cjk: bool) -> str:
    candidates = (
        [
            Path("C:/Windows/Fonts/msyhbd.ttc"),
            Path("C:/Windows/Fonts/msyh.ttc"),
        ]
        if cjk
        else [
            Path("C:/Windows/Fonts/segoeuib.ttf"),
            Path("C:/Windows/Fonts/seguisb.ttf"),
            Path("C:/Windows/Fonts/arialbd.ttf"),
        ]
    )
    for candidate in candidates:
        if candidate.exists():
            return str(candidate)
    raise FileNotFoundError("No suitable icon font was found.")


def scaled_box(
    left: int,
    top: int,
    right: int,
    bottom: int,
) -> tuple[int, int, int, int]:
    return (
        left * SCALE,
        top * SCALE,
        right * SCALE,
        bottom * SCALE,
    )


def mix(
    first: tuple[int, int, int],
    second: tuple[int, int, int],
    amount: float,
) -> tuple[int, int, int]:
    return tuple(
        round(left + (right - left) * amount)
        for left, right in zip(first, second)
    )


def draw_centered_text(
    layer: Image.Image,
    box: tuple[int, int, int, int],
    text: str,
    font_path: str,
    font_size: int,
    fill: tuple[int, int, int, int],
    y_offset: int = 0,
) -> None:
    draw = ImageDraw.Draw(layer)
    font = ImageFont.truetype(font_path, font_size * SCALE)
    left, top, right, bottom = scaled_box(*box)
    bounds = draw.textbbox((0, 0), text, font=font)
    text_width = bounds[2] - bounds[0]
    text_height = bounds[3] - bounds[1]
    x = left + ((right - left - text_width) / 2) - bounds[0]
    y = (
        top
        + ((bottom - top - text_height) / 2)
        - bounds[1]
        + (y_offset * SCALE)
    )
    draw.text((x, y), text, font=font, fill=fill)


def create_base(active: bool) -> Image.Image:
    size = MASTER_SIZE * SCALE
    canvas = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    outer_box = scaled_box(13, 13, 243, 243)
    radius = 59 * SCALE

    shadow = Image.new("RGBA", canvas.size, (0, 0, 0, 0))
    ImageDraw.Draw(shadow).rounded_rectangle(
        scaled_box(15, 20, 241, 246),
        radius=radius,
        fill=(23, 18, 62, 104),
    )
    shadow = shadow.filter(ImageFilter.GaussianBlur(10 * SCALE))
    canvas.alpha_composite(shadow)

    top = (125, 103, 255) if active else (145, 143, 165)
    middle = (91, 68, 231) if active else (104, 102, 125)
    bottom = (53, 42, 177) if active else (70, 69, 89)
    gradient = Image.new("RGBA", canvas.size, (0, 0, 0, 0))
    gradient_draw = ImageDraw.Draw(gradient)
    top_y = outer_box[1]
    bottom_y = outer_box[3]
    for y in range(top_y, bottom_y + 1):
        position = (y - top_y) / (bottom_y - top_y)
        if position < 0.48:
            color = mix(top, middle, position / 0.48)
        else:
            color = mix(middle, bottom, (position - 0.48) / 0.52)
        gradient_draw.line(
            (outer_box[0], y, outer_box[2], y),
            fill=(*color, 255),
        )

    mask = Image.new("L", canvas.size, 0)
    ImageDraw.Draw(mask).rounded_rectangle(
        outer_box,
        radius=radius,
        fill=255,
    )
    canvas.alpha_composite(
        Image.composite(
            gradient,
            Image.new("RGBA", canvas.size, (0, 0, 0, 0)),
            mask,
        )
    )

    if active:
        glow = Image.new("RGBA", canvas.size, (0, 0, 0, 0))
        ImageDraw.Draw(glow).ellipse(
            scaled_box(115, 1, 268, 157),
            fill=(91, 224, 255, 122),
        )
        glow = glow.filter(ImageFilter.GaussianBlur(34 * SCALE))
        glow.putalpha(Image.composite(glow.getchannel("A"), Image.new(
            "L", canvas.size, 0), mask))
        canvas.alpha_composite(glow)

    outline = ImageDraw.Draw(canvas)
    outline.rounded_rectangle(
        scaled_box(15, 15, 241, 241),
        radius=57 * SCALE,
        outline=(255, 255, 255, 96),
        width=2 * SCALE,
    )
    outline.arc(
        scaled_box(24, 22, 232, 205),
        start=202,
        end=334,
        fill=(255, 255, 255, 52),
        width=2 * SCALE,
    )
    return canvas


def add_translation_mark(canvas: Image.Image, active: bool) -> None:
    back_fill = (
        (174, 231, 255, 244)
        if active
        else (218, 219, 226, 242)
    )
    front_fill = (255, 255, 255, 250)
    ink = (
        (63, 48, 190, 255)
        if active
        else (78, 77, 96, 255)
    )

    card_shadow = Image.new("RGBA", canvas.size, (0, 0, 0, 0))
    shadow_draw = ImageDraw.Draw(card_shadow)
    shadow_draw.rounded_rectangle(
        scaled_box(96, 62, 203, 153),
        radius=25 * SCALE,
        fill=(18, 16, 53, 72),
    )
    shadow_draw.rounded_rectangle(
        scaled_box(51, 102, 169, 200),
        radius=28 * SCALE,
        fill=(18, 16, 53, 86),
    )
    card_shadow = card_shadow.filter(
        ImageFilter.GaussianBlur(7 * SCALE)
    )
    canvas.alpha_composite(card_shadow)

    mark = Image.new("RGBA", canvas.size, (0, 0, 0, 0))
    draw = ImageDraw.Draw(mark)

    draw.rounded_rectangle(
        scaled_box(91, 54, 201, 147),
        radius=25 * SCALE,
        fill=back_fill,
        outline=(255, 255, 255, 132),
        width=2 * SCALE,
    )
    draw.polygon(
        [
            (166 * SCALE, 139 * SCALE),
            (195 * SCALE, 159 * SCALE),
            (181 * SCALE, 130 * SCALE),
        ],
        fill=back_fill,
    )

    draw.rounded_rectangle(
        scaled_box(53, 92, 169, 191),
        radius=28 * SCALE,
        fill=front_fill,
        outline=(255, 255, 255, 196),
        width=2 * SCALE,
    )
    draw.polygon(
        [
            (77 * SCALE, 181 * SCALE),
            (50 * SCALE, 207 * SCALE),
            (89 * SCALE, 191 * SCALE),
        ],
        fill=front_fill,
    )

    draw_centered_text(
        mark,
        (102, 60, 190, 138),
        "A",
        find_font(cjk=False),
        51,
        ink,
        y_offset=-1,
    )
    draw_centered_text(
        mark,
        (62, 99, 161, 183),
        "文",
        find_font(cjk=True),
        55,
        ink,
        y_offset=-2,
    )
    canvas.alpha_composite(mark)


def add_paused_badge(canvas: Image.Image) -> None:
    badge = Image.new("RGBA", canvas.size, (0, 0, 0, 0))
    draw = ImageDraw.Draw(badge)
    draw.ellipse(
        scaled_box(170, 171, 232, 233),
        fill=(39, 39, 53, 245),
        outline=(255, 255, 255, 220),
        width=4 * SCALE,
    )
    draw.rounded_rectangle(
        scaled_box(190, 189, 197, 215),
        radius=3 * SCALE,
        fill=(255, 255, 255, 246),
    )
    draw.rounded_rectangle(
        scaled_box(205, 189, 212, 215),
        radius=3 * SCALE,
        fill=(255, 255, 255, 246),
    )
    canvas.alpha_composite(badge)


def create_icon(active: bool) -> Image.Image:
    canvas = create_base(active)
    add_translation_mark(canvas, active)
    if not active:
        add_paused_badge(canvas)
    return canvas.resize(
        (MASTER_SIZE, MASTER_SIZE),
        Image.Resampling.LANCZOS,
    )


def save_icon(name: str, image: Image.Image) -> None:
    image.save(OUTPUT / f"{name}.png", "PNG", optimize=True)
    image.save(
        OUTPUT / f"{name}.ico",
        "ICO",
        sizes=ICON_SIZES,
    )


def main() -> None:
    save_icon("LightTranslate", create_icon(active=True))
    save_icon("LightTranslate-paused", create_icon(active=False))


if __name__ == "__main__":
    main()
