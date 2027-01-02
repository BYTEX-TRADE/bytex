"""Prints the expected numbers used by TrixTests.cs. Standard library only, except for the last command.

    python tests/Bytex.Indicators.Tests/Support/trix_reference.py
    python tests/Bytex.Indicators.Tests/Support/trix_reference.py BTCUSDT 1h
    python tests/Bytex.Indicators.Tests/Support/trix_reference.py talib

The first prints exact fractions, so nothing is rounded before it is printed. Its prices are read
from Series.cs, the series the other indicator tests use. The second downloads public Binance
candles and counts how often a TRIX that starts late has the wrong sign on them, from every start.
The third prints what the TA-Lib library itself gives, and needs `pip install TA-Lib`. No test runs this file.
"""
import json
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


def simple_start(prices, period):
    """Changes of the third average when each average starts from a simple mean, as in TA-Lib. First on input 3N - 1."""
    values = prices
    for _ in range(3):
        result = [sum(values[:period]) / period]
        for value in values[period:]:
            result.append(result[-1] + 2 / (period + 1) * (value - result[-1]))
        values = result
    return [b - a for a, b in zip(values, values[1:])]


def wrong_way_simple(period, inputs):
    """The same chance as wrong_way, for a TRIX that starts from simple means."""
    full = moves(period, 12 * period + 20)
    # One price step at a time: what does a step of 1 that happened j inputs ago do to the last change?
    late = [simple_start([0.0] * (inputs - 1 - j) + [1.0] * (j + 1), period)[-1] for j in range(inputs - 1)]
    shared = sum(a * b for a, b in zip(late, full))
    return 100 * acos(shared / sqrt(sum(a * a for a in late) * sum(b * b for b in full))) / pi


def on_a_market(symbol, interval, period=15):
    """The same question asked of real closes: a fresh TRIX from every possible start against the full history."""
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

    full, length, first = signs(closes), 4 * period, 3 * period - 1
    starts = range(20 * period, len(closes) - length)
    counts = (period + 1, 2 * period, first, 3 * period, length)
    wrong, simple = dict.fromkeys(counts, 0), dict.fromkeys((first, 3 * period, length), 0)
    for start in starts:
        prices = closes[start:start + length]
        late, mean = signs(prices), simple_start(prices, period)
        for n in counts:
            wrong[n] += late[n - 1] != full[start + n - 1]
        for n in simple:
            simple[n] += (mean[n - first] > 0) != full[start + n - 1]

    print(f"{symbol} {interval}, {len(closes)} closes, {len(starts)} starts")
    for n in counts:
        other = f"; started from simple means {100 * simple[n] / len(starts):.1f}%" if n in simple else ""
        print(f"{n}: {100 * wrong[n] / len(starts):.1f}% wrong, {wrong_way(period, n):.1f}% expected{other}")


def from_ta_lib():
    """TRIX from the TA-Lib library on a made-up series of 400 prices, which TrixTests.cs builds with the same formula."""
    import numpy
    import talib
    prices = [100 + (7 * i * i + 13 * i) % 97 * 0.25 + i % 50 * 0.5 for i in range(400)]
    print("TA-Lib", talib.__version__)
    for period in (5, 15):
        theirs = talib.TRIX(numpy.array(prices), period)
        ours = [0.0] * period + [float(value) for value in trix([Fraction(p) for p in prices], period)]
        apart = [abs(a - b) for a, b in zip(theirs, ours)]
        first = next(i for i, value in enumerate(theirs) if value == value)
        same = next(n for n in range(first, 400) if max(apart[n:]) < 1e-10)
        print(f"TRIX({period}): first value on input {first + 1}, {apart[first]:.4f} from this one; the same within 1e-10 from input {same + 1}")
        print("inputs 250, 300, 350, 400:", " ".join(f"{theirs[n - 1]:.13f}" for n in (250, 300, 350, 400)))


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

    print("\nwrong way on input 3N - 1, where a TRIX started from simple means gives its first reading: this one, that one")
    for period in (5, 9, 14, 15, 30):
        print(f"{period}: {wrong_way(period, 3 * period - 1):.1f}%  {wrong_way_simple(period, 3 * period - 1):.1f}%")


if __name__ == "__main__":
    on_a_market(*sys.argv[1:3]) if len(sys.argv) == 3 else from_ta_lib() if sys.argv[1:] == ["talib"] else main()
