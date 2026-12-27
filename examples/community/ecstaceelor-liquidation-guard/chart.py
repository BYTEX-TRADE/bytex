"""Draws chart.svg from trades.csv: how many of the trades were liquidated, and what they left on average.

    python chart.py
"""
import csv
import pathlib

HERE = pathlib.Path(__file__).resolve().parent
METHODS = [("guard", "3", "Liquidation Guard"), ("none", "3", "Doing nothing"), ("stop", "3", "Plain stop"), ("none", "1", "No borrowing")]
INK, SOFT, SURFACE, MAIN, OTHER = "#191919", "#666666", "#ffffff", "#257de0", "#b9c0c8"
WIDTH, NAMES, PANEL, GAP, ROW, TOP = 860, 150, 270, 90, 42, 84


def main():
    with (HERE / "trades.csv").open() as file:
        rows = list(csv.DictReader(file))
    figures = []
    for protection, leverage, name in METHODS:
        chosen = [r for r in rows if (r["protection"], r["leverage"]) == (protection, leverage)]
        figures.append((name, sum(int(r["liquidations"]) > 0 for r in chosen), sum(float(r["usdt_left"]) for r in chosen) / len(chosen)))
    trades = len(rows) // len(METHODS)
    height = TOP + ROW * len(METHODS) + 12
    out = [
        f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {WIDTH} {height}" role="img" font-family="system-ui, -apple-system, Segoe UI, Helvetica, Arial, sans-serif">',
        f"<title>Trades liquidated and average money left, over {trades} trades</title>",
        f'<rect width="{WIDTH}" height="{height}" fill="{SURFACE}"/>',
    ]
    panels = [(f"Trades liquidated, of {trades}", 1, lambda v: f"{v:.0f}"), ("Average left from 10,000 USDT", 2, lambda v: f"{v:,.0f}")]
    for number, (title, column, text) in enumerate(panels):
        left = NAMES + number * (PANEL + GAP)
        out.append(f'<text x="{left}" y="34" font-size="15" font-weight="600" fill="{INK}">{title}</text>')
        out.append(f'<line x1="{left}" y1="{TOP - 24}" x2="{left}" y2="{height - 20}" stroke="{SOFT}"/>')
        most = max(f[column] for f in figures)
        for i, figure in enumerate(figures):
            y, width = TOP - 14 + i * ROW, figure[column] / most * PANEL
            if width:
                r = min(4, width)
                out.append(f'<path d="M{left} {y}h{width - r:.1f}q{r:.1f} 0 {r:.1f} {r:.1f}v{20 - 2 * r:.1f}q0 {r:.1f} -{r:.1f} {r:.1f}h-{width - r:.1f}z" fill="{MAIN if i == 0 else OTHER}"/>')
            out.append(f'<text x="{left + width + 8:.1f}" y="{y + 15}" font-size="13" fill="{INK}">{text(figure[column])}</text>')
            if number == 0:
                out.append(f'<text x="{left - 12}" y="{y + 15}" font-size="13" text-anchor="end" fill="{INK}"{" font-weight=" + chr(34) + "600" + chr(34) if i == 0 else ""}>{figure[0]}</text>')
    out.append("</svg>")
    (HERE / "chart.svg").write_text("\n".join(out) + "\n", newline="\n")


if __name__ == "__main__":
    main()
