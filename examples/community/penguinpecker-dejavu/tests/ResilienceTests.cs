using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;

namespace Penguinpecker.Dejavu.Tests;

/// <summary>What a live run has to survive. Each of these went wrong once.</summary>
public sealed class ResilienceTests : IDisposable
{
    // SOL, XRP and DOGE pay on KuCoin, ETH on Binance and BNB on Hyperliquid. KuCoin has margin for two pairs, so DOGE has to wait
    // for money that arrives at 16:00 and for the decision at midnight.
    private static readonly Func<string, string, double> _paying = (venue, coin) => (venue, coin) switch { ("KUCOIN", "SOL" or "XRP" or "DOGE") => 0.4, ("BINANCE", "ETH") => 0.4, ("HYPERLIQUID", "BNB") => 0.4, _ => 0 };
    private static readonly DateTimeOffset _day = World.Start.AddDays(100);
    private readonly string _directory = Directory.CreateTempSubdirectory("dejavu").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void A_first_start_decides_at_once_and_hedges_what_it_shorts()
    {
        using LiveWorld live = Start(new Scene { Funding = _paying, Config = new DejavuConfig { CrowdShare = 0m } });
        live.Until(_day.AddHours(10.5));

        Assert.Equal("KUCOIN", live.Strategy.Routes["SOL"]);
        Assert.All(new[] { "SOL", "ETH", "BNB" }, coin => Assert.Equal(0m, live.Unhedged(coin)));
        Assert.True(live.Positions[Markets.Spot("SOL")] > 0m);
    }

    [Fact]
    public void Every_close_is_reviewed_and_midnight_decides()
    {
        using LiveWorld live = Start(new Scene { Funding = _paying });
        live.Until(_day.AddHours(16.5));
        Assert.Equal(_day.AddHours(16), live.Strategy.LastReview.ToDateTimeOffset().AddMinutes(-1), TimeSpan.FromSeconds(30));
        Assert.Null(live.Strategy.Routes["DOGE"]);
        Assert.True(live.Equity("KUCOIN") > 120_000m, "its margin has not arrived");

        live.Until(_day.AddHours(24.5));
        Assert.Equal("KUCOIN", live.Strategy.Routes["DOGE"]);
        Assert.InRange(live.Total, 990_000m, 1_010_000m);
    }

    [Fact]
    public void A_midnight_missed_while_off_is_made_up_for()
    {
        Scene scene = new() { Funding = _paying };
        IDictionary<string, byte[]> memory;
        using (LiveWorld live = Start(scene))
        {
            live.Until(_day.AddHours(23.8));
            memory = live.Memory();
        }

        // Nine in the morning: another close has passed since.
        using LiveWorld again = new(_directory, scene, _day.AddHours(33), memory);
        again.Until(_day.AddHours(33.5));
        Assert.Equal("KUCOIN", again.Strategy.Routes["DOGE"]);
    }

    [Fact]
    public void A_computer_that_slept_decides_when_it_wakes_and_never_at_the_price_it_fell_asleep_with()
    {
        using LiveWorld live = Start(new Scene { Funding = _paying, Drift = (_, at) => at >= _day.AddHours(23) ? 1.05 : 1 });
        live.Until(_day.AddHours(22));
        live.Fills.Clear();
        live.Sleep(_day.AddHours(27));
        Assert.Empty(live.Fills);

        live.Publish(_day.AddHours(24));
        live.Until(_day.AddHours(27.5));
        Assert.Equal("KUCOIN", live.Strategy.Routes["DOGE"]);
        Assert.NotEmpty(live.Fills);
    }

