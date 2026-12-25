namespace Bytex.Indicators;
/// <summary>True Strength Index: double-smoothed momentum / double-smoothed |momentum| * 100.</summary>
public sealed class TrueStrengthIndex : IIndicator {
  private readonly Ema _m1, _m2, _a1, _a2; private double _prev; private bool _hasPrev;
  public int LongPeriod { get; } public int ShortPeriod { get; }
  public TrueStrengthIndex(int longPeriod = 25, int shortPeriod = 13) { if (longPeriod < 1) throw new ArgumentOutOfRangeException(nameof(longPeriod)); if (shortPeriod < 1) throw new ArgumentOutOfRangeException(nameof(shortPeriod)); LongPeriod = longPeriod; ShortPeriod = shortPeriod; _m1 = new Ema(longPeriod); _m2 = new Ema(shortPeriod); _a1 = new Ema(longPeriod); _a2 = new Ema(shortPeriod); }
  public string Name => $"TSI({LongPeriod},{ShortPeriod})";
  public bool IsReady => _m2.IsReady && _a2.IsReady;
  public double? Value { get; private set; }
  public double? Update(double value) { if (!_hasPrev) { _prev = value; _hasPrev = true; return Value = null; } double mom = value - _prev; _prev = value; double? sm = _m2.Update(_m1.Update(mom) ?? mom); double? sa = _a2.Update(_a1.Update(Math.Abs(mom)) ?? Math.Abs(mom)); if (!IsReady || sm is null || sa is null || sa.Value == 0) return Value = null; return Value = 100 * sm.Value / sa.Value; }
  public void Reset() { _m1.Reset(); _m2.Reset(); _a1.Reset(); _a2.Reset(); _prev = 0; _hasPrev = false; Value = null; }
}
