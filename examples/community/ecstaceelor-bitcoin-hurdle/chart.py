"""Draws chart.svg: what 1 BTC became, day by day, under the rule and without it.

    python chart.py <work-directory>
"""
import datetime
import json
import pathlib
import sys
from decimal import Decimal

sys.dont_write_bytecode = True
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from check import Replay, load_prices  # noqa: E402

HERE = pathlib.Path(__file__).resolve().parent
RUNS = [("altcoin-holder.json", "Altcoin holder", "#f47230"), ("backtest.json", "Bitcoin Hurdle", "#257de0")]
WIDTH, HEIGHT, LEFT, RIGHT, TOP, BOTTOM = 860, 420, 48, 16, 84, 32
INK, SOFT, GRID, SURFACE = "#191919", "#666666", "#e6e6e6", "#ffffff"
FONT = 'font-family="system-ui, -apple-system, Segoe UI, Helvetica, Arial, sans-serif"'


def curve(work, name, prices):
    config = json.loads((HERE / name).read_text())
    result = json.loads((work / "reports" / config["engine"]["runId"] / "result.json").read_text(), parse_float=Decimal)
    run = Replay(config, result, prices)
    run.run(result["backtestStart"] // 10**9, result["backtestEnd"] // 10**9)
    return [(t, float(value)) for t, value, _ in run.curve if t >= FIRST]


def seconds(year):
    return int(datetime.datetime(year, 1, 1, tzinfo=datetime.timezone.utc).timestamp())


FIRST = seconds(2019)


def main(work):
    config = json.loads((HERE / "backtest.json").read_text())
    prices = load_prices(work, sorted({d["candleSeries"].split("/")[2] for d in config["data"]}))
    curves = [(label, color, curve(work, name, prices)) for name, label, color in RUNS]
    last = max(points[-1][0] for _, _, points in curves)
    top = max(v for _, _, points in curves for _, v in points)
    ceiling = 0.5 * (int(top / 0.5) + 1)
    x = lambda t: LEFT + (t - FIRST) / (last - FIRST) * (WIDTH - LEFT - RIGHT)
    y = lambda v: HEIGHT - BOTTOM - v / ceiling * (HEIGHT - TOP - BOTTOM)

    out = [
        f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {WIDTH} {HEIGHT}" role="img" {FONT}>',
        "<title>What 1 BTC became from 2019 to November 2026, with the rule and without it</title>",
        f'<rect width="{WIDTH}" height="{HEIGHT}" fill="{SURFACE}"/>',
        f'<text x="{LEFT}" y="26" font-size="16" font-weight="600" fill="{INK}">What 1 BTC became, in BTC</text>',
    ]
    at = LEFT
    for label, color, points in reversed(curves):
        text = f"{label}, ends at {points[-1][1]:.2f}"
        out.append(f'<line x1="{at}" y1="49" x2="{at + 18}" y2="49" stroke="{color}" stroke-width="2"/>')
        out.append(f'<text x="{at + 24}" y="53" font-size="13" fill="{INK}">{text}</text>')
        at += 24 + 7 * len(text) + 24
    for i in range(int(ceiling / 0.5) + 1):
        v = i * 0.5
        if v != 1:
            out.append(f'<line x1="{LEFT}" y1="{y(v):.1f}" x2="{WIDTH - RIGHT}" y2="{y(v):.1f}" stroke="{GRID}"/>')
        out.append(f'<text x="{LEFT - 8}" y="{y(v) + 4:.1f}" font-size="12" text-anchor="end" fill="{SOFT}">{v:.1f}</text>')
    for year in range(2019, 2027):
        middle = (x(seconds(year)) + x(min(seconds(year + 1), last))) / 2
        out.append(f'<text x="{middle:.1f}" y="{HEIGHT - 10}" font-size="12" text-anchor="middle" fill="{SOFT}">{year}</text>')
    out.append(f'<line x1="{LEFT}" y1="{y(1):.1f}" x2="{WIDTH - RIGHT}" y2="{y(1):.1f}" stroke="{SOFT}" stroke-width="1.5" stroke-dasharray="6 4"/>')
    for _, color, points in curves:
        path = "M" + "L".join(f"{x(t):.1f} {y(v):.1f}" for t, v in points)
        out.append(f'<path d="{path}" fill="none" stroke="{color}" stroke-width="2" stroke-linejoin="round" stroke-linecap="round"/>')
    out.append(f'<text x="{WIDTH - RIGHT}" y="{y(1) - 7:.1f}" font-size="12" text-anchor="end" fill="{SOFT}" stroke="{SURFACE}" stroke-width="3" paint-order="stroke">Keeping 1 BTC</text>')
    out.append("</svg>")
    (HERE / "chart.svg").write_text("\n".join(out) + "\n", newline="\n")


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit(__doc__)
    main(pathlib.Path(sys.argv[1]))
