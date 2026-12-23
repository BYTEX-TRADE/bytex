#!/usr/bin/env python3
"""Independently verify the funding-spread reversal data and backtest result.

The checker deliberately does not trust the engine summary. It verifies the input
files against their manifests, replays the documented entry/exit state machine from
the CSV data, checks pair structure and position duration, recomputes funding
payments, and reconciles the ending balance from position PnL plus funding.
"""

import argparse
import bisect
import csv
import hashlib
import json
import sys
from collections import defaultdict
from datetime import datetime, timezone
from decimal import Decimal
from pathlib import Path

NANOS_PER_MS = 1_000_000
NANOS_PER_SECOND = 1_000_000_000


def fail(message: str) -> None:
    raise ValueError(message)


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()


def iso_ms(value: str) -> int:
    return int(datetime.fromisoformat(value.replace("Z", "+00:00")).timestamp() * 1000)


def ns_to_ms(value: int) -> int:
    return value // NANOS_PER_MS


def decimal_money(value: str) -> Decimal:
    return Decimal(value.split()[0])


def read_csv(path: Path):
    with path.open(newline="", encoding="ascii") as f:
        return list(csv.DictReader(f))


def load_dataset(directory: Path, symbol: str):
    manifest_path = directory / "manifest.json"
    if not manifest_path.exists():
        fail(f"missing manifest: {manifest_path}")
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))

    for name, expected in manifest["files"].items():
        path = directory / name
        if not path.exists():
            fail(f"missing data file: {path}")
        actual = sha256_file(path)
        if actual != expected:
            fail(f"SHA-256 mismatch for {path}: manifest {expected}, actual {actual}")

    bars_name = f"{symbol}-perp-4h-close-stamped.csv"
    funding_name = f"{symbol}-perp-funding.csv"
    bars = read_csv(directory / bars_name)
    funding = read_csv(directory / funding_name)
    if len(bars) != manifest["barRows"]:
        fail(f"{symbol}: manifest says {manifest['barRows']} bars, CSV has {len(bars)}")
    if len(funding) != manifest["fundingRows"]:
        fail(f"{symbol}: manifest says {manifest['fundingRows']} funding rows, CSV has {len(funding)}")

    bar_times = [iso_ms(row["timestamp"]) for row in bars]
    funding_times = [int(row["timestamp_ms"]) for row in funding]
    if any(b <= a for a, b in zip(bar_times, bar_times[1:])):
        fail(f"{symbol}: bar timestamps are not strictly increasing")
    if any(b <= a for a, b in zip(funding_times, funding_times[1:])):
        fail(f"{symbol}: funding timestamps are not strictly increasing")
    if sorted({row["interval_hours"] for row in funding}) != ["8"]:
        fail(f"{symbol}: expected every funding interval to be 8 hours")

    return {
        "manifest": manifest,
        "bars": bars,
        "funding": funding,
        "bar_times": bar_times,
        "funding_times": funding_times,
        "funding_rates": [Decimal(row["rate"]) for row in funding],
    }


def parse_latency_ms(value: str) -> int:
    # .NET TimeSpan JSON in this configuration uses hh:mm:ss.
    parts = value.split(":")
    if len(parts) != 3:
        fail(f"unsupported latency format {value!r}")
    hours, minutes, seconds = parts
    return int((int(hours) * 3600 + int(minutes) * 60 + Decimal(seconds)) * 1000)


def document_parameter(document, name):
    for parameter in document["parameters"]:
        if parameter["name"] == name:
            return Decimal(parameter["value"])
    fail(f"strategy document has no parameter {name}")


def replicate_signals(btc, eth, threshold_pct: Decimal, hold_bars: int, stop_pct: Decimal):
    """Replay the documented state machine on close-stamped primary bars.

    At a primary bar close the latest funding row with timestamp <= that close is
    visible. While flat, an extreme spread opens the pair. The time exit is triggered
    hold_bars primary bars after the entry signal bar; re-entry is impossible on
    that same close because the exit order is only placed then. Before that, the pair
    stop closes both legs when their combined adverse move, measured close to close,
    reaches stop_pct, and no new pair opens until hold_bars bars after the stop.
    """
    funding_times = btc["funding_times"]
    btc_rates = btc["funding_rates"]
    eth_rates = eth["funding_rates"]
    btc_closes = [Decimal(row["close"]) for row in btc["bars"]]
    eth_closes = [Decimal(row["close"]) for row in eth["bars"]]
    expected = []
    open_index = None
    blocked_until = -1

    for index, close_ms in enumerate(btc["bar_times"]):
        if open_index is not None:
            btc_move = (btc_closes[index] / btc_closes[open_index] - 1) * 100
            eth_move = (eth_closes[index] / eth_closes[open_index] - 1) * 100
            pair_move = eth_move - btc_move if expected[-1]["direction"] == "btc-short" else btc_move - eth_move
            stopped = index < open_index + hold_bars and -pair_move >= stop_pct
            if stopped or index == open_index + hold_bars:
                expected[-1].update(closed_ms=close_ms, stopped=stopped)
                open_index = None
                blocked_until = index + hold_bars if stopped else index
            continue

        if index <= blocked_until:
            continue

        funding_index = bisect.bisect_right(funding_times, close_ms) - 1
        if funding_index < 0:
            continue
        spread_pct = (btc_rates[funding_index] - eth_rates[funding_index]) * Decimal(100)
        if spread_pct >= threshold_pct:
            direction = "btc-short"
        elif spread_pct <= -threshold_pct:
            direction = "btc-long"
        else:
            continue
        open_index = index
        expected.append({"opened_ms": close_ms, "direction": direction})

    return expected


