using System.Text.Json.Nodes;
using Bytex.Backtest;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Sireadell.PaidToWait.Tool;

namespace Sireadell.PaidToWait.Tests;

public sealed class ToolTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("paid-to-wait-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Quarterly_futures_are_delivered_on_the_last_friday()
    {
        Assert.Equal(
            ["2021-12-31", "2022-03-25", "2022-06-24", "2022-09-30", "2022-12-30", "2023-03-31"],
            Markets.Deliveries(new DateOnly(2021, 12, 1), new DateOnly(2023, 4, 1)).Select(d => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Equal("BTCUSD_220325", Markets.FutureKey("BTC", new DateOnly(2022, 3, 25)).Symbol.Value);
        Assert.Equal("2022-03-25 08:00", Markets.Stamp(Markets.DeliveryTime(new DateOnly(2022, 3, 25))));
    }

    [Theory]
    [InlineData("1583020800000,8523.61000000,8550.00,8500.00,8540.5,12.345678,1583024399999,1", 1_583_024_400_000_000_000L)]
    [InlineData("1735689600000000,8523.61,8550.00,8500.00,8540.5,12.345678,1735693199999999,1", 1_735_693_200_000_000_000L)]
    public void Candles_are_stamped_at_their_end_in_either_unit(string line, long at)
    {
        CurrencyPair btc = Markets.Spot("BTC");
        Bar bar = Binance.Candle(line, btc, Markets.Series(btc.Id))!.Value;
        Assert.Equal((at, 8523.61m, 8540.5m), (bar.EventTime.Value, bar.Open.Value, bar.Close.Value));
    }

    [Fact]
    public void A_price_with_too_many_decimals_stops_the_import_and_a_header_does_not()
    {
        CryptoFuture june = Market.June;
        Assert.Throws<InvalidOperationException>(() => Binance.Candle("1583020800000,8523.61,8550,8500,8540,1,0", june, Markets.Series(june.Id)));
        Assert.Null(Binance.Candle("open_time,open,high,low,close,volume", june, Markets.Series(june.Id)));
        FundingRateUpdate payment = Binance.Payment("1583020800003,8,-0.00012345", Market.Perp.Id)!;
        Assert.Equal((1_583_020_800_003_000_000L, -0.00012345m), (payment.EventTime.Value, payment.Rate));
    }

    [Fact]
    public void Drawdown_is_measured_from_the_best_so_far()
    {
        Performance p = Performance.Of(100m, [110m, 99m, 121m]);
        Assert.Equal((21m, 10m), (p.ReturnPercent, p.DrawdownPercent));
    }

    [Fact]
    public void A_catalog_is_never_written_twice()
    {
        string catalog = Path.Combine(_folder, "twice");
        Assert.Equal(0, Sample.Run(new() { ["catalog"] = catalog, ["days"] = "2" }));
        Assert.Throws<InvalidOperationException>(() => Sample.Run(new() { ["catalog"] = catalog, ["days"] = "2" }));
    }

    [Fact]
    public void The_replay_agrees_with_the_engine_and_notices_a_changed_file()
    {
        string catalog = Path.Combine(_folder, "catalog");
        Assert.Equal(0, Sample.Run(new() { ["catalog"] = catalog, ["days"] = "400" }));
        string run = Save("run", WaitingPlace.Quarterly);
        string idle = Save("idle", WaitingPlace.Usdt);
        Dictionary<string, string> options = new() { ["catalog"] = catalog, ["result"] = run, ["from"] = "2020-02-20", ["days"] = "50" };
        Assert.Equal(0, Check.Run(options));
        Assert.Equal(0, Check.Run(new(options) { ["result"] = idle }));

        long from = Markets.At(new DateOnly(2020, 2, 20));
        Replay replay = Replay.Load(run, catalog, from, 0m);
        Assert.NotEmpty(replay.Tickets);
        Assert.All(replay.Tickets, t => Assert.Equal(t.Delivered - t.Dollars, t.FeePart + t.RestPart + t.PremiumPart + t.FundingPart, 8));

        // The gap by hand from the two last values.
        Gap gap = Gap.Of("BTC", replay, Replay.Load(idle, catalog, from, 0m));
        Assert.True(gap.Percent != 0m && gap.Years > 0m);

        // The six marks read six files. With the two arms changed over, the first mark cannot be met.
        Dictionary<string, string> six = new() { ["catalog"] = catalog, ["from"] = "2020-02-20", ["run"] = run, ["dear"] = run, ["late"] = run, ["idle"] = idle, ["dear-idle"] = idle, ["late-idle"] = idle };
        Assert.Equal(0, Marks.Run(six));
        Assert.Equal(1, Marks.Run(new(six) { ["run"] = idle, ["idle"] = run }));

        JsonNode changed = JsonNode.Parse(File.ReadAllText(run))!;
        JsonNode fill = changed["fills"]![0]!;
        fill["lastPx"] = (decimal.Parse(fill["lastPx"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture) + 100m).ToString(System.Globalization.CultureInfo.InvariantCulture);
        string other = Path.Combine(_folder, "changed.json");
        File.WriteAllText(other, changed.ToJsonString());
        Assert.Equal(1, Check.Run(new(options) { ["result"] = other }));

        string Save(string name, WaitingPlace wait)
        {
            Instrument[] instruments = [.. Markets.Main.SelectMany(c => Sample.Futures(c, 400).Prepend<Instrument>(Markets.Spot(c)))];
            PaidToWaitConfig config = Market.Config(wait) with { Coins = ["BTC", "ETH"], TrendDays = 50, TradeFrom = new DateOnly(2020, 2, 20), StartCoins = wait == WaitingPlace.Usdt ? [1m, 20m] : [] };
            Money[] start = wait == WaitingPlace.Usdt ? [new Money(150_000m, Currencies.USDT)] : [new Money(1m, Currencies.BTC), new Money(20m, Currencies.ETH)];
            using BacktestEngine engine = Market.Engine(Sample.Data(400, 1).Cast<IData>(), new PaidToWaitStrategy(config), instruments, wait == WaitingPlace.Usdt, wait == WaitingPlace.Usdt ? 0.0012m : 0.0007m, start);
            engine.Run();
            string folder = Path.Combine(_folder, name);
            ReportWriter.WriteAll(engine.GetResult(), folder);
            return Path.Combine(folder, "result.json");
        }
    }
}
