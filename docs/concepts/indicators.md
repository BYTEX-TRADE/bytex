# Indicators

`Bytex.Indicators` provides decimal-based indicators that update from bars,
quotes, trades, or raw values. Each exposes `IsInitialized` (enough input
received), `HasInputs`, `Reset()`, and its values. A period below one is
refused by the constructor, and `IsInitialized` means the value is the one the
textbook defines - an indicator built from other averages waits for those to
fill rather than reporting a value that is still settling. ADX is seeded the
way Wilder defined it, so its first value is on bar 2N-1.

| Name | Class | Values |
|---|---|---|
| SMA | `SimpleMovingAverage(period)` | `Value` |
| EMA | `ExponentialMovingAverage(period)` | `Value` |
| WMA | `WeightedMovingAverage(period)` | `Value` |
| DEMA | `DoubleExponentialMovingAverage(period)` | `Value` |
| HMA | `HullMovingAverage(period)` | `Value` |
| VWAP | `VolumeWeightedAveragePrice()` | `Value` (resets daily) |
| RSI | `RelativeStrengthIndex(period)` | `Value` 0–100 |
| MACD | `MovingAverageConvergenceDivergence(fast, slow, signal)` | `Value`, `Signal`, `Histogram` |
| ROC | `RateOfChange(period)` | `Value` (%) |
| Stochastics | `Stochastics(k, d)` | `ValueK`, `ValueD` |
| OBV | `OnBalanceVolume()` | `Value` |
| ATR | `AverageTrueRange(period)` | `Value` |
| CHOP | `ChoppinessIndex(period)` | `Value` 0 (one way) to 100 (sideways), higher after a gap |
| Bollinger | `BollingerBands(period, k)` | `Upper`, `Middle`, `Lower`, `Width` |
| Keltner | `KeltnerChannel(period, k, atrPeriod)` | `Upper`, `Middle`, `Lower` |
| Donchian | `DonchianChannel(period, excludeCurrent)` | `Upper`, `Middle`, `Lower` |
| ADX | `AverageDirectionalIndex(period)` | `Value`, `PlusDi`, `MinusDi` |
| Aroon | `AroonOscillator(period)` | `AroonUp`, `AroonDown`, `Value` |
| CCI | `CommodityChannelIndex(period)` | `Value` |
| MFI | `MoneyFlowIndex(period)` | `Value` 0–100 |
| CMO | `ChandeMomentumOscillator(period)` | `Value` −100–100 |
| Linear regression | `LinearRegression(period)` | `Value`, `Slope`, `Intercept`, `RSquared` |
| Supertrend | `Supertrend(period, multiplier)` | `Value`, `Direction`, `Flipped`, `Upper`, `Lower` |
| Parabolic SAR | `ParabolicSar(step, maximum)` | `Value`, `Direction`, `Flipped` |
| Ichimoku | `Ichimoku(conversion, base, spanB, displacement)` | `ConversionLine`, `BaseLine`, `CloudTop`, `CloudBottom`, `SpanAAhead`, `SpanBAhead`, `ChikouReference`, `CloudIsBullish` |
| Book imbalance | `BookImbalance(levels)` | `Value` −1–1, `BidSize`, `AskSize` |

With `excludeCurrent` the Donchian bands cover the `period` bars **before**
the current one. With the current bar in the window its own high is the upper
band, so "the close crossed above the upper band" can never be true; a
breakout rule needs the option on. The default leaves the current bar in.

### Choppiness: what the ends mean

`ChoppinessIndex` (`CHOP` in the factory, `period` 14 unless given) is
`100 × log10(sum of true ranges / (highest high − lowest low)) / log10(period)`
over the last `period` bars. It says how much of the movement went nowhere, not
which way price went.

A market that climbs one unit a bar for four bars travels 4 over a range of 4:
the ratio is 1 and the value 0. If it climbs one unit every second bar and
repeats the bar in between, it travels 4 over a range of 2, and `CHOP(4)` reads
`100 × log10(2) / log10(4)` = 50. If all four bars cover the same unit it travels
4 over a range of 1 and reads 100.

Its usual job is to choose between rules rather than to trigger one: follow
breakouts while it is low, trade back towards the middle while it is high. Charts
often draw lines at 38.2 and 61.8. Those are a convention, not something the
formula implies, so test your own.

```csharp
private readonly ChoppinessIndex _chop = new(14);

protected override void OnBar(Bar bar)
{
    if (!_chop.IsInitialized) return;
    bool sideways = _chop.Value > 61.8m;
}
```

