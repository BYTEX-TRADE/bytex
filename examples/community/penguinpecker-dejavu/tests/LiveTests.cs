using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Timing;
using Bytex.Core.Trading;
using Bytex.Core.TradingRuntime;

namespace Penguinpecker.Dejavu.Tests;

public sealed class LiveTests : IDisposable
{
    private static readonly DateTimeOffset _midnight = new(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
    private readonly string _directory = Directory.CreateTempSubdirectory("dejavu").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    // ----- Asking the exchanges -----

    [Fact]
    public async Task An_exchange_that_says_too_many_is_left_alone_until_it_said()
    {
        Web web = new((_, count) => count == 1 ? Web.Answer(HttpStatusCode.TooManyRequests, "{}", retryAfter: 1) : Web.Answer(HttpStatusCode.OK, "[]"));
        Asker asker = new(new HttpClient(web), TimeSpan.FromMilliseconds(50), CancellationToken.None);

        await asker.AskAsync("https://busy.example/a", null);
        await Task.WhenAll(asker.AskAsync("https://busy.example/b", null), asker.AskAsync("https://busy.example/c", null));

        TimeSpan silence = web.Asked[1].At - web.Asked[0].At;
        Assert.True(silence >= TimeSpan.FromSeconds(1), $"it asked again after {silence}");
    }

    [Fact]
    public async Task Questions_already_waiting_are_not_asked_during_a_ban()
    {
        Web web = new((_, _) => Web.Answer((HttpStatusCode)418, "{}", retryAfter: 30));
        using CancellationTokenSource stop = new();
        Asker asker = new(new HttpClient(web), TimeSpan.FromSeconds(1), stop.Token);

        Task[] questions = [.. Enumerable.Range(0, 60).Select(i => asker.AskAsync("https://busy.example/" + i, null))];
        await Task.Delay(TimeSpan.FromSeconds(4)); // enough for all sixty turns
        Assert.InRange(web.Asked.Count, 1, 5);

        await stop.CancelAsync();
        await Task.WhenAll(questions).ContinueWith(_ => { }, TaskScheduler.Default);
    }

    [Fact]
    public async Task An_exchange_that_does_not_answer_is_not_waited_for_by_every_question()
    {
        Web web = new((_, _) => throw new TaskCanceledException());
        Asker asker = new(new HttpClient(web), TimeSpan.FromMilliseconds(100), CancellationToken.None);

        for (int i = 0; i < 10; i++)
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => asker.AskAsync("https://silent.example/" + i, null));
        }

        Assert.Equal(2, web.Asked.Count);