    [Theory]
    [InlineData("BYBIT")]
    [InlineData("KUCOIN")]
    [InlineData("BINANCE")]
    public void An_exchange_that_is_silent_while_money_moves_does_not_look_like_a_loss(string silent)
    {
        using LiveWorld live = Start(new Scene { Funding = _paying, Silent = (m, at) => m.Venue.Value == silent && at >= _day.AddHours(15.95) && at < _day.AddHours(16.1) });
        live.Until(_day.AddHours(24.5));

        Assert.False(live.Strategy.Stopped);
        Assert.InRange(live.Total, 990_000m, 1_010_000m);
        Assert.DoesNotContain(Peaks(live), p => p > 1_010_000m);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_crash_just_after_money_moved_does_not_move_it_again(bool onOneSideOnly)
    {
        Scene scene = new() { Funding = _paying, Silent = (m, at) => onOneSideOnly && m.Venue.Value != "BYBIT" && at >= _day.AddHours(16) && at < _day.AddHours(16).AddSeconds(30) };
        IDictionary<string, byte[]> memory;
        using (LiveWorld live = Start(scene))
        {
            live.Until(_day.AddHours(16).AddSeconds(-5));
            memory = live.Memory(); // the last it wrote down before it was killed
            live.Until(_day.AddHours(16));
        }

        using LiveWorld again = new(_directory, scene, _day.AddHours(16).AddSeconds(40), memory);
        again.Until(_day.AddHours(16.5));
        Assert.InRange(again.Equity("BYBIT"), 19_000m, 21_000m);
        Assert.InRange(again.Total, 998_000m, 1_002_000m);
    }

    [Fact]
    public void One_closed_price_that_does_not_come_changes_nothing()
    {
        MarketKey crowded = Markets.Perpetual(Markets.Hub, "DDD"), paired = Markets.Perpetual("KUCOIN", "SOL");
        using LiveWorld live = Start(new Scene { Funding = _paying, Missing = (m, at) => (m == crowded && at == _day.AddHours(16)) || ((m == paired || m == Markets.Spot("ETH")) && at == _day.AddHours(24)) });
        live.Until(_day.AddHours(15.9));
        decimal before = live.Positions[crowded];
        live.Until(_day.AddHours(23.9));
        Assert.Equal(before, live.Positions[crowded]);

        decimal shorted = live.Positions[paired];
        live.Until(_day.AddHours(24.5));
        Assert.Equal(shorted, live.Positions[paired]);
        Assert.Equal("BINANCE", live.Strategy.Routes["ETH"]);
    }

    [Fact]
    public void Nothing_is_traded_at_a_price_ten_minutes_old()
    {
        MarketKey silent = Markets.Perpetual(Markets.Hub, "DDD");
        using LiveWorld live = Start(new Scene { Silent = (m, at) => m == silent && at >= _day.AddHours(20), Drift = (coin, at) => coin == "DDD" && at >= _day.AddHours(23) ? 1.5 : 1 });
        live.Until(_day.AddHours(24.5));

        Assert.DoesNotContain(live.Fills, f => f.MarketKey == silent && f.EventTime.ToDateTimeOffset() > _day.AddHours(20));
    }

    [Fact]
    public void Without_a_reading_from_the_options_market_the_coins_own_swings_decide()
    {
        // The coins swing by some 130% a year here, so the book must be small, not large, when nobody sells it a forecast.
        decimal Size(decimal? dvol)
        {
            string directory = Directory.CreateDirectory(Path.Combine(_directory, "dvol" + dvol)).FullName;
            using LiveWorld live = new(directory, new Scene { Dvol = dvol, Drift = (_, at) => at.Hour / 8 == 1 ? 1.04 : 1 }, _day.AddHours(10));
            live.Until(_day.AddHours(10.5));
            return live.GrossCrowd;
        }

        Assert.True(Size(null) < Size(1m) * 0.8m, "a missing reading was taken for a calm one");
    }

    [Fact]
    public void Coins_that_leave_the_list_are_sold_slowly_and_the_book_stays_neutral()
    {
        Scene january = new() { Config = new DejavuConfig { RouterShare = 0m, CrowdShare = 1m } };
        IDictionary<string, byte[]> memory;
        using (LiveWorld live = Start(january))
        {
            live.Until(_day.AddHours(72.4));
            memory = live.Memory();
        }

        Scene february = january with { Coins = [.. World.Coins.Except(["CCC", "DDD"])], Leaving = ["CCC", "DDD"] };
        using LiveWorld next = new(_directory, february, _day.AddHours(72.5), memory);
        next.Until(_day.AddHours(72.9));
        Assert.True(next.Positions[Markets.Perpetual(Markets.Hub, "DDD")] < 0m, "it was sold at once");
        for (int day = 4; day < 16; day++)
        {
            next.Until(_day.AddHours((24 * day) + 0.5));
            Assert.True(Math.Abs(next.NetCrowd) < next.GrossCrowd * 0.05m, $"net {next.NetCrowd:F0} of {next.GrossCrowd:F0} on day {day}");
        }

        Assert.False(next.Positions.ContainsKey(Markets.Perpetual(Markets.Hub, "DDD")));
    }

    [Fact]
    public void Shorts_that_eat_up_their_exchange_are_closed_with_their_coins()
    {
        // SOL trebles between two reviews.
        using LiveWorld live = Start(new Scene { Funding = _paying, Config = new DejavuConfig { CrowdShare = 0m, StopDrawdown = 0.9m }, Drift = (coin, at) => coin == "SOL" && at >= _day.AddHours(12) ? 2.3 : 1 });
        live.Until(_day.AddHours(11));
        Assert.True(live.Positions[Markets.Perpetual("KUCOIN", "SOL")] < 0m);

        live.Until(_day.AddHours(16.5));
        Assert.Null(live.Strategy.Routes["SOL"]);
        Assert.Equal(0m, live.Unhedged("SOL"));
        Assert.False(live.Positions.ContainsKey(Markets.Spot("SOL")));
    }

    [Fact]
    public void A_past_that_does_not_come_at_first_is_asked_for_again_and_nothing_is_sold_meanwhile()
    {
        Scene scene = new() { Funding = _paying };
        (IDictionary<string, byte[]> memory, Dictionary<MarketKey, decimal> before) = RunUntil(scene, 11);
        Dictionary<string, double> undisturbed;
        using (LiveWorld other = new(Directory.CreateDirectory(Path.Combine(_directory, "undisturbed")).FullName, scene, _day.AddHours(10)))
        {
            other.Until(_day.AddHours(24.5));
            undisturbed = other.Strategy.CrowdWeights.ToDictionary();
        }

        // Every other market's past is lost the first time, Bitcoin's is not.
        string[] lost = [.. World.Coins.Where((c, i) => i % 2 == 1 && c != "BTC")];
        using LiveWorld again = new(_directory, scene with { Lost = (k, time) => time == 1 && k.Venue.Value == Markets.ClosesVenue && lost.Any(c => Markets.ClosedMarket(k) == Markets.Perpetual(Markets.Hub, c)) }, _day.AddHours(11.25), memory);
        again.Until(_day.AddHours(15.9));
        Assert.True(again.Strategy.LastReview.ToDateTimeOffset() > _day.AddHours(11.25), "it never looked");
        Assert.Equal(before.Where(p => lost.Any(c => p.Key == Markets.Perpetual(Markets.Hub, c))), before.Keys.Where(k => lost.Any(c => k == Markets.Perpetual(Markets.Hub, c))).ToDictionary(k => k, k => again.Positions.GetValueOrDefault(k)));

        again.Until(_day.AddHours(24.5));
        Assert.Equal(undisturbed, again.Strategy.CrowdWeights.ToDictionary());
    }

    [Fact]
    public void An_exchange_whose_payments_are_not_known_keeps_its_pairs()
    {
        Scene scene = new() { Funding = _paying, Config = new DejavuConfig { CrowdShare = 0m } };
        (IDictionary<string, byte[]> memory, _) = RunUntil(scene, 11);

        using LiveWorld again = new(_directory, scene with { Lost = (k, _) => k.Venue.Value == "KUCOIN" }, _day.AddHours(11.25), memory);
        again.Until(_day.AddHours(24.5));
        Assert.True(again.Strategy.LastReview.ToDateTimeOffset() > _day.AddHours(24), "it waits for ever");
        Assert.Equal("KUCOIN", again.Strategy.Routes["SOL"]);
        Assert.True(again.Positions[Markets.Perpetual("KUCOIN", "SOL")] < 0m);
    }

    [Fact]
    public void A_coin_that_trades_is_not_dead_however_long_its_closed_price_is_missing()
    {
        MarketKey crowded = Markets.Perpetual(Markets.Hub, "DDD");
        using LiveWorld live = Start(new Scene { Missing = (m, at) => m == crowded && at >= _day.AddHours(16) });
        live.Until(_day.AddHours(15.9));
        double weight = live.Strategy.CrowdWeights["DDD"];
        live.Until(_day.AddHours(32.5));

        Assert.True(live.Positions[crowded] < 0m, "it was sold");
        Assert.Equal(weight, live.Strategy.CrowdWeights["DDD"]);
    }

    [Fact]
    public void Asleep_between_the_shorts_and_their_coins_it_buys_the_coins_on_waking()
    {
        using LiveWorld live = Start(new Scene { Funding = _paying, Config = new DejavuConfig { CrowdShare = 0m } });
        while (live.Fills.Count == 0 && live.Now < _day.AddHours(11))
        {
            live.Until(live.Now.AddSeconds(5));
        }

        Assert.NotEqual(0m, live.Unhedged("SOL"));
        live.Sleep(live.Now.AddHours(5));
        live.Until(live.Now.AddMinutes(3));
        Assert.All(new[] { "SOL", "XRP", "ETH", "BNB" }, coin => Assert.Equal(0m, live.Unhedged(coin)));
    }

    [Fact]
    public void Prices_out_of_step_do_not_raise_the_peak()
    {
        using LiveWorld live = Start(new Scene { Funding = _paying, Config = new DejavuConfig { CrowdShare = 0m }, Drift = (_, at) => at >= _day.AddHours(15.5) ? 1.1 : 1, Silent = (m, at) => m.Venue.Value == "KUCOIN" && at >= _day.AddHours(15) && at < _day.AddHours(17) });
        live.Until(_day.AddHours(15.9));
        Assert.True(live.Total > 1_010_000m, "nothing was out of step");
        live.Until(_day.AddHours(24.5));

        Assert.True(live.Strategy.LastReview.ToDateTimeOffset() > _day.AddHours(24));
        Assert.DoesNotContain(Peaks(live), p => p > 1_005_000m);
    }

    [Fact]
    public void A_transfer_told_of_twice_after_a_crash_does_not_stop_it_for_good()
    {
        Scene scene = new() { Funding = _paying, Config = new DejavuConfig { StopDrawdown = 0.05m } };
        IDictionary<string, byte[]> memory;
        using (LiveWorld live = Start(scene))
        {
            live.Until(_day.AddHours(16).AddSeconds(-5));
            memory = live.Memory();
            live.Until(_day.AddHours(16).AddSeconds(5));
        }

        using LiveWorld again = new(_directory, scene with { Silent = (m, at) => m.Venue.Value == "BYBIT" && at < _day.AddHours(16.1) }, _day.AddHours(16).AddSeconds(40), memory);
        again.Until(_day.AddHours(24.5));
        Assert.False(again.Strategy.Stopped);
        Assert.NotEmpty(again.Positions);
    }

    [Theory]
    [InlineData(0)] // the decision is due
    [InlineData(80)] // the shorts are sold and their coins are not bought yet
    public void While_prices_come_late_nothing_is_sent_and_then_everything_at_once(int second)
    {
        // Bybit and one coin have gone quiet as well. That alone is no reason to wait.
        DateTimeOffset late = _day.AddHours(24).AddSeconds(second), current = _day.AddHours(24).AddMinutes(6);
        using LiveWorld live = Start(new Scene
        {
            Funding = _paying,
            Config = new DejavuConfig { CrowdShare = 0m },
            Delay = Late(late, current),
            Silent = (m, at) => (m.Venue.Value == "BYBIT" || m == Markets.Perpetual(Markets.Hub, "DDD")) && at >= _day.AddHours(24).AddMinutes(-2),
        });
        live.Until(late.AddSeconds(5));
        live.Fills.Clear();
        live.Until(current.AddSeconds(-5));
        Assert.Empty(live.Fills);

        live.Until(current.AddMinutes(1));
        Assert.NotEmpty(live.Fills);
        Assert.True(live.Positions[Markets.Perpetual("KUCOIN", "DOGE")] < 0m);
        Assert.Equal(0m, live.Unhedged("DOGE"));
    }

    [Fact]
    public void A_loss_that_only_late_prices_still_show_does_not_stop_it_for_good()
    {
        // Two coins the book is short treble for less than a minute after the close.
        DateTimeOffset close = _day.AddHours(16);
        using LiveWorld live = Start(new Scene
        {
            Config = new DejavuConfig { RouterShare = 0m, CrowdShare = 1m, StopDrawdown = 0.03m },
            Drift = (coin, at) => coin is "CCC" or "DDD" && at > close && at < close.AddSeconds(50) ? 3 : 1,
            Delay = Late(close, close.AddMinutes(6)),
        });
        live.Until(close.AddMinutes(10));

        Assert.True(live.Strategy.LastReview.ToDateTimeOffset() > close, "it never looked");
        Assert.False(live.Strategy.Stopped);
    }

    // Nothing gets through at first, and then what comes in is 45 seconds old.
    private static Func<DateTimeOffset, TimeSpan> Late(DateTimeOffset from, DateTimeOffset until) =>
        now => now <= from || now >= until ? TimeSpan.Zero : TimeSpan.FromSeconds(Math.Min(45, (now - from).TotalSeconds));

    [Fact]
    public void Prices_that_are_always_late_hold_it_up_for_ten_minutes_and_not_for_ever()
    {
        // What a computer whose clock runs four seconds ahead sees.
        using LiveWorld live = Start(new Scene { Funding = _paying, Delay = _ => TimeSpan.FromSeconds(4) });
        live.Until(_day.AddHours(24.5));

        Assert.True(live.Strategy.LastReview.ToDateTimeOffset() > _day.AddHours(24), "it waits for ever");
        Assert.All(new[] { "SOL", "XRP" }, coin => Assert.Equal("KUCOIN", live.Strategy.Routes[coin]));
        Assert.True(live.Positions[Markets.Spot("SOL")] > 0m);
    }

    [Fact]
    public void When_only_Binance_is_late_nothing_is_bought_there_at_the_old_price()
    {
        DateTimeOffset silent = _day.AddHours(24).AddSeconds(45), back = silent.AddMinutes(5);
        using LiveWorld live = Start(new Scene { Funding = _paying, Silent = (m, at) => m.Venue.Value == Markets.Hub && at >= silent && at < back });
        live.Until(silent);
        live.Fills.Clear();
        live.Until(back.AddSeconds(-5));
        Assert.Empty(live.Fills);

        live.Until(back.AddMinutes(3));
        Assert.Equal("KUCOIN", live.Strategy.Routes["DOGE"]);
        Assert.NotEmpty(live.Fills);
    }

    private (IDictionary<string, byte[]> Memory, Dictionary<MarketKey, decimal> Positions) RunUntil(Scene scene, double hour)
    {
        using LiveWorld live = Start(scene);
        live.Until(_day.AddHours(hour));
        return (live.Memory(), live.Positions);
    }

    private LiveWorld Start(Scene scene) => new(_directory, scene, _day.AddHours(10));

    private static IEnumerable<decimal> Peaks(LiveWorld live) => [System.Text.Json.JsonDocument.Parse(live.Memory()["book"]).RootElement.GetProperty("Peak").GetDecimal()];
}
