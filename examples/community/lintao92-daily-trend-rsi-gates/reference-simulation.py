#!/usr/bin/env python3
"""
Independent reference simulation for strategy.json (NOT a Bytex engine run).

Purpose: show the rules trade sensibly on real daily BTCUSDT data before the
engine result.json exists, and produce the CSV a reviewer imports into a
Bytex catalog. Differences from the engine run, stated plainly:
- Signals at close t execute at close t+1 (engine: bar-close evaluation,
  simulated-venue fill model on the bar path).
- Costs: 0.10% fee + 0.05% slippage per side (engine: instrument fee model).
- ATR stop fills at the stop price if the day's low touches it; gaps through
  the stop are not modelled (engine walks the bar path).
- The 2% daily realised-loss gate is not modelled: on daily bars the 5-bar
  cooldown after a losing close is the binding gate. It is in the graph for
  intraday/live reuse.
Data: Binance public market-data mirror (data-api.binance.vision), daily
klines, no API key, no account. Public data access is not a claim that the
venue is available to any particular resident; check venue eligibility/KYC
separately before any real-money step. This script places no orders.
"""
from __future__ import annotations

import argparse
import csv
import json
import math
import statistics
import urllib.request
from datetime import datetime, timezone
from pathlib import Path

HERE = Path(__file__).resolve().parent
START_MS = int(datetime(2021, 1, 1, tzinfo=timezone.utc).timestamp() * 1000)


def fetch_daily() -> list[dict]:
    bars: dict[int, dict] = {}
    start = START_MS
    while True:
        url = ("https://data-api.binance.vision/api/v3/klines"
               f"?symbol=BTCUSDT&interval=1d&limit=1000&startTime={start}")
        req = urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0"})
        with urllib.request.urlopen(req, timeout=30) as r:
            rows = json.loads(r.read().decode("utf-8"))
        if not rows:
            break
        for row in rows:
            bars[row[0]] = {
                "ts_ms": row[0],
                "date": datetime.fromtimestamp(row[0] / 1000, tz=timezone.utc).strftime("%Y-%m-%d"),
                "open": float(row[1]), "high": float(row[2]),
                "low": float(row[3]), "close": float(row[4]),
                "volume": float(row[5]),
            }
        if len(rows) < 1000:
            break
        start = rows[-1][0] + 86_400_000
    out = [bars[k] for k in sorted(bars)]
    # Drop the still-forming current UTC day.
    today = datetime.now(timezone.utc).strftime("%Y-%m-%d")
    return [b for b in out if b["date"] < today]


def sma(values: list[float], n: int) -> list[float | None]:
    out: list[float | None] = [None] * len(values)
    s = 0.0
    for i, v in enumerate(values):
        s += v
        if i >= n:
            s -= values[i - n]
        if i >= n - 1:
            out[i] = s / n
    return out


def rsi(values: list[float], n: int = 14) -> list[float | None]:
    out: list[float | None] = [None] * len(values)
    if len(values) <= n:
        return out
    gains = losses = 0.0
    for i in range(1, n + 1):
        d = values[i] - values[i - 1]
        gains += max(d, 0.0)
        losses += max(-d, 0.0)
    avg_g, avg_l = gains / n, losses / n
    out[n] = 100.0 if avg_l == 0 else 100 - 100 / (1 + avg_g / avg_l)
    for i in range(n + 1, len(values)):
        d = values[i] - values[i - 1]
        avg_g = (avg_g * (n - 1) + max(d, 0.0)) / n
        avg_l = (avg_l * (n - 1) + max(-d, 0.0)) / n
        out[i] = 100.0 if avg_l == 0 else 100 - 100 / (1 + avg_g / avg_l)
    return out


def atr(bars: list[dict], n: int = 14) -> list[float | None]:
    out: list[float | None] = [None] * len(bars)
    trs = []
    for i, b in enumerate(bars):
        if i == 0:
            trs.append(b["high"] - b["low"])
        else:
            pc = bars[i - 1]["close"]
            trs.append(max(b["high"] - b["low"], abs(b["high"] - pc), abs(b["low"] - pc)))
    if len(trs) <= n:
        return out
    a = sum(trs[1:n + 1]) / n
    out[n] = a
    for i in range(n + 1, len(bars)):
        a = (a * (n - 1) + trs[i]) / n
        out[i] = a
    return out


