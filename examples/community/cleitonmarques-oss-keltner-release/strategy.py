"""Keltner release strategy — runnable reference implementation.

Rules (documented in README.md):
- EMA(20) center line, ATR(14), bands at 1.5 x ATR.
- Compression: close inside the channel for at least `compression_bars`.
- Entry: first close outside a band after compression, in breakout
  direction; skip if the release candle is already too far from the band
  (`max_extension_atr`).
- Exit: close back inside the channel invalidates the release.
- Fees and slippage are charged on entry and exit (configurable bps).

Pure standard library. Input: list of dicts with open/high/low/close.
Output: list of closed trades with entry/exit index, side and net return.
This is an educational example, not a recommendation. The reported
backtest for this configuration was negative (-0.45%).
"""
from __future__ import annotations


def ema(values, period):
    k = 2.0 / (period + 1)
    out, prev = [], None
    for v in values:
        prev = v if prev is None else v * k + prev * (1 - k)
        out.append(prev)
    return out


def atr(candles, period):
    out, prev = [], None
    for i, c in enumerate(candles):
        if i == 0:
            tr = c["high"] - c["low"]
        else:
            pc = candles[i - 1]["close"]
            tr = max(c["high"] - c["low"], abs(c["high"] - pc), abs(c["low"] - pc))
        prev = tr if prev is None else (prev * (period - 1) + tr) / period
        out.append(prev)
    return out


def run(candles, cfg):
    closes = [c["close"] for c in candles]
    center = ema(closes, cfg["ema_period"])
    vol = atr(candles, cfg["atr_period"])
    mult = cfg["band_multiplier"]
    cost = (cfg["fee_bps"] + cfg["slippage_bps"]) / 10_000.0
    trades, position, inside_streak = [], None, 0
    warmup = max(cfg["ema_period"], cfg["atr_period"])
    for i in range(warmup, len(candles)):
        upper = center[i] + mult * vol[i]
        lower = center[i] - mult * vol[i]
        close = closes[i]
        if position is None:
            if lower <= close <= upper:
                inside_streak += 1
                continue
            side = 1 if close > upper else -1
            band = upper if side == 1 else lower
            extension = abs(close - band) / vol[i] if vol[i] else 999.0
            if inside_streak >= cfg["compression_bars"] and extension <= cfg["max_extension_atr"]:
                position = {"side": side, "entry_index": i, "entry_price": close}
            inside_streak = 0
        else:
            if lower <= close <= upper:  # release invalidated
                gross = position["side"] * (close / position["entry_price"] - 1.0)
                trades.append({**position, "exit_index": i, "exit_price": close,
                               "net_return": gross - 2 * cost})
                position, inside_streak = None, 1
    return trades
