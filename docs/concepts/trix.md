# TRIX (`TRIX` / `ind.trix`)

`Trix` (Triple Exponential Average) is a momentum oscillator that reports the one-bar percentage rate of change of a triple-smoothed exponential moving average.

## Formula

Using the built-in `ExponentialMovingAverage(period)` ($\alpha = \frac{2}{\text{period}+1}$):

$$
\begin{aligned}
\text{EMA}_1 &= \text{EMA}(P, N) \\
\text{EMA}_2 &= \text{EMA}(\text{EMA}_1, N) \\
\text{EMA}_3 &= \text{EMA}(\text{EMA}_2, N) \\
\text{TRIX}_t &= \frac{\text{EMA}_{3,t} - \text{EMA}_{3,t-1}}{\text{EMA}_{3,t-1}} \times 100
\end{aligned}
$$

- Default `period`: `15` (conventional setting; must be `>= 1`).
- `Value`: percentage rate of change of $\text{EMA}_3$ (`percent`, unbounded, positive in rising smoothed trends and negative in falling smoothed trends).
- If the previous $\text{EMA}_3$ is `0`, `Value` stays `0` and `IsInitialized` stays `false` to avoid division by zero.

## Why it is useful

- Triple smoothing filters out short-lived whipsaws and small market noise better than a raw rate of change.
- Zero-line crossovers give clean momentum-direction flips inside JSON strategies without adding extra lag-prone rules.

## JSON strategy usage example

```json
{
  "nodes": [
    { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
    { "id": "trix", "type": "ind.trix", "params": { "period": 15 } },
    { "id": "bullish", "type": "cond.compare", "params": { "op": "gt", "value": "0" } }
  ],
  "edges": [
    { "from": "bars:bars", "to": "trix:bars" },
    { "from": "trix:value", "to": "bullish:a" }
  ]
}
```