        // Nor by those that stand in line for it: Hyperliquid is asked one thing at a time.
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Assert.ThrowsAsync<HttpRequestException>(() => asker.AskAsync("https://line.example/" + i, "{}"))));
        Assert.Equal(4, web.Asked.Count);
    }

    [Fact]
    public async Task A_ranking_of_all_coins_survives_a_dropped_connection()
    {
        Web web = new((_, count) => count <= 4 ? throw new HttpRequestException("Connection reset") : Web.Answer(HttpStatusCode.OK, "[]"));
        Asker asker = new(new HttpClient(web), TimeSpan.FromMilliseconds(5), CancellationToken.None, patient: true);

        string[] answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(i => asker.AskAsync("https://hiccup.example/" + i, null)));
        Assert.All(answers, a => Assert.Equal("[]", a));
    }

    [Fact]
    public async Task A_ban_of_an_hour_is_not_sat_out()
    {
        Web web = new((_, _) => Web.Answer((HttpStatusCode)418, "{}", retryAfter: 3600));
        Asker asker = new(new HttpClient(web), TimeSpan.FromMilliseconds(5), CancellationToken.None);

        await Assert.ThrowsAsync<HttpRequestException>(() => asker.AskAsync("https://banned.example/", null)).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(web.Asked);
    }

    [Fact]
    public async Task A_refusal_dressed_as_a_success_is_asked_again()
    {
        Web web = new((_, count) => Web.Answer(HttpStatusCode.OK, count == 1 ? "{\"retCode\":10006,\"retMsg\":\"Too many visits!\"}" : "{\"retCode\":0}"));

        Assert.Equal("{\"retCode\":0}", await new Asker(new HttpClient(web), TimeSpan.FromMilliseconds(5), CancellationToken.None).AskAsync("https://bybit.example/x", null));
    }

    [Fact]
    public async Task A_wrong_question_is_not_repeated()
    {
        Web web = new((_, _) => Web.Answer(HttpStatusCode.BadRequest, "no such market"));

        await Assert.ThrowsAsync<HttpRequestException>(() => new Asker(new HttpClient(web), TimeSpan.FromMilliseconds(5), CancellationToken.None).AskAsync("https://x.example/x", null));
        Assert.Single(web.Asked);
    }

    [Fact]
    public async Task Two_four_hour_bars_of_Bybit_make_one_of_eight_and_a_lone_one_makes_none()
    {
        long t = _midnight.ToUnixTimeMilliseconds(), four = 4 * 3_600_000L;
        string rows = string.Join(',', new[] { (t, "10", "12", "9", "11"), (t + four, "11", "15", "10", "14"), (t + (2 * four), "14", "16", "13", "15") }
            .Select(r => $"[\"{r.Item1}\",\"{r.Item2}\",\"{r.Item3}\",\"{r.Item4}\",\"{r.Item5}\",\"100\",\"1000\"]"));
        Exchanges exchanges = new((_, _) => Task.FromResult($"{{\"retCode\":0,\"result\":{{\"list\":[{rows}]}}}}"));

        Candle candle = Assert.Single(await exchanges.ClosesAsync(Markets.Perpetual("BYBIT", "ETH"), t, t + (4 * four)));

        Assert.Equal(new Candle(t + (2 * four), 15m, 9m, 14m, 200m, 2000m), candle);
    }

    [Theory]
    [InlineData("BINANCE", "BTC", "bx-market:v2/BINANCE/BTCUSDT-PERP")]
    [InlineData("BYBIT", "BTC", "bx-market:v2/BYBIT/BTCUSDT-PERP")]
    [InlineData("KUCOIN", "BTC", "bx-market:v2/KUCOIN/XBTUSDT-PERP")]
    [InlineData("KUCOIN", "ETH", "bx-market:v2/KUCOIN/ETHUSDT-PERP")]
    [InlineData("HYPERLIQUID", "BTC", "bx-market:v2/HYPERLIQUID/BTC-PERP")]
    public void Every_exchange_is_called_by_its_own_names(string venue, string coin, string name)
    {
        MarketKey market = Markets.Perpetual(venue, coin);

        Assert.Equal(name, market.Value);
        Assert.Equal(market, Markets.ClosedMarket(Markets.Closes(market)));
    }

    // ----- The feed -----

    [Fact]
    public async Task Each_payment_is_published_once_also_across_a_restart_and_Bitcoin_closes_last()
    {
        // The feed starts a minute before midnight. At midnight a bar closes and two exchanges settle.
        TestClock clock = new(UnixNanos.FromDateTimeOffset(_midnight.AddMinutes(-1)));
        string state = Path.Combine(_directory, "feed.json");
        Collector first = await FeedAsync(clock, state, () => clock.SetTime(UnixNanos.FromDateTimeOffset(_midnight.AddSeconds(30))), c => c.Data.OfType<Bar>().Any());

        FundingRateUpdate[] paid = [.. first.Data.OfType<FundingRateUpdate>()];
        Assert.Equal(["bx-market:v2/BINANCE/BTCUSDT-PERP", "bx-market:v2/BINANCE/OLDUSDT-PERP", "bx-market:v2/HYPERLIQUID/BTC-PERP"], paid.Select(p => p.MarketKey.Value).Order(StringComparer.Ordinal));
        Assert.Equal(Markets.Closes(Markets.Perpetual("BINANCE", "BTC")), first.Data.OfType<Bar>().Last().CandleSeries.MarketKey);
        Assert.Contains(first.Data.OfType<Bar>(), b => b.CandleSeries.MarketKey == Markets.Crowd("BTC") && b.Close.Value == 2m);

        // Restarted two hours later, Hyperliquid has paid twice more. The feed tells of those, and of the last day once again.
        clock.SetTime(UnixNanos.FromDateTimeOffset(_midnight.AddHours(2).AddSeconds(30)));
        Collector second = await FeedAsync(clock, state, () => { }, c => c.Data.OfType<FundingRateUpdate>().Any());
        Assert.Equal([0, 1, 2], second.Data.OfType<FundingRateUpdate>().Where(p => p.MarketKey.Venue.Value == "HYPERLIQUID").Select(p => (int)(p.EventTime.ToDateTimeOffset() - _midnight).TotalHours));
    }

    [Fact]
    public async Task A_coin_that_left_the_list_keeps_its_prices_and_payments_but_not_its_crowd()
    {
        TestClock clock = new(UnixNanos.FromDateTimeOffset(_midnight.AddMinutes(-1)));
        Collector heard = await FeedAsync(clock, null, () => clock.SetTime(UnixNanos.FromDateTimeOffset(_midnight.AddSeconds(30))), c => c.Data.OfType<Bar>().Any());

        MarketKey left = Markets.Perpetual("BINANCE", "OLD");
        Assert.Contains(heard.Data.OfType<Bar>(), b => b.CandleSeries.MarketKey == Markets.Closes(left));
        Assert.Contains(heard.Data.OfType<FundingRateUpdate>(), p => p.MarketKey == left);
        Assert.DoesNotContain(heard.Data.OfType<Bar>(), b => b.CandleSeries.MarketKey == Markets.Crowd("OLD"));
    }

    [Fact]
    public async Task Started_just_after_a_close_it_still_publishes_it()
    {
        TestClock clock = new(UnixNanos.FromDateTimeOffset(_midnight.AddSeconds(5)));
        Collector heard = await FeedAsync(clock, null, () => clock.SetTime(UnixNanos.FromDateTimeOffset(_midnight.AddSeconds(30))), c => c.Data.OfType<Bar>().Any());

        Assert.Contains(heard.Data.OfType<Bar>(), b => b.CandleSeries.MarketKey == Markets.Closes(Markets.Perpetual("BINANCE", "BTC")) && b.EventTime.ToDateTimeOffset() == _midnight);
    }

    [Fact]
    public async Task After_an_outage_the_payments_still_come_before_the_closed_prices()
    {
        TestClock clock = new(UnixNanos.FromDateTimeOffset(_midnight.AddMinutes(-1)));
        System.Diagnostics.Stopwatch? away = null;
        Collector heard = await FeedAsync(clock, null, () => { clock.SetTime(UnixNanos.FromDateTimeOffset(_midnight.AddSeconds(30))); away = System.Diagnostics.Stopwatch.StartNew(); }, c => c.Data.OfType<Bar>().Any(),
            request => away is { ElapsedMilliseconds: < 6_000 } ? throw new HttpRequestException("No route to host") : Exchange(request, clock));

        IData[] told = [.. heard.Data];
        Assert.Contains(told, d => d is Bar);
        Assert.Contains(told.TakeWhile(d => d is not Bar), d => d is FundingRateUpdate p && p.MarketKey == Markets.Perpetual("BINANCE", "BTC"));
        Assert.Contains(told.TakeWhile(d => d is not Bar), d => d is FundingRateUpdate p && p.MarketKey == Markets.Perpetual("HYPERLIQUID", "BTC"));
    }

    [Fact]
    public async Task A_question_about_the_past_gets_an_answer_in_time_if_only_that_there_is_none()
    {
        using TradingRuntime runtime = new(new TradingRuntimeConfig { Environment = TradingEnvironment.Sandbox }, new TestClock(UnixNanos.FromDateTimeOffset(_midnight.AddHours(1))));
        Feed feed = new(Feed.Client, new FeedConfig(), runtime.Services, new Web((_, _) => null), TimeSpan.FromMilliseconds(5));
        Collector collector = new();
        feed.AttachSink(collector);
        UnixNanos now = runtime.Services.Clock.Timestamp;

        await feed.RequestAsync(new RequestBars(Markets.Series(Markets.Closes(Markets.Perpetual("KUCOIN", "BTC"))), now.Subtract(TimeSpan.FromDays(61)), now, null, Feed.Client, Guid.NewGuid(), now), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(Assert.Single(collector.Answers).Error);
    }

    [Theory]
    [InlineData("hangs")]
    [InlineData("never answers")]
    [InlineData("bans")]
    [InlineData("nonsense")]
    [InlineData("refuses")]
    public async Task One_exchange_in_trouble_does_not_silence_the_others(string trouble)
    {
        TestClock clock = new(UnixNanos.FromDateTimeOffset(_midnight.AddMinutes(-1)));
        Collector heard = await FeedAsync(clock, null, () => clock.SetTime(UnixNanos.FromDateTimeOffset(_midnight.AddSeconds(30))), c => c.Data.OfType<Bar>().Any(), request =>
            request.RequestUri!.Host != "api.hyperliquid.xyz" ? Exchange(request, clock) : trouble switch
            {
                "hangs" => throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout"),
                "never answers" => null!,
                "bans" => Web.Answer((HttpStatusCode)418, "{}", retryAfter: 3600),
                "nonsense" => Web.Answer(HttpStatusCode.OK, "[{\"time\":" + _midnight.ToUnixTimeMilliseconds() + ",\"fundingRate\":\"\",\"t\":null}]"),
                _ => Web.Answer(HttpStatusCode.ServiceUnavailable, "down"),
            });

        Assert.Contains(heard.Data.OfType<FundingRateUpdate>(), p => p.MarketKey == Markets.Perpetual("BINANCE", "BTC"));
        Assert.Contains(heard.Data.OfType<Bar>(), b => b.CandleSeries.MarketKey == Markets.Closes(Markets.Perpetual("BINANCE", "BTC")));
    }

    private static async Task<Collector> FeedAsync(TestClock clock, string? state, Action then, Func<Collector, bool> until, Func<HttpRequestMessage, HttpResponseMessage>? exchange = null)
    {
        using TradingRuntime runtime = new(new TradingRuntimeConfig { Environment = TradingEnvironment.Sandbox }, clock);
        Feed feed = new(Feed.Client, new FeedConfig { Coins = ["BTC"], RouterCoins = ["BTC"], Leaving = ["OLD"], Venues = ["BINANCE", "HYPERLIQUID"], StateFile = state }, runtime.Services, new Web((request, _) => exchange is null ? Exchange(request, clock) : exchange(request)), TimeSpan.FromMilliseconds(5));
        Collector collector = new();
        feed.AttachSink(collector);
        await feed.ConnectAsync(CancellationToken.None);
        await Task.Delay(200);
        then();
        for (int i = 0; i < 100 && !until(collector); i++)
        {
            await Task.Delay(100);
        }

        await Task.Delay(300);
        await feed.DisconnectAsync(CancellationToken.None);
        return collector;
    }

    // A small exchange: it settles Binance at midnight, Hyperliquid every hour, and knows nothing of the future.
    private static HttpResponseMessage Exchange(HttpRequestMessage request, TestClock clock)
    {
        long now = clock.Timestamp.ToMilliseconds(), midnight = _midnight.ToUnixTimeMilliseconds(), slot = Markets.SlotMilliseconds;
        string url = request.RequestUri!.ToString(), body = request.Content?.ReadAsStringAsync().Result ?? "";
        long From(string name) => long.Parse(System.Text.RegularExpressions.Regex.Match(url + body, name + "\"?[=:](\\d+)").Groups[1].Value, CultureInfo.InvariantCulture);
        if (url.Contains("fundingRate", StringComparison.Ordinal))
        {
            return Web.Answer(HttpStatusCode.OK, now >= midnight && From("startTime") <= midnight ? $"[{{\"fundingTime\":{midnight},\"fundingRate\":\"0.0001\"}}]" : "[]");
        }

        if (body.Contains("fundingHistory", StringComparison.Ordinal))
        {
            long from = From("startTime");
            return Web.Answer(HttpStatusCode.OK, "[" + string.Join(',', Enumerable.Range(0, 5).Select(h => midnight + (h * 3_600_000L)).Where(t => t >= from && t <= now).Select(t => $"{{\"time\":{t},\"fundingRate\":\"0.00001\"}}")) + "]");
        }

        if (url.Contains("klines", StringComparison.Ordinal))
        {
            return Web.Answer(HttpStatusCode.OK, $"[[{midnight - slot},\"10\",\"11\",\"9\",\"10.5\",\"100\",{midnight - 1},\"1050\"]]");
        }

        if (body.Contains("candleSnapshot", StringComparison.Ordinal))
        {
            return Web.Answer(HttpStatusCode.OK, $"[{{\"t\":{midnight - slot},\"h\":\"11\",\"l\":\"9\",\"c\":\"10.5\",\"v\":\"100\"}}]");
        }

        if (url.Contains("globalLongShortAccountRatio", StringComparison.Ordinal))
        {
            return Web.Answer(HttpStatusCode.OK, "[" + string.Join(',', Enumerable.Range(1, 96).Select(i => $"{{\"timestamp\":{midnight - (i * 300_000L)},\"longShortRatio\":\"2.0\"}}")) + "]");
        }

        // Deribit is shut. The rest has to work without it.
        return Web.Answer(HttpStatusCode.BadRequest, "{\"error\":{\"message\":\"method_switched_off_by_admin\"}}");
    }

    // ----- The paper exchange -----

    [Fact]
    public async Task A_paper_account_comes_back_with_its_money_and_positions_and_the_strategy_owns_them_again()
    {
        string state = Path.Combine(_directory, "KUCOIN.json");
        MarketKey market = Markets.Perpetual("KUCOIN", "ETH");
        decimal cash;
        using (PaperNode node = await PaperNode.StartAsync("KUCOIN", state, market))
        {
            node.Quote(market, 99.9m, 100m, 1000m);
            node.Trader.Buy(market, 5m);
            node.Settle(market, 0.001m);
            Assert.Equal(5m, node.Runtime.Portfolio.NetPosition(market));
            cash = node.Cash;
            Assert.Equal(100_000m - (5m * 100m * 0.0005m) - (5m * 99.9m * 0.001m), cash, 4); // the fee, then funding on what is held, valued at the bid
        }

        using PaperNode again = await PaperNode.StartAsync("KUCOIN", state, market);
        Assert.Equal(cash, again.Cash);
        Assert.Equal(5m, again.Runtime.Portfolio.NetPosition(market));
        Position position = Assert.Single(again.Runtime.Cache.PositionsOpen());
        Assert.Equal(100m, position.AvgPxOpen);
        Assert.Equal(again.Trader.StrategyId, position.StrategyId);

        // Closing it pays out against the old price, so the account ends where it would have without the restart.
        again.Quote(market, 110m, 110.1m, 1000m);
        again.Trader.Sell(market, 5m);
        Assert.Empty(again.Runtime.Cache.PositionsOpen());
        Assert.Equal(cash + (5m * 10m) - (5m * 110m * 0.0005m), again.Cash, 4);
    }

    [Fact]
    public async Task What_was_due_while_the_program_was_off_is_booked_once_when_there_is_a_price()
    {
        string state = Path.Combine(_directory, "HYPERLIQUID.json");
        MarketKey market = Markets.Perpetual("HYPERLIQUID", "ETH");
        decimal cash;
        using (PaperNode node = await PaperNode.StartAsync("HYPERLIQUID", state, market))
        {
            node.Quote(market, 100m, 100.1m, 1000m);
            node.Trader.Sell(market, 10m);
            node.At(_midnight.AddHours(1));
            node.Settle(market, 0.001m, _midnight.AddHours(1));
            cash = node.Cash;
        }

        using PaperNode again = await PaperNode.StartAsync("HYPERLIQUID", state, market);
        again.At(_midnight.AddHours(3.5));
        foreach (int hour in new[] { 1, 2, 3 }) // the feed tells of the last day again
        {
            again.Settle(market, 0.001m, _midnight.AddHours(hour));
        }

        Assert.Equal(cash, again.Cash);
        again.Quote(market, 100m, 100.1m, 1000m);
        Assert.Equal(cash + 2m, again.Cash, 4);
        again.Settle(market, 0.001m, _midnight.AddHours(3));
        Assert.Equal(cash + 2m, again.Cash, 4);
    }

    [Fact]
    public async Task A_payment_that_comes_late_is_not_charged_to_a_position_opened_after_it()
    {
        MarketKey market = Markets.Perpetual("KUCOIN", "ETH");
        using PaperNode node = await PaperNode.StartAsync("KUCOIN", null, market);
        node.At(_midnight.AddMinutes(1));
        node.Quote(market, 100m, 100.1m, 1000m);
        node.Trader.Buy(market, 10m);
        decimal cash = node.Cash;
        node.Settle(market, 0.01m, _midnight);

        Assert.Equal(cash, node.Cash);
    }

    [Fact]
    public async Task A_contract_that_ended_while_the_program_was_off_is_paid_out_at_its_last_price()
    {
        string state = Path.Combine(_directory, "BINANCE.json");
        MarketKey gone = Markets.Perpetual("BINANCE", "ETH"), stays = Markets.Perpetual("BINANCE", "SOL");
        decimal cash;
        using (PaperNode node = await PaperNode.StartAsync([("BINANCE", state)], gone, stays))
        {
            node.Quote(gone, 99.9m, 100m, 1000m);
            node.Trader.Buy(gone, 10m);
            node.Quote(gone, 59.9m, 60.1m, 1000m);
            node.Settle(gone, 0m, _midnight.AddSeconds(1)); // anything that makes the account write itself down
            cash = node.Cash;
        }

        using PaperNode again = await PaperNode.StartAsync([("BINANCE", state)], stays);
        again.Quote(stays, 10m, 10.1m, 1000m);
        Assert.Empty(again.Runtime.Cache.PositionsOpen());
        Assert.Equal(cash - (10m * 40m), again.Cash, 4);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Its_last_price_is_remembered_and_paid_also_over_two_restarts(bool endedInBetween)
    {
        string state = Path.Combine(_directory, "BINANCE.json");
        MarketKey gone = Markets.Perpetual("BINANCE", "ETH"), stays = Markets.Perpetual("BINANCE", "SOL");
        decimal cash;
        using (PaperNode node = await PaperNode.StartAsync([("BINANCE", state)], gone, stays))
        {
            node.Quote(gone, 99.9m, 100m, 1000m);
            node.Trader.Buy(gone, 10m);
            node.Quote(gone, 59.9m, 60.1m, 1000m);
            node.Settle(gone, 0m, _midnight.AddSeconds(1));
            cash = node.Cash;
        }

        using (PaperNode node = await PaperNode.StartAsync([("BINANCE", state)], endedInBetween ? [gone, stays] : [stays]))
        {
            node.Settle(stays, 0m, _midnight.AddHours(-1)); // an old payment told again: the account is written down before any price came
            if (endedInBetween)
            {
                node.Quote(stays, 10m, 10.1m, 1000m);
            }
        }

        using PaperNode again = await PaperNode.StartAsync([("BINANCE", state)], stays);
        again.Quote(stays, 10m, 10.1m, 1000m);
        Assert.Empty(again.Runtime.Cache.PositionsOpen());
        Assert.Equal(cash - (10m * 40m), again.Cash, 4);
    }

    [Fact]
    public async Task An_order_book_that_stopped_moving_does_not_decide_a_price()
    {
        MarketKey market = Markets.Perpetual("BYBIT", "ETH");
        using PaperNode node = await PaperNode.StartAsync("BYBIT", null, market);
        node.Book(market, 99.9m, 100m);
        node.At(_midnight.AddHours(1));
        node.Quote(market, 119.9m, 120m, 1000m);
        node.Trader.Buy(market, 1m);

        Assert.Equal(120m, Assert.Single(node.Runtime.Cache.PositionsOpen()).AvgPxOpen);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_account_that_cannot_carry_its_losses_is_liquidated_also_after_a_restart(bool restart)
    {
        string state = Path.Combine(_directory, "KUCOIN.json");
        MarketKey market = Markets.Perpetual("KUCOIN", "ETH");
        PaperNode node = await PaperNode.StartAsync("KUCOIN", state, market);
        node.Quote(market, 100m, 100.1m, 100_000m);
        node.Trader.Sell(market, 1000m);
        if (restart)
        {
            node.Dispose();
            node = await PaperNode.StartAsync("KUCOIN", state, market);
        }

        node.Quote(market, 199m, 199.1m, 100_000m);
        node.Quote(market, 230m, 230.1m, 100_000m);
        Assert.Empty(node.Runtime.Cache.PositionsOpen());
        node.Dispose();
    }

    [Fact]
    public async Task The_same_coin_on_two_exchanges_comes_back_on_both()
    {
        MarketKey[] markets = [Markets.Perpetual("KUCOIN", "ETH"), Markets.Perpetual("BYBIT", "ETH")];
        decimal[] sizes = [3m, 7m], prices = [99.9m, 50m];
        for (int i = 0; i < 2; i++)
        {
            using PaperNode node = await PaperNode.StartAsync(markets[i].Venue.Value, Path.Combine(_directory, markets[i].Venue.Value + ".json"), markets[i]);
            node.Quote(markets[i], prices[i], prices[i] + 0.1m, 1000m);
            node.Trader.Sell(markets[i], sizes[i]);
        }

        using PaperNode both = await PaperNode.StartAsync([.. markets.Select(m => (m.Venue.Value, Path.Combine(_directory, m.Venue.Value + ".json")))], markets);

        Assert.Equal(2, both.Runtime.Cache.PositionsOpen().Count);
        for (int i = 0; i < 2; i++)
        {
            Assert.Equal(-sizes[i], both.Runtime.Portfolio.NetPosition(markets[i]));
            Order opened = Assert.Single(both.Runtime.Cache.Orders(), o => o.MarketKey == markets[i]);
            Assert.StartsWith("RESTORED-" + markets[i].Venue, opened.ClientOrderId.Value, StringComparison.Ordinal); // not patched up by the engine afterwards
        }
    }

    [Fact]
    public async Task What_the_best_price_does_not_cover_is_not_filled_and_does_not_linger()
    {
        MarketKey market = Markets.Perpetual("BYBIT", "ETH");
        using PaperNode node = await PaperNode.StartAsync("BYBIT", null, market);
        node.Quote(market, 99.9m, 100m, 2m);
        node.Trader.Buy(market, 5m);

        Assert.Equal(2m, node.Runtime.Portfolio.NetPosition(market));
        Assert.Empty(node.Runtime.Cache.OrdersOpen());
    }

    /// <summary>A trading runtime with paper exchanges connected the way a node connects them.</summary>
    private sealed class PaperNode : IDisposable
    {
        private readonly TestClock _clock = new(UnixNanos.FromDateTimeOffset(_midnight));

        private PaperNode() => Runtime = new TradingRuntime(new TradingRuntimeConfig { Environment = TradingEnvironment.Sandbox }, _clock);

        public TradingRuntime Runtime { get; }

        public Trader Trader { get; private set; } = null!;

        public decimal Cash => Runtime.Portfolio.Account(Runtime.Cache.Instruments().First().Venue)!.BalanceTotal(Currencies.USDT)!.Value.Amount;

        public static Task<PaperNode> StartAsync(string venue, string? state, MarketKey market) => StartAsync([(venue, state)], market);

        public static async Task<PaperNode> StartAsync((string Venue, string? State)[] venues, params MarketKey[] markets)
        {
            PaperNode node = new();
            foreach (MarketKey market in markets)
            {
                node.Runtime.Cache.AddInstrument(new CryptoPerpetual(new InstrumentSpec
                {
                    Id = market, AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Swap, BaseCurrency = Currencies.ETH, QuoteCurrency = Currencies.USDT,
                    PricePrecision = 2, PriceIncrement = new Price(0.01m, 2), SizePrecision = 3, SizeIncrement = new Quantity(0.001m, 3), MarginInit = 0.02m, MarginMaint = 0.01m, MakerFee = 0.0005m, TakerFee = 0.0005m,
                }));
            }

            node.Trader = new Trader(markets);
            node.Runtime.ModuleHost.AddStrategy(node.Trader);
            foreach ((string venue, string? state) in venues)
            {
                PaperExchange exchange = new(new ClientId(venue + "-PAPER"), new PaperExchangeConfig { Venue = venue, StartingBalance = "100000 USDT", StateFile = state }, node.Runtime.Services);
                node.Runtime.OrderCoordinator.RegisterClient(exchange);
                await exchange.ConnectAsync(CancellationToken.None);
                node.Runtime.OrderCoordinator.ReconcileMassStatus((await exchange.GenerateMassStatusAsync(null, CancellationToken.None))!);
            }

            node.Runtime.Start();
            return node;
        }

        public void Quote(MarketKey market, decimal bid, decimal ask, decimal size)
        {
            Instrument instrument = Runtime.Cache.Instrument(market)!;
            Runtime.MarketDataService.OnData(new QuoteTick(market, instrument.MakePrice(bid), instrument.MakePrice(ask), instrument.MakeQuantity(size), instrument.MakeQuantity(size), _clock.Timestamp, _clock.Timestamp));
        }

        public void At(DateTimeOffset now) => _clock.SetTime(UnixNanos.FromDateTimeOffset(now));

        public void Settle(MarketKey market, decimal rate, DateTimeOffset? due = null) =>
            Runtime.MarketDataService.OnData(new FundingRateUpdate(market, rate, null, due is { } at ? UnixNanos.FromDateTimeOffset(at) : _clock.Timestamp, _clock.Timestamp));

        public void Book(MarketKey market, decimal bid, decimal ask)
        {
            Instrument instrument = Runtime.Cache.Instrument(market)!;
            OrderBookDelta Level(OrderSide side, decimal price, ulong id) => new(market, BookAction.Update, new BookOrder(side, instrument.MakePrice(price), instrument.MakeQuantity(100m), id), RecordFlags.None, 1, _clock.Timestamp, _clock.Timestamp);
            Runtime.MarketDataService.OnData(new OrderBookDeltas(market, [Level(OrderSide.Buy, bid, 1), Level(OrderSide.Sell, ask, 2)], RecordFlags.Last, 1, _clock.Timestamp, _clock.Timestamp));
        }

        public void Dispose() => Runtime.Dispose();
    }

    private sealed class Trader(MarketKey[] markets) : Strategy(new StrategyConfig { StrategyId = new StrategyId("Trader-001"), ExternalOrderClaims = markets })
    {
        public void Buy(MarketKey market, decimal quantity) => Send(market, OrderSide.Buy, quantity);

        public void Sell(MarketKey market, decimal quantity) => Send(market, OrderSide.Sell, quantity);

        private void Send(MarketKey market, OrderSide side, decimal quantity) =>
            SubmitOrder(OrderFactory.Market(market, side, Cache.Instrument(market)!.MakeQuantity(quantity), TimeInForce.Ioc));
    }

    private sealed class Collector : IDataClientSink
    {
        public ConcurrentQueue<IData> Data { get; } = new();

        public ConcurrentQueue<DataResponse> Answers { get; } = new();

        public void OnData(IData data) => Data.Enqueue(data);

        public void OnInstrument(Instrument instrument)
        {
        }

        public void OnResponse(DataResponse response) => Answers.Enqueue(response);

        public void OnConnected(ClientId clientId)
        {
        }

        public void OnDisconnected(ClientId clientId, string reason)
        {
        }

        public void OnSubscriptionFailed(ClientId clientId, SubscribeCommand command, string reason)
        {
        }
    }

    /// <summary>The internet, as far as a test needs it: it answers what it is told and remembers when it was asked.</summary>
    private sealed class Web(Func<HttpRequestMessage, int, HttpResponseMessage?> answer) : HttpMessageHandler
    {
        private int _count;

        public List<(DateTimeOffset At, string Url)> Asked { get; } = [];

        public static HttpResponseMessage Answer(HttpStatusCode status, string text, int? retryAfter = null)
        {
            HttpResponseMessage response = new(status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
            if (retryAfter is { } seconds)
            {
                response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
            }

            return response;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            int count = Interlocked.Increment(ref _count);
            lock (Asked)
            {
                Asked.Add((DateTimeOffset.UtcNow, request.RequestUri!.ToString()));
            }

            if (answer(request, count) is not { } response)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken); // it took the question and says nothing
                throw new InvalidOperationException();
            }

            response.RequestMessage = request;
            return response;
        }
    }
}
