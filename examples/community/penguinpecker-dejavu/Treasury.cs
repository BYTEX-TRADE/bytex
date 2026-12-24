using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;

namespace Penguinpecker.Dejavu;

public sealed class DejavuPlugin : IPlugin, ISimulationModuleFactory
{
    public string Id => "penguinpecker.dejavu";

    public string Version => "1.0.0";

    public IReadOnlyList<string> Names => [Treasury.ModuleName];

    public void Register(IPluginRegistry registry)
    {
        // The built-in bytex.importable provider resolves the strategy by name; the venues ask for the module by name.
        registry.AddDataClientFactory(new FeedFactory());
        registry.AddExecutionClientFactory(new PaperExchangeFactory());
    }

    public ISimulationModule Create(string name, IReadOnlyDictionary<string, string> parameters) => new Treasury();
}

/// <summary>One side of a transfer that has been asked for and not yet booked.</summary>
public sealed record Transfer(string Venue, decimal Amount, string Currency, string Reason, long Due);

/// <summary>
/// Moves cash between simulated exchanges when the strategy asks for it. The engine gives every venue its own account and
/// no way to send money between them, and a short that loses on one exchange while the coin gains on another needs exactly
/// that. A transfer is booked on both sides at the same later moment, so money is never in two places or in none.
/// </summary>
public sealed class Treasury : ISimulationModule
{
    public const string ModuleName = "treasury";

    /// <summary>What a transfer costs, taken from what arrives.</summary>
    public const decimal Fee = 5m;

    // A run is one thread from its first event to its last, so transfers belong to the thread. The strategy sets them on start.
    [ThreadStatic]
    private static List<Transfer>? _pending;

    private readonly Queue<(Money Amount, string Reason)> _settlements = [];

    public string Name => ModuleName;

    /// <summary>When the last transfer this account booked was due. Transfers of one decision share that moment, so it is enough
    /// to tell, after a crash, which of the remembered ones were booked already.</summary>
    public long Through { get; set; }

    public static IReadOnlyList<Transfer> Pending => _pending ?? [];

    public static void Reset(IEnumerable<Transfer> pending) => _pending = [.. pending];

    public static void Move((Venue Venue, Currency Currency) from, (Venue Venue, Currency Currency) to, decimal amount, UnixNanos due)
    {
        _pending ??= [];
        _pending.Add(new Transfer(from.Venue.Value, -amount, from.Currency.Code, $"to {to.Venue}", due.Value));
        _pending.Add(new Transfer(to.Venue.Value, amount - Fee, to.Currency.Code, $"from {from.Venue}", due.Value));
    }

    /// <summary>Whether such a sum is still waiting.</summary>
    public bool Unsettled => _settlements.Count > 0;

    /// <summary>Books a sum that concerns this account alone, with the next thing that happens there.</summary>
    public void Settle(Money amount, string reason) => _settlements.Enqueue((amount, reason));

    public void OnTime(UnixNanos now, ISimulatedVenueState venue)
    {
        while (_settlements.TryDequeue(out (Money Amount, string Reason) settlement))
        {
            venue.Charge(ModuleName, settlement.Amount, settlement.Reason, now);
        }

        long through = Through;
        for (int i = 0; i < (_pending?.Count ?? 0); i++)
        {
            Transfer transfer = _pending![i];
            if (transfer.Venue != venue.Venue.Value || transfer.Due > now.Value)
            {
                continue;
            }

            _pending.RemoveAt(i--);
            if (transfer.Due > through)
            {
                Through = Math.Max(Through, transfer.Due);
                venue.Charge(ModuleName, new Money(transfer.Amount, Currency.FromCode(transfer.Currency)), transfer.Reason, now);
            }
        }
    }
}
