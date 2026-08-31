from pathlib import Path

import pypdfium2 as pdfium
from pypdf import PdfReader


ROOT = Path(__file__).resolve().parents[1]
INPUT = ROOT / "tests" / "assets" / "selection-test.pdf"
OUTPUT_DIRECTORY = ROOT / "tmp" / "pdfs"


def main() -> None:
    OUTPUT_DIRECTORY.mkdir(parents=True, exist_ok=True)

    reader = PdfReader(INPUT)
    extracted = "\n".join(page.extract_text() or "" for page in reader.pages)
    required_text = [
        "LightTranslate PDF Selection Test",
        "selectable English text",
        "reproducibility",
    ]
    missing = [text for text in required_text if text not in extracted]
    if missing:
        raise RuntimeError(f"Missing expected selectable text: {missing}")

    document = pdfium.PdfDocument(INPUT)
    for page_number, page in enumerate(document, start=1):
        bitmap = page.render(scale=2.0)
        output = OUTPUT_DIRECTORY / f"selection-test-{page_number}.png"
        bitmap.to_pil().save(output)
        print(output)


if __name__ == "__main__":
    main()

