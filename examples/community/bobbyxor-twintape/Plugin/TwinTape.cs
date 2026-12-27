using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;

namespace TwinTape;

public sealed class Plugin : IPlugin
{
    public string Id => "bobbyxor.twintape";
    public string Version => "0.1.0";
    public void Register(IPluginRegistry registry) { }
}

public sealed record TapeConfig : StrategyConfig
{
    public required CandleSeries Primary { get; init; }
    public required CandleSeries Reference { get; init; }
    public bool Guard { get; init; } = true;
}

public sealed record Decision(long Second, decimal Close, decimal? Reference, string Health, bool Candidate, string Action);

public class Tape(TapeConfig config) : Strategy<TapeConfig>(config)
{
    private Bar? reference;
    private long last;
    private long entry;
    private decimal entryClose;

    protected virtual bool Veto(long second, string health) => Config.Guard && health != "confirmed";
    private string? anomaly;
    public List<Decision> Decisions { get; } = [];
    public int DuplicatePrimaries { get; private set; }

    protected override void OnStart()
    {
        if (RunningIn != TradingEnvironment.Backtest || Config.Primary.MarketKey == Config.Reference.MarketKey ||
            Config.Primary.MarketKey.Symbol != Config.Reference.MarketKey.Symbol ||
            Config.Primary.Spec != Config.Reference.Spec || Config.Primary.Spec.IntervalNanos != 60_000_000_000L)
        {
            throw new InvalidOperationException("Expected two distinct one-minute markets for one symbol in backtest.");
        }

        SubscribeBars(Config.Reference);
        SubscribeBars(Config.Primary);
    }

    // Test harness overrides only the observation, never the exchange's bar.
    protected virtual decimal Observe(Bar bar) => bar.Close.Value;

    private static bool Valid(Bar bar) => !bar.IsRevision && bar.Volume.Value > 0 && bar.Open.Value > 0 && bar.Low.Value > 0 &&
        bar.High.Value >= Math.Max(bar.Open.Value, bar.Close.Value) &&
        bar.Low.Value <= Math.Min(bar.Open.Value, bar.Close.Value) &&
        bar.EventTime.Value % 60_000_000_000L == 0 &&
        bar.CreatedTime.Value - bar.EventTime.Value is >= 0 and <= 1_000_000_000L;

    private string Health(Bar primary, decimal close)
    {
        if (anomaly != null) { return anomaly; }
        if (reference is not Bar other) { return "missing"; }
        if (other.EventTime != primary.EventTime) { return "unaligned"; }
        if (!Valid(other)) { return "invalid-or-stale"; }
        if (Math.Abs(other.Close.Value - close) > other.Close.Value * 0.002m) { return "divergent"; }
        return other.Close.Value >= other.Open.Value * 1.005m ? "confirmed" : "no-impulse";
    }

    protected override void OnBar(Bar bar)
    {
        if (bar.CandleSeries == Config.Reference)
        {
            if (bar.EventTime.Value <= last || (reference is Bar previous && bar.EventTime <= previous.EventTime))
            {
                anomaly = reference?.EventTime == bar.EventTime ? "duplicate" : "out-of-order";
                return;
            }

            reference = bar;
            return;
        }

        if (bar.EventTime.Value <= last)
        {
            if (bar.EventTime.Value == last) { DuplicatePrimaries++; }
            return;
        }

        bool gap = last != 0 && bar.EventTime.Value - last != 60_000_000_000L;
        last = bar.EventTime.Value;
        var key = Config.Primary.MarketKey;
        decimal close = Observe(bar);
        string health = !Valid(bar) ? "bad-primary" : gap ? "primary-gap" : Health(bar, close);
        bool candidate = close >= bar.Open.Value * 1.005m;
        string action = "wait";
        // Close-only risk checks deliberately ignore corroboration and intrabar extremes.
        if (Portfolio.IsNetLong(key) && (gap || !Valid(bar) || bar.Close.Value < bar.Open.Value ||
            bar.Close.Value <= entryClose * 0.99m || last - entry >= 300_000_000_000L))
        {
            action = "exit";
            CloseAllPositions(key);
        }
        else if (candidate && Portfolio.IsFlat(key))
        {
            if (!Valid(bar) || gap || Veto(bar.EventTime.ToSeconds(), health))
            {
                action = "block";
            }
            else
            {
                action = "enter";
                entry = last;
                entryClose = bar.Close.Value;
                SubmitOrder(OrderFactory.Market(key, OrderSide.Buy, Cache.Instrument(key)!.MakeQuantity(0.01m)));
            }
        }

        Decisions.Add(new Decision(bar.EventTime.ToSeconds(), close, reference?.Close.Value, health, candidate, action));
        reference = null;
        anomaly = null;
    }
}
