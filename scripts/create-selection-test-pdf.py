from pathlib import Path

from reportlab.lib.pagesizes import A4
from reportlab.lib.units import mm
from reportlab.pdfgen import canvas


ROOT = Path(__file__).resolve().parents[1]
OUTPUT = ROOT / "tests" / "assets" / "selection-test.pdf"


def main() -> None:
    OUTPUT.parent.mkdir(parents=True, exist_ok=True)

    page = canvas.Canvas(str(OUTPUT), pagesize=A4, pageCompression=1)
    page.setTitle("LightTranslate Selection Test")
    page.setAuthor("LightTranslate project")
    page.setSubject("Locally generated selectable English text for browser PDF testing")

    width, height = A4
    left = 24 * mm
    top = height - 28 * mm

    page.setFont("Helvetica-Bold", 20)
    page.drawString(left, top, "LightTranslate PDF Selection Test")

    page.setFont("Helvetica", 12)
    lines = [
        "This document contains selectable English text for repeatable browser testing.",
        "Drag across this sentence to verify paragraph selection and popup placement.",
        "Double-click the word reproducibility to verify the compact dictionary mode.",
        "The generated PDF is original project test data and may be redistributed.",
    ]

    line_y = top - 14 * mm
    for line in lines:
        page.drawString(left, line_y, line)
        line_y -= 8 * mm

    page.setFont("Helvetica-Oblique", 10)
    page.drawString(
        left,
        22 * mm,
        "No personal data, API keys, screenshots, or third-party text are included.",
    )

    page.showPage()
    page.save()
    print(OUTPUT)


if __name__ == "__main__":
    main()