def main() -> int:
    script_dir = Path(__file__).resolve().parent
    strategy_dir = script_dir.parent
    parser = argparse.ArgumentParser()
    parser.add_argument("--strategy-dir", type=Path, default=strategy_dir)
    parser.add_argument("--result", type=Path, default=strategy_dir / "result.json")
    parser.add_argument("--backtest", type=Path, default=strategy_dir / "backtest.json")
    parser.add_argument("--document", type=Path, default=strategy_dir / "strategy.json")
    parser.add_argument("--pair-stop-pct", type=Decimal, help="override for a run made with a different pairStopPct")
    args = parser.parse_args()

    root = args.strategy_dir
    btc = load_dataset(root / "data" / "btcusdt", "btcusdt")
    eth = load_dataset(root / "data" / "ethusdt", "ethusdt")
    print("PASS data hashes, row counts, ordering, and 8h funding intervals")

    if btc["bar_times"] != eth["bar_times"]:
        fail("BTC and ETH 4h bar close timestamps do not align exactly")
    if btc["funding_times"] != eth["funding_times"]:
        fail("BTC and ETH funding timestamps do not align exactly")
    print(f"PASS aligned inputs: {len(btc['bar_times'])} bars and {len(btc['funding_times'])} funding rows per instrument")

    document = json.loads(args.document.read_text(encoding="utf-8"))
    backtest = json.loads(args.backtest.read_text(encoding="utf-8"))
    result = json.loads(args.result.read_text(encoding="utf-8"))
    threshold = document_parameter(document, "entrySpreadPct")
    hold_bars = int(document_parameter(document, "holdBars"))
    stop_pct = args.pair_stop_pct or document_parameter(document, "pairStopPct")
    latency_ms = parse_latency_ms(backtest["venues"][0].get("latency", "00:00:00"))

    if result.get("faultedStrategies"):
        fail(f"faulted strategies present: {result['faultedStrategies']}")
    if result.get("liquidations"):
        fail(f"liquidations present: {len(result['liquidations'])}")
    positions = result["positions"]
    orders = result["orders"]
    fills = result["fills"]
    if not positions:
        fail("result contains no positions")
    if len(orders) != len(positions) * 2:
        fail(f"expected exactly one entry and one exit order per leg: {len(positions) * 2}, got {len(orders)}")
    if len(fills) != len(orders):
        fail(f"expected every order to fill once: {len(orders)} orders, {len(fills)} fills")
    if any(order["status"] != "filled" for order in orders):
        fail("not every order status is filled")
    if any(position["side"] != "flat" for position in positions):
        fail("not every position is closed flat")
    print(f"PASS order lifecycle: {len(orders)} filled orders, {len(positions)} closed legs, no liquidations or faults")

    groups = defaultdict(list)
    for position in positions:
        groups[position["tsOpened"]].append(position)
    pair_count = 0
    notional_ratios = []
    actual_signals = []
    for opened_ns, legs in groups.items():
        if len(legs) != 2:
            fail(f"entry group at {opened_ns} has {len(legs)} legs rather than 2")
        btc_leg = next((x for x in legs if "BTCUSDT-PERP" in x["marketKey"]), None)
        eth_leg = next((x for x in legs if "ETHUSDT-PERP" in x["marketKey"]), None)
        if btc_leg is None or eth_leg is None:
            fail(f"entry group at {opened_ns} is not one BTC leg and one ETH leg")
        if {btc_leg["entrySide"], eth_leg["entrySide"]} != {"long", "short"}:
            fail(f"entry group at {opened_ns} is not market-relative: {btc_leg['entrySide']}/{eth_leg['entrySide']}")
        if btc_leg["tsClosed"] != eth_leg["tsClosed"]:
            fail(f"legs opened at {opened_ns} close at different times")
        stopped = btc_leg["exitReason"] == "close"
        if stopped != (eth_leg["exitReason"] == "close"):
            fail(f"legs opened at {opened_ns} have different exit reasons")

        btc_notional = Decimal(btc_leg["peakQuantity"]) * Decimal(str(btc_leg["avgPxOpen"]))
        eth_notional = Decimal(eth_leg["peakQuantity"]) * Decimal(str(eth_leg["avgPxOpen"]))
        ratio = btc_notional / eth_notional
        notional_ratios.append(ratio)
        if not (Decimal("0.95") <= ratio <= Decimal("1.05")):
            fail(f"pair opened at {opened_ns} has imbalanced entry notional ratio {ratio}")

        decision_ms = ns_to_ms(opened_ns) - latency_ms
        actual_signals.append(
            {
                "opened_ms": decision_ms,
                "direction": "btc-" + btc_leg["entrySide"],
                "closed_ms": ns_to_ms(btc_leg["tsClosed"]) - latency_ms,
                "stopped": stopped,
            }
        )
        pair_count += 1

    actual_signals.sort(key=lambda pair: pair["opened_ms"])
    expected_signals = replicate_signals(btc, eth, threshold, hold_bars, stop_pct)
    if actual_signals != expected_signals:
        fail(
            "independent signal replay differs from the engine result: "
            f"{len(expected_signals)} expected vs {len(actual_signals)} actual; "
            f"first mismatch at {next((i for i, x in enumerate(zip(expected_signals, actual_signals)) if x[0] != x[1]), 'count')}"
        )
    print(
        f"PASS pair structure and independent signal replay: {pair_count} pairs "
        f"({sum(pair['stopped'] for pair in actual_signals)} stopped), exact entry and exit times and directions, "
        f"entry-notional ratio {min(notional_ratios):.4f}..{max(notional_ratios):.4f}"
    )

    leg_error_max = Decimal(0)
    for position in positions:
        leg_fills = [
            fill
            for fill in fills
            if fill["marketKey"] == position["marketKey"] and fill["eventTime"] in (position["tsOpened"], position["tsClosed"])
        ]
        if len(leg_fills) != 2:
            fail(f"position {position['positionId']} does not have exactly one entry fill and one exit fill")
        quantity = Decimal(position["peakQuantity"])
        gross = quantity * (Decimal(str(position["avgPxClose"])) - Decimal(str(position["avgPxOpen"])))
        if position["entrySide"] == "short":
            gross = -gross
        commissions = sum(decimal_money(fill["commission"]) for fill in leg_fills)
        independent_net = gross - commissions
        reported_net = decimal_money(position["realizedPnl"])
        leg_error_max = max(leg_error_max, abs(independent_net - reported_net))
    if leg_error_max > Decimal("0.000001"):
        fail(f"independent leg PnL error exceeds tolerance: {leg_error_max}")
    print(f"PASS independent leg PnL: gross price movement less entry/exit commissions matches exactly within {leg_error_max}")

    funding_error_max = Decimal(0)
    for payment in result["funding"]:
        quantity = Decimal(str(payment["quantity"]))
        sign = Decimal(-1) if quantity > 0 else Decimal(1)
        expected_payment = abs(quantity) * Decimal(str(payment["price"])) * Decimal(str(payment["rate"])) * sign
        funding_error_max = max(funding_error_max, abs(expected_payment - Decimal(str(payment["amount"]))))
    if funding_error_max > Decimal("0.000001"):
        fail(f"funding payment formula error exceeds tolerance: {funding_error_max}")

    currency_rows = result["currencies"]
    if len(currency_rows) != 1 or currency_rows[0]["currency"] != "USDT":
        fail(f"expected exactly one USDT currency result, got {currency_rows}")
    currency = currency_rows[0]
    position_pnl = sum(decimal_money(position["realizedPnl"]) for position in positions)
    funding_pnl = sum(Decimal(str(payment["amount"])) for payment in result["funding"])
    balance_change = Decimal(str(currency["endingBalance"])) - Decimal(str(currency["startingBalance"]))
    if position_pnl + funding_pnl != balance_change:
        fail(f"balance identity failed: position PnL {position_pnl} + funding {funding_pnl} != balance change {balance_change}")
    print(
        f"PASS accounting reconciliation: position PnL {position_pnl} USDT + funding {funding_pnl} USDT "
        f"= balance change {balance_change} USDT; funding formula error <= {funding_error_max}"
    )

    print(
        "VERIFY RESULT PASS: "
        f"end {Decimal(str(currency['endingBalance'])):.2f} USDT, "
        f"total PnL {Decimal(str(currency['totalPnl'])):.2f} USDT, "
        f"max drawdown {Decimal(str(currency['maxDrawdownPercent'])):.2f}%, "
        f"profit factor {Decimal(str(currency['profitFactor'])):.2f}"
    )
    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except Exception as exc:
        print(f"VERIFY RESULT FAIL: {exc}", file=sys.stderr)
        raise SystemExit(1)
