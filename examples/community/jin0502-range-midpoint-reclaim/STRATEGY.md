# Range midpoint reclaim — rationale

Entry: EMA(8) crosses above the midpoint of the prior 30-bar Donchian
range (excludeCurrent, so the current bar cannot move its own trigger).
Exit: 1.5% stop, 4.5% target (3R), 120-bar time stop. Size 25% of balance,
long only, one position (onlyWhenFlat). Hourly BTCUSDT.

Parameter rationale:
- EMA 8: fast enough to mark reclaim within a few bars, slow enough that
  one wide bar does not fire it; neighbourhood EMA 6/12 both stay positive
  in the simulator (BACKTEST.md).
- Donchian 30: a day-plus of hourly range; 20 is materially worse and 40
  similar in the neighbourhood, so 30 is not a knife-edge pick.
- 1.5%/4.5%: win rate is ~35%, so the target must be a multiple of the
  stop; 3R at 35% wins clears fees in the simulator, 2R did not.
- 120-bar time stop: reclaim theses that have not worked in 5 days are
  stale; caps chop exposure.

Rejected alternatives:
1. EMA(8) cross above Donchian upper band (breakout): zero entries in the
   simulator — an 8-bar EMA essentially never exceeds the prior 30-bar
   high; the trigger is unreachable, not selective.
2. EMA(8)/EMA(55) trend cross alone: profitable in the simulator but it is
   the shipped ema-cross example with different periods; changing only
   parameters of an existing strategy does not qualify as original under
   examples/community/README.md.

Indicator: indicator.json / indicator.cs define Range Compression Ratio
for the indicator track; the strategy does not depend on it, so each can
be entered/audited independently.
