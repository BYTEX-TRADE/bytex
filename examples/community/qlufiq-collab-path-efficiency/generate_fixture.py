#!/usr/bin/env python3
"""Generate deterministic OHLCV for a simulated spot market, without external data."""

import argparse
import csv
import hashlib
import json
import random
from datetime import datetime, timedelta, timezone
from pathlib import Path


MARKET = "bx-market:v2/SIM/BTCUSDT"
SERIES = "bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider"
FIXTURES = {
    "development": (197103, datetime(2024, 9, 1, tzinfo=timezone.utc)),
    "holdout": (602533, datetime(2025, 1, 1, tzinfo=timezone.utc)),
}
REGIMES = ("bull", "chop", "bear", "shock_recovery")
BARS_PER_REGIME = 720
START_CENTS = 5_000_000
GAPS_BPS = {90: -260, 247: 220, 414: -380, 600: 260}


def uniform_int(rng, minimum, maximum):
    """Use Random.random's portable seeded sequence; bounds are inclusive."""
    numerator, denominator = rng.random().as_integer_ratio()
    return minimum + numerator * (maximum - minimum + 1) // denominator


def price_after(cents, change_bps):
    return max(1, (cents * (10_000 + change_bps) + 5_000) // 10_000)


def price_text(cents):
    return f"{cents // 100}.{cents % 100:02}"


def write_fixture(fixture, output):
    seed, start = FIXTURES[fixture]
    rng = random.Random(seed)
    output.mkdir(parents=True, exist_ok=True)
    bars_path = output / "bars.csv"
    previous = START_CENTS
    with bars_path.open("w", encoding="utf-8", newline="") as stream:
        writer = csv.writer(stream, lineterminator="\n")
        writer.writerow(("timestamp", "open", "high", "low", "close", "volume"))
        for regime_index, regime in enumerate(REGIMES):
            anchor = previous
            for index in range(BARS_PER_REGIME):
                gap = 0
                if regime == "bull":
                    delta = 5 + uniform_int(rng, -22, 22)
                    wick_limit = 23
                elif regime == "chop":
                    reversion = max(-28, min(28, 1_000 * (anchor - previous) // anchor))
                    delta = reversion + uniform_int(rng, -31, 31)
                    wick_limit = 32
                elif regime == "bear":
                    delta = -5 + uniform_int(rng, -26, 26)
                    wick_limit = 29
                else:
                    gap = GAPS_BPS.get(index, 0)
                    delta = 3 + uniform_int(rng, -77, 77)
                    wick_limit = 106

                opened = price_after(previous, gap)
                closed = price_after(opened, delta)
                high = price_after(max(opened, closed), uniform_int(rng, 1, wick_limit))
                low = price_after(min(opened, closed), -uniform_int(rng, 1, wick_limit))
                volume = uniform_int(rng, 20, 95) + abs(delta) // 3 + abs(gap) // 5
                hour = regime_index * BARS_PER_REGIME + index + 1
                time = (start + timedelta(hours=hour)).strftime("%Y-%m-%dT%H:%M:%SZ")
                writer.writerow((
                    time, price_text(opened), price_text(high), price_text(low), price_text(closed), volume,
                ))
                previous = closed

    instrument = {
        "kind": "CurrencyPair", "id": MARKET, "rawSymbol": "BTCUSDT",
        "assetClass": "crypto", "instrumentClass": "spot",
        "baseCurrency": "BTC", "quoteCurrency": "USDT",
        "pricePrecision": 2, "sizePrecision": 5, "priceIncrement": "0.01", "sizeIncrement": "0.00001",
        "minQuantity": "0.00001", "minNotional": "10 USDT", "makerFee": 0.001, "takerFee": 0.001,
    }
    instrument_path = output / "instrument.json"
    instrument_path.write_text(json.dumps(instrument, indent=2) + "\n", encoding="utf-8", newline="\n")
    manifest = {
        "fixture": fixture, "seed": seed, "market": MARKET, "candleSeries": SERIES,
        "origin": "Synthetic, no vendor or exchange data",
        "openStartUtc": start.isoformat(), "firstCloseUtc": (start + timedelta(hours=1)).isoformat(),
        "lastCloseUtc": (start + timedelta(hours=hour)).isoformat(), "rows": hour,
        "barsPerRegime": BARS_PER_REGIME, "regimes": REGIMES,
        "barsSha256": hashlib.sha256(bars_path.read_bytes()).hexdigest(),
        "instrumentSha256": hashlib.sha256(instrument_path.read_bytes()).hexdigest(),
    }
    (output / "manifest.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8", newline="\n")
    print(f"{fixture}: {hour} synthetic bars; SHA-256 {manifest['barsSha256']}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--fixture", choices=FIXTURES, default="holdout")
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    write_fixture(args.fixture, args.output)


if __name__ == "__main__":
    main()
