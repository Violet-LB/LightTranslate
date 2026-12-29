"""Build the original, non-empirical method-reading example used by the WPF checks."""

from pathlib import Path

from reportlab.lib.colors import HexColor
from reportlab.pdfbase.pdfmetrics import stringWidth
from reportlab.pdfgen.canvas import Canvas


OUTPUT = Path(__file__).resolve().parents[1] / "assets" / "examples" / "Method-example.pdf"
INK, BLUE, TEAL, RUST = "#183350", "#265A88", "#106A61", "#AC462A"


def article():
    OUTPUT.parent.mkdir(parents=True, exist_ok=True)
    c = Canvas(str(OUTPUT), pagesize=(612, 792), invariant=1, pageCompression=1)
    c.setTitle("Two ways to find one passage")
    c.setAuthor("LightTranslate")
    c.setSubject("Fictional worked example for learning to read method figures")

    def text(x, y, value, size=12, face="Times-Roman", color=INK, center=False):
        c.setFillColor(HexColor(color))
        c.setFont(face, size)
        (c.drawCentredString if center else c.drawString)(x, 792 - y, value)

    def line(x1, y1, x2, y2, color="#CED8DE", width=1):
        c.setStrokeColor(HexColor(color))
        c.setLineWidth(width)
        c.line(x1, 792 - y1, x2, 792 - y2)

    def paragraph(y, value, size=12):
        row = ""
        for word in value.split():
            if stringWidth((row + " " + word).strip(), "Times-Roman", size) > 507:
                text(52, y, row, size)
                y += 16
                row = ""
            row = (row + " " + word).strip()
        text(52, y, row, size)
        return y

    def page(n):
        text(52, 42, "METHOD NOTES     /     INFORMATION RETRIEVAL", 8.5, "Helvetica-Bold", BLUE)
        text(446, 42, "ILLUSTRATIVE EXAMPLE", 8, "Helvetica", BLUE)
        line(52, 53, 560, 53)
        text(52, 755, "LightTranslate     /     A teaching example, not an empirical study", 9, "Helvetica", BLUE)
        text(548, 755, str(n), 10, "Helvetica-Bold")
        line(52, 736, 560, 736)

    def node(x, y, width, title, subtitle, color, bg):
        c.setFillColor(HexColor(bg))
        c.setStrokeColor(HexColor(color))
        c.setLineWidth(.85)
        c.roundRect(x, 792-y-53, width, 53, 5, stroke=1, fill=1)
        text(x+width/2, y+22, title, 10.5, "Helvetica-Bold", color, True)
        text(x+width/2, y+38, subtitle, 8.7, "Helvetica", color, True)

    def arrow(x, y, end, level):
        mid = (x+end)/2
        line(x, y, mid, y, "#637989", 1.1)
        line(mid, y, mid, level, "#637989", 1.1)
        line(mid, level, end-2, level, "#637989", 1.1)
        line(end-6, level-3, end-2, level, "#637989", 1.1)
        line(end-6, level+3, end-2, level, "#637989", 1.1)

    page(1)
    text(52, 95, "Two ways to find one passage", 26, "Times-Bold")
    text(52, 119, "From a search question to a compact reading list", 13, "Helvetica", BLUE)
    text(52, 157, "Abstract", 13, "Times-Bold")
    paragraph(179, "Exact word matching misses paraphrases, while a semantic search can overlook rare identifiers. "
              "We illustrate how to retrieve candidates along two parallel routes, combine their ranks and then "
              "read only a small shortlist in detail. This is a worked example with no measured performance claims.")
    text(52, 252, "1  Retrieval framework", 15, "Times-Bold")
    paragraph(275, "As shown in Figure 1, a single query is sent to both indexes at once. The keyword index looks for "
              "shared terms. The dense index looks for similar meaning, even when the exact terms differ.")
    c.setFillColor(HexColor("#F5F8FB"))
    c.setStrokeColor(HexColor("#CBD8E3"))
    c.roundRect(52, 792-536, 508, 209, 7, stroke=1, fill=1)
    text(69, 351, "01    RETRIEVE IN PARALLEL", 8.4, "Helvetica-Bold", BLUE)
    text(323, 351, "02    MERGE", 8.4, "Helvetica-Bold", TEAL)
    text(445, 351, "03    RESCORE", 8.4, "Helvetica-Bold", RUST)
    node(65, 405, 75, "Query", "one question", INK, "#FFFFFF")
    node(176, 365, 110, "Keyword index", "shared words", BLUE, "#E3EEF9")
    node(176, 446, 110, "Dense index", "similar meaning", BLUE, "#E3EEF9")
    node(320, 405, 92, "Rank fusion", "joint shortlist", TEAL, "#DEF1EB")
    node(441, 405, 103, "Reranker", "final passages", RUST, "#FBE8DD")
    arrow(140, 431.5, 176, 391.5)
    arrow(140, 431.5, 176, 472.5)
    arrow(286, 391.5, 320, 424)
    arrow(286, 472.5, 320, 439)
    arrow(412, 431.5, 441, 431.5)
    text(69, 520, "Parallel retrieval expands coverage. Only the merged shortlist reaches the reranker.", 10, "Helvetica", INK)
    paragraph(558, "Figure 1. Overview of the dual retrieval framework. Both indexes receive the same query. "
              "Rank fusion merges their lists before the reranker reads the remaining candidates.", 11)
    text(52, 625, "1.1  Candidate retrieval", 14, "Times-Bold")
    paragraph(648, "Given a query and a collection of passages, the input is one question. Consider a request for "
              "papers on missed detections. The keyword index may return an exact match. In parallel, "
              "the dense index may return a passage about false negatives. Neither branch takes the other branch as input.")
    c.showPage()
    page(2)
    text(52, 94, "1.2  Rank fusion", 15, "Times-Bold")
    paragraph(118, "Rank fusion combines ordinal positions instead of adding incomparable raw scores. We take "
              "the union of the lists and keep each passage once. For each list containing a passage, we add "
              "one divided by a constant plus its one-based rank in that list. A missing passage adds zero.")
    paragraph(188, "Suppose the constant is 10. Passage A ranks first in one list and is absent from the other. Its score is "
              "1/11. Passage B ranks second in both lists. Its score is 2/12, so B moves ahead of A. These are toy values.")
    text(52, 258, "1.3  Reranking", 15, "Times-Bold")
    paragraph(282, "The reranker reads the query together with each shortlisted passage. Its output is a short list ordered "
              "by the new relevance scores. The final order need not agree with the fusion order: fusion chooses what to "
              "read closely, whereas reranking decides what to show first.")
    paragraph(352, "At inference time the two retrieval branches can run concurrently. The reranker requires the fused "
              "shortlist, so it cannot start that scoring step before the candidates have been selected.")
    text(52, 438, "2  Evaluation design", 15, "Times-Bold")
    paragraph(462, "A controlled ablation would compare keyword-only retrieval, dense-only retrieval and the fused "
              "system with the same candidate budget. To isolate the effect of reranking, keep the fused shortlist "
              "fixed and compare the order before and after reranking.")
    paragraph(532, "Recall measures coverage of relevant passages. A ranking metric can test whether relevant passages move "
              "toward the front. A higher recall does not by itself imply a better ordering.")
    text(52, 610, "3  Limitations", 15, "Times-Bold")
    paragraph(634, "The reranker cannot recover a relevant passage missing from both candidate lists. A larger pool "
              "may increase latency. No retrieval gain, speedup or deployment benefit is established by this illustration.")
    c.showPage()
    c.save()


if __name__ == "__main__":
    article()
