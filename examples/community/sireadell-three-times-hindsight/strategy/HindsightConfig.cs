using Bytex.Core.Trading;

namespace Sireadell.ThreeTimesHindsight;

public sealed record HindsightConfig : StrategyConfig
{
    public string Venue { get; init; } = "BINANCE";

    /// <summary>Coins by their code. Each needs <c>CODEUSDT</c> (spot) and <c>CODEUSDT-PERP</c> on the venue.</summary>
    public required IReadOnlyList<string> Coins { get; init; }

    public SwitchRule Rule { get; init; } = SwitchRule.Bucket;

    /// <summary>Fee of one spot fill, as a share of its value. Must be the fee the run charges.</summary>
    public decimal SpotFee { get; init; } = 0.0010m;

    /// <summary>Fee of one perpetual fill, as a share of its value. Must be the fee the run charges.</summary>
    public decimal PerpFee { get; init; } = 0.0005m;

    /// <summary>Size of the bucket in round trips of fees. Anything but 1 is a control.</summary>
    public decimal BucketScale { get; init; } = 1m;

    /// <summary>Share of equity in each coin's spot leg. The perpetual leg has the same number of coins.</summary>
    public decimal Slot { get; init; } = 0.14m;

    /// <summary>At the start of a month, a pair whose value is further than this from its slot is resized.</summary>
    public decimal ResizeBand { get; init; } = 0.25m;

    /// <summary>
    /// A pair whose coins grow past this share of equity is cut back to <see cref="Slot"/> at the next hourly close. 0, the
    /// default, is off. Added after the first results were seen, so it is not part of the judged run.
    /// </summary>
    public decimal MaxSlot { get; init; }

    /// <summary>Fall of equity from its highest daily close that closes every pair.</summary>
    public decimal Brake { get; init; } = 0.05m;

    /// <summary>Days with no pairs after that.</summary>
    public int BrakeDays { get; init; } = 30;
}
