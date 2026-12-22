# 0014 - Stochastic RSI warm-up and scale

Status: proposed

`STOCHRSI` reports the position of the current Wilder RSI within its recent
range. A partial RSI can set a high or low that persists after RSI finishes
warming up. To keep those provisional extremes out of the result, the window
accepts only initialized readings from `RelativeStrengthIndex`.

With periods `rsi` and `range`, the first RSI takes `rsi + 1` prices. The
window then needs `range - 1` further readings. Until then `Value` stays zero
and `IsInitialized` stays false.

For a full window with minimum `L` and maximum `H`, the unsmoothed value is
`100 × (RSI − L) / (H − L)`. When `H == L`, including a window of one
reading, the value is 50, following `Stochastics.ValueK`. Even a steady
rally can have a flat RSI. Check `IsInitialized` before treating a zero
as a low. Reset clears both the Wilder history and the range.

For example, `rsi=2` and `range=3` on closes 10, 12, 10, 14, 12, 13 give
initialized RSI readings of 50, 250/3, 50, 450/7. At the fifth close
the latest RSI is the window low, so the output is 0. At the sixth it
is `100 × (450/7 − 50) / (250/3 − 50) = 300/7` (about 42.857143).