def simulate(bars: list[dict]) -> dict:
    closes = [b["close"] for b in bars]
    fast, slow, r, a = sma(closes, 20), sma(closes, 50), rsi(closes), atr(bars)
    cost = 0.0015  # 0.10% fee + 0.05% slippage, per side
    cash, qty = 100_000.0, 0.0
    entry_price = entry_cost = stop = None
    entry_date = None
    hold = 0
    cooldown_until = -1
    trades, equity = [], []
    pending = None  # "buy" | "sell" decided at close t, executed close t+1

    for i, b in enumerate(bars):
        # Execute yesterday's decision at today's close.
        if pending == "buy" and qty == 0:
            spend = 0.40 * cash
            qty = spend * (1 - cost) / b["close"]
            cash -= spend
            entry_price, entry_cost, entry_date = b["close"], spend, b["date"]
            stop = b["close"] - 2.5 * a[i] if a[i] else None
        elif pending == "sell" and qty > 0:
            proceeds = qty * b["close"] * (1 - cost)
            pnl = proceeds - entry_cost
            trades.append({"entry_date": entry_date, "exit_date": b["date"],
                           "entry": round(entry_price, 2), "exit": round(b["close"], 2),
                           "reason": "trend_or_rsi", "pnl_usdt": round(pnl, 2)})
            cash += proceeds
            qty = 0.0
            if pnl < 0:
                cooldown_until = i + 5
        pending = None

        # Intraday stop check (approximate: fills at the stop price).
        if qty > 0 and stop is not None and b["low"] <= stop:
            proceeds = qty * stop * (1 - cost)
            pnl = proceeds - entry_cost
            trades.append({"entry_date": entry_date, "exit_date": b["date"],
                           "entry": round(entry_price, 2), "exit": round(stop, 2),
                           "reason": "atr_stop", "pnl_usdt": round(pnl, 2)})
            cash += proceeds
            qty = 0.0
            if pnl < 0:
                cooldown_until = i + 5

        equity.append(cash + qty * b["close"])

        if fast[i] is None or slow[i] is None or r[i] is None:
            continue
        regime = fast[i] > slow[i] and closes[i] > slow[i] and r[i] < 70
        hold = hold + 1 if regime else 0
        if qty == 0 and hold >= 3 and i > cooldown_until:
            pending = "buy"
        elif qty > 0 and (fast[i] < slow[i] or r[i] > 80):
            pending = "sell"

    daily = [equity[i] / equity[i - 1] - 1 for i in range(1, len(equity))]
    peak, max_dd = equity[0], 0.0
    for e in equity:
        peak = max(peak, e)
        max_dd = min(max_dd, e / peak - 1)
    wins = [t for t in trades if t["pnl_usdt"] > 0]
    losses = [t for t in trades if t["pnl_usdt"] <= 0]
    cut = int(len(equity) * 0.7)
    return {
        "kind": "independent reference simulation - NOT a Bytex engine result",
        "generated_at": datetime.now(timezone.utc).isoformat(),
        "data": {"source": "data-api.binance.vision public klines, BTCUSDT 1d",
                 "from": bars[0]["date"], "to": bars[-1]["date"], "bars": len(bars)},
        "assumptions": {"start_usdt": 100000, "size_pct_of_cash": 40,
                        "cost_per_side_pct": 0.15, "execution": "signal close t -> close t+1",
                        "stop": "entry - 2.5*ATR14, fills at stop if low touches it",
                        "cooldown_bars_after_losing_close": 5,
                        "daily_loss_gate_modelled": False},
        "result": {
            "final_equity_usdt": round(equity[-1], 2),
            "total_return_pct": round((equity[-1] / 100_000 - 1) * 100, 2),
            "max_drawdown_pct": round(max_dd * 100, 2),
            "sharpe_daily_annualised": round(
                statistics.mean(daily) / statistics.pstdev(daily) * math.sqrt(365), 2)
            if statistics.pstdev(daily) > 0 else None,
            "closed_trades": len(trades),
            "win_rate_pct": round(len(wins) / len(trades) * 100, 1) if trades else None,
            "profit_factor": round(sum(t["pnl_usdt"] for t in wins) /
                                   abs(sum(t["pnl_usdt"] for t in losses)), 2)
            if losses and sum(t["pnl_usdt"] for t in losses) != 0 else None,
            "open_position_at_end": qty > 0,
            "exit_reasons": {reason: sum(1 for t in trades if t["reason"] == reason)
                             for reason in ("trend_or_rsi", "atr_stop")},
        },
        "benchmark_buy_hold_btc": {
            "total_return_pct": round((closes[-1] / closes[0] - 1) * 100, 2)},
        "out_of_sample_last_30pct": {
            "from": bars[cut]["date"],
            "strategy_return_pct": round((equity[-1] / equity[cut] - 1) * 100, 2),
            "buy_hold_return_pct": round((closes[-1] / closes[cut] - 1) * 100, 2)},
        "trades": trades,
        "warnings": [
            "Reference simulation only; the Bytex engine result.json is the "
            "submission evidence and will differ (fill model, fees, bar path).",
            "Parameters were fixed from a paper ETF bot before this run, but "
            "the strategy family was chosen with hindsight. Backtest != future.",
        ],
    }


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--write-csv", default=None,
                    help="also write daily bars CSV for bytex catalog import-csv")
    args = ap.parse_args()
    bars = fetch_daily()
    print(f"{len(bars)} daily bars {bars[0]['date']} -> {bars[-1]['date']}")
    if args.write_csv:
        with open(args.write_csv, "w", newline="", encoding="utf-8") as f:
            wr = csv.writer(f)
            wr.writerow(["timestamp", "open", "high", "low", "close", "volume"])
            for b in bars:
                wr.writerow([b["ts_ms"], b["open"], b["high"], b["low"],
                             b["close"], b["volume"]])
        print(f"wrote {args.write_csv}")
    report = simulate(bars)
    (HERE / "reference-result.json").write_text(
        json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps(report["result"], indent=2))
    print(json.dumps(report["benchmark_buy_hold_btc"], indent=2))
    print(json.dumps(report["out_of_sample_last_30pct"], indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
