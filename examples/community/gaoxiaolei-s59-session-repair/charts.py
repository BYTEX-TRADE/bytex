"""Static SVGs from checked CSVs. No third-party dependencies."""
import csv
from decimal import Decimal as D
from html import escape


def label(x, y, title, size=14, color="#213344", anchor="start"):
    return (f'<text x="{x}" y="{y}" font-size="{size}" fill="{color}" '
            f'text-anchor="{anchor}">{escape(str(title))}</text>')


def panel(title, caption, height, items):
    return "\n".join([
        f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 960 {height}" font-family="sans-serif">',
        f'<title>{escape(title)}</title>', '<rect width="100%" height="100%" fill="#f7fafc"/>',
        label(25, 34, title, 21), label(25, 60, caption, 14, "#486581"), *items, "</svg>", ""])


def heatmap(rows):
    groups = {}
    for row in rows:
        k = (round(float(row["drop_pct"])*10), int(row["closes"]), round(float(row["stop_pct"])*10))
        groups.setdefault(k, []).append(D(row["net"]))
    if len(groups) != 60 or any(len(g) != 4 for g in groups.values()):
        raise ValueError("Expect four years per grid cell")
    limit = max(1, max(abs(sum(g)/4) for g in groups.values()))
    cells = []
    for j, stop in enumerate([4, 6, 8]):
        x = 34 + j*311
        cells.append(label(x, 98, f"{stop/10:.1f}% stop   /   {stop/5:.1f}% target", 16))
        for depth in range(2, 6):
            y = 136 + (depth-2)*43
            cells.append(label(x, y+24, f"{depth/10:.1f}%"))
            for c in range(1, 6):
                px = x+44+(c-1)*50
                if depth == 2:
                    cells.append(label(px+24, 125, c, anchor="middle"))
                value = sum(groups[depth, c, stop])/4
                alpha = float(abs(value)/limit)
                fill = "#943b28" if value < 0 else "#09694d"
                cells.append(f'<rect x="{px}" y="{y}" width="48" height="40" rx="3" fill="{fill}" fill-opacity="{alpha:.4f}"/>')
                cells.append(label(px+24, y+25, f"{value:+.0f}", 13, "white" if alpha > .60 else "#102a43", "middle"))
    return panel("BTC  /  Mean annual net P&L in USDT, 2022–25",
                 "Rows show the drop from the open. Columns show required closes. Darker red means a larger loss.", 327, cells)


def bars(title, caption, names, columns):
    items = []
    scale = 290/max(1, max(abs(float(v)) for _, _, values in columns for v in values))
    step = 29*len(columns)+16
    for j, (desc, color, values) in enumerate(columns):
        items.append(label(30+306*j, 94, desc, 15, color))
        for i, v in enumerate(values):
            y = 120 + step*i + 29*j
            if j == 0:
                items.append(label(28, y+17, names[i], 15))
            w = float(v)*scale
            x = 515 + min(w, 0)
            items.append(f'<rect x="{x:.2f}" y="{y}" width="{abs(w):.2f}" height="20" rx="3" fill="{color}"/>')
            items.append(label(515+w+(7 if w >= 0 else -7), y+15, f"{float(v):+,.2f}", 14, color,
                               "start" if w >= 0 else "end"))
    items.append(f'<path d="M515 110v{step*len(names)-6}" stroke="#9fb3c8"/>')
    return panel(title, caption, 124+step*len(names), items)


def months(rows):
    peak = D(100000)
    closes, worst = [], []
    for stamp, amount in rows:
        m = int(stamp[5:7])
        if stamp[8:16] == "01T00:00":
            m = m-1 or 12
        if m > len(closes):
            closes.append(0)
            worst.append(D(0))
        balance = D(amount)
        peak = max(peak, balance)
        closes[m-1] = balance-100000
        worst[m-1] = max(worst[m-1], peak-balance)
    return closes, worst


def curves(paths):
    series = {}
    for year, path in paths.items():
        with path.open() as stream:
            reader = csv.reader(stream)
            next(reader)
            series[year] = months(reader)
    items = []
    for i, title in enumerate(["Month-end net P&L", "Worst drawdown in each month"]):
        left = 98+465*i
        items.append(label(left, 105, title, 17))
        for tick in range(0, 2001, 500):
            y = 154+tick/10
            items.append(label(left-9, y+4, tick if i else -tick, 12, anchor="end"))
            items.append(f'<path d="M{left} {y}h336" stroke="#d3e0ea"/>')
        for m in [0, 3, 6, 9, 12]:
            items.append(label(left+28*m, 380, ["Start", "Mar", "Jun", "Sep", "Dec"][m//3], 12, anchor="middle"))
        for j, (year, pair) in enumerate(series.items()):
            color = ["#15558a", "#75608e", "#19705f", "#bb431b", "#966906"][j]
            if not i:
                items.append(label(172+j*133, 416, year, 15, color))
            coords = " ".join(f"{left+28*m},{154+float(v)*(0.1 if i else -0.1):.2f}"
                              for m, v in enumerate([0]+pair[i]))
            items.append(f'<polyline fill="none" stroke="{color}" stroke-width="2.4" points="{coords}"/>')
    return panel("BTC  /  Fixed three-close rule, USDT",
                 "Each year starts with 100,000. Drawdowns use the running peak since January. 2026 ends in November.",
                 440, items)
