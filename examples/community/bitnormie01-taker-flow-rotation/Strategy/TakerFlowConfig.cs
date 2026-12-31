using Bytex.Core.Trading;

namespace TakerFlowRotation;

/// <summary>How an order reaches the market.</summary>
public enum Execution
{
    /// <summary>Filled at the first price traded after the order was sent: the open of the next hourly candle.</summary>
    NextOpen,

    /// <summary>
    /// A plain market order, which the engine fills halfway from the last close to that hour's high or low. On hourly
    /// candles that is a stress test rather than an estimate: it costs about 65 basis points a trade.
    /// </summary>
    Market,
}

/// <summary>Every rule of the strategy that is a number. The defaults are the submitted settings.</summary>
public sealed record TakerFlowConfig : StrategyConfig
{
    public string Venue { get; init; } = "BINANCE";

    /// <summary>Days of taker flow averaged into the score.</summary>
    public int LookbackDays { get; init; } = 7;

    /// <summary>Unbroken days of trading a coin needs before it can be ranked, and the window its liquidity is averaged over.</summary>
    public int HistoryDays { get; init; } = 90;

    /// <summary>How many of the most traded coins are ranked.</summary>
    public int UniverseSize { get; init; } = 40;

    /// <summary>Fewer rankable coins than this and the strategy holds cash.</summary>
    public int MinUniverse { get; init; } = 24;

    /// <summary>Coins held long, and coins held short.</summary>
    public int PerSide { get; init; } = 8;

    /// <summary>Longs plus shorts as a share of equity: 1 is half long, half short, no borrowed exposure.</summary>
    public decimal GrossExposure { get; init; } = 1m;

    /// <summary>The UTC day the portfolio is rebuilt on.</summary>
    public DayOfWeek RebalanceDay { get; init; } = DayOfWeek.Monday;

    /// <summary>How long after the daily close orders are sent.</summary>
    public TimeSpan DecisionDelay { get; init; } = new(1, 0, 1);

    /// <summary>How orders are filled.</summary>
    public Execution Execution { get; init; } = Execution.NextOpen;

    /// <summary>A position may be at most this share of the coin's average daily volume.</summary>
    public decimal MaxVolumeShare { get; init; } = 0.001m;

    /// <summary>A position that has grown past this multiple of its intended weight is cut back to it; 0 turns the rule off.</summary>
    public decimal TrimMultiple { get; init; } = 2m;

    /// <summary>Loss from the equity peak at which new portfolios are built at half size; 0 turns the brake off.</summary>
    public decimal BrakeDrawdown { get; init; } = 0.20m;

    /// <summary>The brake is released once the loss from the peak is back under this.</summary>
    public decimal BrakeRelease { get; init; } = 0.10m;

    /// <summary>Loss from the equity peak at which everything is closed for good; 0 turns the stop off.</summary>
    public decimal StopDrawdown { get; init; } = 0.40m;

    /// <summary>Orders smaller than this many USDT are not sent.</summary>
    public decimal MinOrderNotional { get; init; } = 10m;

    // ----- Controls for the evidence runs. The submitted run leaves them alone. -----

    /// <summary>Uses flow that is this many days older than it needs to be.</summary>
    public int SignalLagDays { get; init; }

    /// <summary>Anything but 0 shuffles the scores between coins: the same trading with no information in it.</summary>
    public int PlaceboSeed { get; init; }

    /// <summary>1 keeps the long side, 0 removes it.</summary>
    public decimal LongScale { get; init; } = 1m;

    /// <summary>1 keeps the short side, 0 removes it.</summary>
    public decimal ShortScale { get; init; } = 1m;
}
