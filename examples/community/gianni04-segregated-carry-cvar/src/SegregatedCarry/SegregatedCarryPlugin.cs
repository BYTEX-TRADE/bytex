using System.Collections.Concurrent;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;

namespace SegregatedCarry;

/// <summary>One cash movement on one venue, executed by that venue's module once due.</summary>
public sealed class CashLeg
{
    public string Venue { get; set; } = "";
    public decimal Amount { get; set; }
    public long Due { get; set; }
    public bool Done { get; set; }
}

/// <summary>Requests shared between the strategy (writer) and the venue modules (executors), keyed per run.</summary>
public static class TransferChannel
{
    private static readonly ConcurrentDictionary<string, List<CashLeg>> All = new(StringComparer.Ordinal);

    public static List<CashLeg> Legs(string channel) => All.GetOrAdd(channel, _ => []);
}

public sealed class TransferModule(string channel) : ISimulationModule
{
    public string Name => "transfer";

    public void OnTime(UnixNanos now, ISimulatedVenueState venue)
    {
        foreach (CashLeg leg in TransferChannel.Legs(channel))
        {
            if (!leg.Done && leg.Due <= now.Value && leg.Venue == venue.Venue.Value)
            {
                leg.Done = true;
                venue.Charge(Name, new Money(leg.Amount, Currencies.USDT), "transfer", now);
            }
        }
    }
}

/// <summary>Plugin entry point and factory of the transfer module. The strategy is loaded by type name.</summary>
public sealed class SegregatedCarryPlugin : IPlugin, ISimulationModuleFactory
{
    public string Id => "community.gianni04-segregated-carry";

    public string Version => typeof(SegregatedCarryPlugin).Assembly.GetName().Version?.ToString() ?? "0";

    public IReadOnlyList<string> Names => ["transfer"];

    public void Register(IPluginRegistry registry)
    {
    }

    public ISimulationModule Create(string name, IReadOnlyDictionary<string, string> parameters) => new TransferModule(parameters["channel"]);
}