Register it for the bars first, as in [Using them in a strategy](#using-them-in-a-strategy).
It is not a node, so a strategy document cannot use it.

- **Warm-up.** `Value` is zero and `IsInitialized` is false until `period` bars
  have been seen, so check the flag before reading a low value as a trend. The
  first bar has no previous close and its true range is its high minus its low.
- **Above 100.** The true range of the oldest bar reaches back to the close
  before the window, and a gap there adds distance without adding range. With a
  period of 2, a close of 13 followed by two bars between 10 and 11 gives 200.
  The value is not capped. Without such a gap it stays between 0 and 100.
- **No range at all.** When every high and low in the window is the same price
  the formula divides by zero, and the value is 100. A market that did not move
  is not trending, and a filter that waits for a low value stays out of it.
- **Bad bars.** The engine does not refuse a bar whose high is below its low.
  When every high in the window is below every low there is no range to measure
  and the value is 100, as above. One such bar among sound ones shifts the
  value until it leaves the window, `period` bars later, and nothing after that.
- **One price at a time.** From `UpdateRaw`, a quote or a trade it measures the
  changes between values, so the first of them adds no distance.
- **The period is at least 2**, because the logarithm of one is zero.

### Ichimoku: which cloud

Two of Ichimoku's lines are plotted 26 bars forward and one back, so "the cloud"
means two different things and every implementation of it picks one. Both are
here, named for which they are:

- `SpanAAhead` and `SpanBAhead` are what has just been computed. They belong
  `Displacement` bars **in the future** and say nothing about the bar in hand.
- `CloudTop` and `CloudBottom` are the cloud **over this bar** - the spans
  computed `Displacement` bars ago. A strategy asking "is price above the cloud"
  means these.
- `ChikouReference` is the close `Displacement` bars ago, which is the price the
  chikou span compares the current close with.

`IsInitialized` waits for the cloud over the current bar to exist, not only for
the longest line to fill: an Ichimoku without its cloud is not one, and a
strategy waiting on the flag would otherwise be answered from zeroes.

### Indicators that refuse what they cannot measure

Most indicators take a price from anything. Four of these do not, and say so
rather than measuring nothing:

- **Ichimoku, Supertrend and the parabolic SAR** need a bar's high and low, so a
  single value, a quote or a trade is refused.
- **The money flow index** needs volume, which a quote does not carry.
- **The book imbalance** needs resting size, so a bar and a trade are refused - a
  trade is size that has gone. A quote is accepted as the one-level book it is.

### Book imbalance

`BookImbalance` reads the order book rather than a price, so it implements
`IOrderBookIndicator` and is registered for one:

```csharp
RegisterIndicatorForOrderBook(Config.MarketKey, _imbalance);   // updated before OnOrderBookDeltas
SubscribeOrderBookDeltas(Config.MarketKey);
```

The registration asks for that type, so an indicator that cannot read a book
cannot be registered for one - which is the mistake it would otherwise invite,
because every other indicator takes a price and would accept the registration
and measure nothing.

It answers a **share** between −1 and 1 rather than a size, because the
difference between two sides is not comparable between one instrument and
another or between a quiet hour and a busy one, and a threshold needs a number
that means the same thing in both. An empty book is not balanced: there is
nothing to measure, so `IsInitialized` goes false rather than the value reading
zero.

**What it is not** is a prediction. Resting size is what somebody has offered to
do and may withdraw, and the side with more of it is not the side that wins.

**A strategy document cannot use it yet.** A document's indicator nodes are fed
bars, and a document has no book input; the other seven are all available as
nodes (`ind.cci`, `ind.mfi`, `ind.cmo`, `ind.linreg`, `ind.supertrend`,
`ind.psar`, `ind.ichimoku`).

## Using them in a strategy

```csharp
private readonly RelativeStrengthIndex _rsi = new(14);

protected override void OnStart()
{
    RegisterIndicatorForBars(Config.CandleSeries, _rsi);   // updated before OnBar
    SubscribeBars(Config.CandleSeries);
}

protected override void OnBar(Bar bar)
{
    if (!_rsi.IsInitialized) return;
    if (_rsi.Value < 30m) { /* ... */ }
}
```

Indicators can also be driven manually with `Update(bar)`, `Update(tick)`, or
`UpdateRaw(value)`.

## Writing your own

Derive from `Indicator`, implement `UpdateRaw(decimal)`, and override
`Update(Bar)` if you need the full OHLCV. `RollingWindow` provides a
fixed-size window with sum, min, max, average, and standard deviation.

## Configuration-driven creation

`BuiltinIndicatorFactory` creates indicators by name with string parameters
(`"RSI"`, `{ "period": "14" }`), and plugins may register their own
`IIndicatorFactory`.
