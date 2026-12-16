using System.Text.Json;
using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

// Why: a realised profit is an amount in the currency its position settles in. A run that closed a trade in USDT and
// another in BTC reported one average winner over both, adding ten dollars to four hundred-thousandths of a bitcoin
// and halving the sum. The figure looked like money and was in no currency at all.
public sealed class TradeStatisticsCurrencyTests
{
    /// <summary>
    /// One margin venue holding USDT and BTC, fees zero. A USDT linear perpetual is bought at 100 and sold at 110, and
    /// a BTC inverse perpetual is bought at 50 000 and sold at 62 500, ten one-dollar contracts each time.
    ///
    /// <para>
    /// By hand: the linear trade makes (110 - 100) x 1 = 10 USDT. The inverse trade makes
    /// (1 / 50 000 - 1 / 62 500) x 10 = (0.00002 - 0.000016) x 10 = 0.00004 BTC.
    /// </para>
    /// </summary>
    private static BacktestResult TwoCurrencyRun()
    {
        Instrument linear = TestInstruments.Perp();
        Instrument inverse = TestInstruments.InversePerp();
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "two-currencies" });
        engine.AddInstrument(linear);
        engine.AddInstrument(inverse);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = TestInstruments.Sim,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(100_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
            DefaultLeverage = 10m,
            FeeModel = new FixedFeeModel(Money.Zero(Currencies.USDT)),
        });

        ScriptedStrategy strategy = new(new ScriptedStrategyConfig
        {
            StrategyId = new StrategyId("Scripted-001"),
            QuoteSubscriptions = [linear.Id, inverse.Id],
        });
        engine.AddStrategy(strategy);
        strategy.At(Scripted.Ms(1100), s =>
        {
            s.Submit(s.Orders.Market(linear.Id, OrderSide.Buy, linear.MakeQuantity(1m)));
            s.Submit(s.Orders.Market(inverse.Id, OrderSide.Buy, inverse.MakeQuantity(10m)));
        });
        strategy.At(Scripted.Ms(2100), s =>
        {
            s.CloseAll(linear.Id);
            s.CloseAll(inverse.Id);
        });

        engine.AddData(
        [
            Scripted.Quote(linear, 1000, 100.0m, 100.0m),
            Scripted.Quote(inverse, 1000, 50_000.0m, 50_000.0m),
            Scripted.Quote(linear, 2000, 110.0m, 110.0m),
            Scripted.Quote(inverse, 2000, 62_500.0m, 62_500.0m),
            Scripted.Quote(linear, 3000, 110.0m, 110.0m),
            Scripted.Quote(inverse, 3000, 62_500.0m, 62_500.0m),
        ]);
        engine.Run();
        return engine.GetResult();
    }

    [Fact]
    public void The_scenario_closes_one_winner_in_each_currency()
    {
        BacktestResult result = TwoCurrencyRun();

        Assert.Equal(10m, Assert.Single(result.Currencies, c => c.Currency.Equals(Currencies.USDT)).RealizedPnl);
        Assert.Equal(0.00004m, Assert.Single(result.Currencies, c => c.Currency.Equals(Currencies.BTC)).RealizedPnl);
        Assert.Equal(2, result.Trades.ClosedPositions);
        Assert.Equal(2, result.Trades.Winners);
        Assert.Equal(1m, result.Trades.WinRate);
    }

    [Fact]
    public void The_runs_money_figures_do_not_add_amounts_in_two_currencies()
    {
        TradeStatistics trades = TwoCurrencyRun().Trades;

        // (10 + 0.00004) / 2 = 5.00002 is the mixed figure. No single amount is right here, so none is stated.
        Assert.Equal(0m, trades.AverageWinner);
        Assert.Equal(0m, trades.AverageLoser);
        Assert.Equal(0m, trades.LargestWinner);
        Assert.Equal(0m, trades.LargestLoser);
    }

    [Fact]
    public void Each_currency_states_its_own_trade_figures_in_the_written_result()
    {
        using JsonDocument written = JsonDocument.Parse(ReportWriter.ToJson(TwoCurrencyRun()));

        JsonElement Trades(string code) => written.RootElement.GetProperty("currencies").EnumerateArray()
            .Single(c => c.GetProperty("currency").GetString() == code)
            .GetProperty("trades");

        JsonElement usdt = Trades("USDT");
        Assert.Equal(1, usdt.GetProperty("closedPositions").GetInt32());
        Assert.Equal(1, usdt.GetProperty("winners").GetInt32());
        Assert.Equal(10m, usdt.GetProperty("averageWinner").GetDecimal());
        Assert.Equal(10m, usdt.GetProperty("largestWinner").GetDecimal());

        JsonElement btc = Trades("BTC");
        Assert.Equal(1, btc.GetProperty("closedPositions").GetInt32());
        Assert.Equal(1, btc.GetProperty("winners").GetInt32());
        Assert.Equal(0.00004m, btc.GetProperty("averageWinner").GetDecimal());
        Assert.Equal(0.00004m, btc.GetProperty("largestWinner").GetDecimal());
    }

    [Fact]
    public void The_tearsheet_prints_the_winners_of_each_currency_in_that_currency()
    {
        string html = TearsheetWriter.ToHtml(TwoCurrencyRun());

        Assert.Contains("<th>Average winner / loser (USDT)</th><td>+10.00 / 0.00</td>", html, StringComparison.Ordinal);
        Assert.Contains("<th>Average winner / loser (BTC)</th>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<th>Average winner / loser</th><td>+5.00", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Single_currency_json_preserves_the_aggregate_and_reports_the_same_winners()
    {
        using SimHarness sim = StatisticsScenario.Run();
        using JsonDocument written = JsonDocument.Parse(ReportWriter.ToJson(sim.Engine.GetResult()));
        JsonElement currency = Assert.Single(written.RootElement.GetProperty("currencies").EnumerateArray());
        Assert.Equal(5m, currency.GetProperty("trades").GetProperty("averageWinner").GetDecimal());
        // The two profitable exits return 8 and 2 USDT.
        Assert.Equal(5m, written.RootElement.GetProperty("trades").GetProperty("averageWinner").GetDecimal());
    }
}
