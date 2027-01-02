using Bytex.Core.Trading;

namespace ExitPilot;

/// <summary>Settings of the strategy. The values given here are the final ones, fixed before the first run in Bytex.</summary>
public sealed record ExitPilotConfig : StrategyConfig
{
    /// <summary>List of exits. Validators with the same day belong to one owner, who takes out one of them.</summary>
    public required string Exits { get; init; }

    /// <summary>Readings of the payout line. Only those before an exit are used for it.</summary>
    public required string PayoutLine { get; init; }

    /// <summary>Cash that backs the shorts, in USDT. The rest of the wallet pays for the book entries.</summary>
    public required decimal Cash { get; init; }

    /// <summary>File for the receipts, or null.</summary>
    public string? Receipts { get; init; }

    /// <summary>Name of the desk that this run shares with its plugins.</summary>
    public string Desk { get; init; } = "main";

    /// <summary>ETH protected for each validator.</summary>
    public decimal Eth { get; init; } = 32m;

    /// <summary>Money sent to an exchange, as a share of the short there.</summary>
    public decimal Deposit { get; init; } = 0.25m;

    /// <summary>Below this share of the short, more money is sent.</summary>
    public decimal LowDeposit { get; init; } = 0.15m;

    /// <summary>Above this share of the short, money is taken back.</summary>
    public decimal HighDeposit { get; init; } = 0.35m;

    /// <summary>The stop order rests where only this share of the short is left.</summary>
    public decimal StopShare { get; init; } = 0.02m;

    /// <summary>Exchanges pay out only gains that are realised. This share of the short always stays there as realised money.</summary>
    public decimal RealisedShare { get; init; } = 0.10m;

    /// <summary>A short only opens where the money on the exchange is at least this share of it.</summary>
    public decimal OpeningShare { get; init; } = 0.08m;

    /// <summary>Time between the payout and the sale, for moving the ETH.</summary>
    public TimeSpan SaleDelay { get; init; } = TimeSpan.FromMinutes(30);
}
