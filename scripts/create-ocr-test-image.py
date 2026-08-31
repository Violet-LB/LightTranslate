from pathlib import Path

from PIL import Image, ImageDraw, ImageFont


ROOT = Path(__file__).resolve().parents[1]
OUTPUT = ROOT / "tests" / "assets" / "ocr-test.png"
FONT = Path(r"C:\Windows\Fonts\arial.ttf")


def main() -> None:
    image = Image.new("RGB", (1100, 240), "white")
    draw = ImageDraw.Draw(image)
    font = ImageFont.truetype(str(FONT), 48)
    draw.text(
        (40, 42),
        "Academic research improves patient care.",
        fill="black",
        font=font,
    )
    draw.text(
        (40, 126),
        "Local OCR keeps screenshots private.",
        fill="black",
        font=font,
    )
    OUTPUT.parent.mkdir(parents=True, exist_ok=True)
    image.save(OUTPUT, format="PNG", optimize=True)
    print(OUTPUT)


if __name__ == "__main__":
    main()
