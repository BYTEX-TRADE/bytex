"""Prints the expected numbers used by TrixTests.cs. Standard library only.

    python tests/Bytex.Indicators.Tests/Support/trix_reference.py
    python tests/Bytex.Indicators.Tests/Support/trix_reference.py BTCUSDT 1h

The first prints exact fractions, so nothing is rounded before it is printed. Its prices are read
from Series.cs, the series the other indicator tests use. The second downloads public Binance
candles and counts how often a TRIX that starts late has the wrong sign on them. No test runs it.
"""
import json
import random
import re
import sys
import urllib.request
from decimal import Decimal, localcontext
from fractions import Fraction
from math import acos, pi, sqrt
from pathlib import Path


def ema(values, period):
    alpha = Fraction(2, period + 1)
    result = [Fraction(values[0])]
    for value in values[1:]:
        result.append(alpha * value + (1 - alpha) * result[-1])
    return result


def third_ema(prices, period):
    return ema(ema(ema(prices, period), period), period)


def trix(prices, period):
    """Defined from input period + 1, which is index `period`."""
    e3 = third_ema(prices, period)
    return [(e3[i] - e3[i - 1]) / e3[i - 1] * 100 for i in range(period, len(prices))]


def text(value, places=24):
    with localcontext() as context:
        context.prec = 60
        return str((Decimal(value.numerator) / value.denominator).quantize(Decimal(1).scaleb(-places)))


def moves(period, count):
    """How much the third EMA moves now for a price step of 1 that happened j inputs ago."""
    e3 = third_ema([0] + [1] * count, period)
    return [float(b - a) for a, b in zip(e3, e3[1:])]


def wrong_way(period, inputs):
    """Chance, in percent, that TRIX after `inputs` prices has another sign than TRIX with full history.

    Price steps are taken as independent, with equal spread and no trend. The steps before the
    start are the only thing the two readings do not share, so they correlate by sqrt(seen / all).
    """
    squares = [m * m for m in moves(period, 12 * period + 20)]
    return 100 * acos(min(1.0, sqrt(sum(squares[:inputs - 1]) / sum(squares)))) / pi


def on_a_market(symbol, interval, period=15, starts=1000):
    """The same question asked of real closes: 1,000 random starts against the full history."""
    closes, end = [], ""
    while len(closes) < 12000:
        url = f"https://data-api.binance.vision/api/v3/klines?symbol={symbol}&interval={interval}&limit=1000{end}"
        page = json.load(urllib.request.urlopen(url, timeout=30))
        if not page:
            break
        closes = [float(row[4]) for row in page] + closes
        end = f"&endTime={page[0][0] - 1}"

    def signs(prices):
        """True where the third average rises. Floats are enough to tell up from down."""
        alpha, e1, e2, e3, result = 2 / (period + 1), prices[0], prices[0], prices[0], []
        for price in prices:
            before = e3
            e1 += alpha * (price - e1)
            e2 += alpha * (e1 - e2)
            e3 += alpha * (e2 - e3)
            result.append(e3 > before)
        return result

    full, pick = signs(closes), random.Random(1)
    chosen = [pick.randrange(20 * period, len(closes) - 4 * period) for _ in range(starts)]
    late = [(start, signs(closes[start:start + 4 * period])) for start in chosen]
    print(f"{symbol} {interval}, {len(closes)} closes, {starts} random starts")
    for n in (period + 1, 2 * period, 3 * period, 4 * period):
        wrong = sum(reading[n - 1] != full[start + n - 1] for start, reading in late)
        print(f"{n}: {100 * wrong / starts:.1f}% wrong, {wrong_way(period, n):.1f}% expected")


def main():
    source = (Path(__file__).parent / "Series.cs").read_text(encoding="utf-8")
    rows = re.findall(r"^\s*new\(([\d.]+)m, ([\d.]+)m, ([\d.]+)m, ([\d.]+)m, ([\d.]+)m\),", source, re.M)
    closes = [Fraction(row[3]) for row in rows]
    print(f"{len(closes)} closes")
    for period in (5, 15):
        print(f"\nTRIX({period}) from input {period + 1}")
        print(" ".join(text(value) for value in trix(closes, period)))

    print("\nstarter issue, period 3, seven closes of 8 then 16:", trix([8] * 7 + [16], 3)[-1])

    print("\nTRIX(15): prices seen, weight of the first price, reading when every price is 1% higher, wrong way")
    rising = third_ema([Fraction(101, 100) ** i for i in range(60)], 15)
    first = third_ema([1] + [0] * 59, 15)
    for n in (16, 30, 45, 60):
        reading = (rising[n - 1] / rising[n - 2] - 1) * 100
        print(f"{n}: {float(first[n - 1]):.1%}  {float(reading):.2f}  {wrong_way(15, n):.1f}%")

    print("\nwrong way at the first reading, and after 4 x period prices")
    for period in (5, 9, 14, 15, 30, 50):
        print(f"{period}: {wrong_way(period, period + 1):.1f}%  {wrong_way(period, 4 * period):.1f}%")


if __name__ == "__main__":
    on_a_market(*sys.argv[1:3]) if len(sys.argv) == 3 else main()
