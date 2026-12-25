using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace Floorkeeper.Tests.Tool;

/// <summary>
/// The same orders in every run, an hour apart: coin is bought, and with the guard a short is opened, cut by one and followed by the
/// sale of one coin.
/// </summary>
internal sealed class ScriptedStrategy : Strategy<ScriptedStrategyConfig>
{
    private int _hours;

    public ScriptedStrategy(ScriptedStrategyConfig config)
        : base(config)
    {
    }

    protected override void OnStart()
    {
        if (Config.Guard && Config.Size == 7m)
        {
            throw new InvalidOperationException("a guard cannot hold 7,\nit says");
        }

        SubscribeBars(CandleSeries.Parse(SyntheticMarket.SpotBars));
    }

    protected override void OnBar(Bar bar)
    {
        _hours++;
        if (_hours == 1)
        {
            Send("BTCUSDT", OrderSide.Buy, Config.Size);
        }
        else if (Config.Guard && _hours == 2)
        {
            Send("BTCUSDT-PERP", OrderSide.Sell, 10m);
        }
        else if (Config.Guard && _hours == 3)
        {
            Send("BTCUSDT-PERP", OrderSide.Buy, 1m);
        }
        else if (Config.Guard && _hours == 4)
        {
            Send("BTCUSDT", OrderSide.Sell, 1m);
        }
    }

    private void Send(string symbol, OrderSide side, decimal quantity) =>
        SubmitOrder(OrderFactory.Market(MarketKey.Parse($"bx-market:v2/BINANCE/{symbol}"), side, new Quantity(quantity, 3)));
}

internal sealed record ScriptedStrategyConfig : StrategyConfig
{
    public bool Guard { get; init; }

    public decimal Size { get; init; }
}
