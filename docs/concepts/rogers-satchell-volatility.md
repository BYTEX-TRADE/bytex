# Rogers–Satchell Volatility (`RSVOL` / `ind.rogersSatchell`)

`RogersSatchellVolatility` is a range-based volatility estimator that uses all four OHLC prices of a bar (`Open`, `High`, `Low`, `Close`). Unlike close-to-close volatility or Parkinson volatility, it stays unbiased when an asset has a non-zero price trend (drift).

## Formula

For each bar $i$ with strictly positive prices $O_i, H_i, L_i, C_i$:

$$
rs_i = \ln\!\left(\frac{H_i}{C_i}\right)\ln\!\left(\frac{H_i}{O_i}\right) + \ln\!\left(\frac{L_i}{C_i}\right)\ln\!\left(\frac{L_i}{O_i}\right)
$$

Over a rolling window of length $N$ (`period`, default `14`):

$$
\text{Variance} = \frac{1}{N} \sum_{i=1}^{N} rs_i, \qquad \text{Value} = \sqrt{\max(\text{Variance}, 0)}
$$

- `Variance`: rolling mean Rogers–Satchell variance (`ratio`, `>= 0`).
- `Value`: per-bar volatility (standard deviation in log-return units, `>= 0`).
- `UpdateRaw(decimal)` is refused with `NotSupportedException` because OHLC bars are required.

## Why it is useful

- Measures realized intraday/intrabar dispersion more efficiently than close-to-close returns.
- Handles strong trending markets without inflating volatility estimates from drift alone.
- Works cleanly as a regime filter inside JSON strategies (e.g., buy breakouts only when `ind.rogersSatchell:value` is below a threshold, or size down when volatility spikes).

## JSON strategy usage example

```json
{
  "nodes": [
    { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
    { "id": "rs", "type": "ind.rogersSatchell", "params": { "period": 14 } },
    { "id": "lowVol", "type": "cond.compare", "params": { "op": "lt", "value": "0.02" } }
  ],
  "edges": [
    { "from": "bars:bars", "to": "rs:bars" },
    { "from": "rs:value", "to": "lowVol:a" }
  ]
}
```
