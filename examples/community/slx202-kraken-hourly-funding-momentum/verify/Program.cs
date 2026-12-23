// SPDX-License-Identifier: Apache-2.0
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bytex.Adapters.Kraken;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;
using Bytex.Data;

namespace Slx202.KrakenMomentum.Verification;

internal static class Program
{
    private static readonly MarketKey Market = MarketKey.Parse("bx-market:v2/KRAKEN/PF_XBTUSD");
    private static readonly CandleSeries Series = CandleSeries.Parse("bx-candle:v2/KRAKEN/PF_XBTUSD/hour/1/last/provider");
    private const long Hour = UnixNanos.NanosPerHour;
    private const string DataHash = "0d230fd2f8525657ff59180906ff8f70f5708caef34de4d4d7bbc1dfd546b09f";
    private const string PriceRateHash = "ae56c1aec9f91aa96e694d9346f68f8780cf7de67cde5dff1c1577e3397ef9d2";

    private static async Task Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        if (args is not ["fetch", _, _] and not ["check", _, _, _, _])
        {
            throw new ArgumentException("Use fetch <config> <workdir> or check <config> <workdir> <bytex.dll> <plugin-dir>.");
        }

        string config = Path.GetFullPath(args[1]);
        string work = Path.GetFullPath(args[2]);
        for (DirectoryInfo? dir = new(work); dir != null; dir = dir.Parent)
        {
            Require(!Path.Exists(Path.Combine(dir.FullName, ".git")), "Use a working directory outside git.");
        }

        BacktestRunConfig run = JsonSerializer.Deserialize<BacktestRunConfig>(
            await File.ReadAllBytesAsync(config), BytexJson.Strict) ?? throw new JsonException();
        Require(run.Data is [{ CandleSeries: var bars }, { MarketKey: var rates }] && bars == Series && rates == Market &&
            run.Data.All(d => d.CatalogPath == "./catalog"), "Expected PF_XBTUSD bars then funding in ./catalog.");
        string cli = args.Length == 5 ? Path.GetFullPath(args[3]) : "";
        string plugins = args.Length == 5 ? Path.GetFullPath(args[4]) : "";
        Directory.CreateDirectory(work);
        Directory.SetCurrentDirectory(work);
        MarketArchive archive = new("./catalog");
        if (args[0] == "fetch")
        {
            await FetchAsync(archive, run);
            return;
        }

        CheckInstrument(archive.Instrument(Market) ?? throw new InvalidDataException("Run fetch first."));
        string snapshot = CheckData(run, await archive.BarsAsync(Series), await archive.FundingRatesAsync(Market));
        string output = Path.GetFullPath(Path.Combine("reports", Guid.NewGuid().ToString("N")));
        byte[] first = await RunCliAsync(cli, plugins, config, run.Engine.RunId, Path.Combine(output, "first"));
        byte[] second = await RunCliAsync(cli, plugins, config, run.Engine.RunId, Path.Combine(output, "second"));
        byte[] reference = TradingBytes(first);
        Require(reference.SequenceEqual(TradingBytes(second)), "CLI replay mismatch.");
        Console.WriteLine($"Raw reports identical: {first.SequenceEqual(second)}. Trading bytes SHA-256 {Hash(reference)}");
        foreach (string file in new[] { "orders", "fills", "positions", "accounts", "funding", "equity_USD" })
        {
            string path = Path.Combine(run.Engine.RunId, file + ".csv");
            byte[] a = await File.ReadAllBytesAsync(Path.Combine(output, "first", path));
            byte[] b = await File.ReadAllBytesAsync(Path.Combine(output, "second", path));
            Require(a.SequenceEqual(b), $"Raw {file} CSV replay mismatch.");
        }
        Console.WriteLine("All six raw CSV files are byte-identical.");

        string submitted = Path.Combine(Path.GetDirectoryName(config)!, "result.json");
        Require(snapshot == DataHash || File.Exists(submitted), "A new volume snapshot needs the submitted report for comparison.");
        if (File.Exists(submitted))
        {
            byte[] saved = await File.ReadAllBytesAsync(submitted);
            Require(Encoding.UTF8.GetString(TradingBytes(saved)).ReplaceLineEndings("\n") ==
                Encoding.UTF8.GetString(reference).ReplaceLineEndings("\n"), "Submitted result differs from this replay.");
            Console.WriteLine("Submitted report matches.");
        }
        await ReplayAsync(run, reference);
        Console.WriteLine($"Verified raw CLI result {Path.Combine(output, "first", run.Engine.RunId, "result.json")}");
    }

    private static async Task FetchAsync(MarketArchive archive, BacktestRunConfig run)
    {
        Require(!Directory.Exists(archive.RootPath) || !Directory.EnumerateFileSystemEntries(archive.RootPath).Any(),
            "Choose a new working directory. The verifier never appends to an existing catalog.");
        using KrakenHttp http = new(new KrakenDataClientConfig { ProductType = KrakenProductType.Futures });
        KrakenFuturesInstrumentProvider provider = new(http);
        await provider.LoadAsync(Market, CancellationToken.None);
        Instrument instrument = provider.Find(Market) ?? throw new InvalidDataException("PF_XBTUSD unavailable.");
        CheckInstrument(instrument);

        // The provider retains the first tier and the count. Validate every other threshold against the same API.
        JsonElement response = await http.GetPublicAsync(KrakenFuturesVenue.InstrumentsPath);
        JsonElement contract = response.GetProperty("instruments").EnumerateArray()
            .Single(x => x.GetProperty("symbol").GetString() == "PF_XBTUSD");
        var levels = contract.GetProperty("marginLevels").EnumerateArray().Select(t => new MarginTierConfig(
            t.GetProperty("numNonContractUnits").GetDecimal(), t.GetProperty("initialMargin").GetDecimal(),
            t.GetProperty("maintenanceMargin").GetDecimal())).ToArray();
        Require(run.Venues.Single().MarginModel is { Kind: "tiered" } model && levels.SequenceEqual(model.Tiers),
            "Kraken's USD schedule differs from backtest.json.");

        // Some instrument responses omit feeScheduleUid. Check the adapter defaults independently.
        JsonElement fees = (await http.GetPublicAsync(KrakenFuturesVenue.FeeSchedulesPath)).GetProperty("feeSchedules");
        string uid = fees.EnumerateArray()
            .Single(x => x.GetProperty("name").GetString() == "Linear Multi-Collateral Rebate Fees")
            .GetProperty("uid").GetString()!;
        Require(KrakenFuturesVenue.FeesFor(fees, uid) == (instrument.MakerFee, instrument.TakerFee),
            "Kraken's published first-volume fee tier differs from the contract.");
        Console.WriteLine($"Verified {levels.Length} margin tiers, maker {instrument.MakerFee}, taker {instrument.TakerFee}.");

        DateTimeOffset start = run.Start!.Value.ToDateTimeOffset();
        DateTimeOffset end = run.End!.Value.ToDateTimeOffset();
        var rates = await KrakenHistory.FetchFundingRatesAsync(http, Market, start, end);
        // Kraken's upper bound refers to the open. Bytex timestamps each candle at its close.
        var bars = await KrakenHistory.FetchBarsAsync(http, instrument, Series, start, end.AddHours(-1));
        string fingerprint = CheckData(run, bars, rates);
        await archive.WriteInstrumentsAsync([instrument]);
        await archive.WriteBarsAsync(bars);
        await archive.WriteFundingRatesAsync(rates);
        var stored = await archive.FundingRatesAsync(Market);
        Require(rates.SequenceEqual(stored) && fingerprint == CheckData(run, await archive.BarsAsync(Series), stored),
            "Catalog round trip changed data.");
    }

    private static void CheckInstrument(Instrument instrument)
    {
        Require(instrument is CryptoPerpetual { IsInverse: false } && instrument.Id == Market &&
            instrument.SettlementCurrency.Code == "USD" && instrument.Multiplier.Value == 1m &&
            instrument.PriceIncrement.Value == 1m && instrument.SizeIncrement.Value == 0.0001m &&
            instrument.MarginInit == 0.01m && instrument.MarginMaint == 0.005m &&
            instrument.MakerFee == 0.0002m && instrument.TakerFee == 0.0005m, "Contract terms changed.");
    }

    private static string CheckData(BacktestRunConfig run, IReadOnlyList<Bar> bars, IReadOnlyList<FundingRateUpdate> rates)
    {
        Console.WriteLine($"{bars.Count} bars, {rates.Count} rates.");
        StringBuilder rows = new();
        StringBuilder pricesAndRates = new();
        foreach (Bar b in bars)
        {
            Require(b.CandleSeries == Series && !b.IsRevision && b.EventTime == b.CreatedTime, "Invalid bar.");
            string candle = string.Create(CultureInfo.InvariantCulture, $"{b.EventTime.Value},{b.Open},{b.High},{b.Low},{b.Close}");
            pricesAndRates.Append(candle).Append('\n');
            rows.Append(candle).Append(',').Append(b.Volume.ToString()).Append('\n');
        }

        foreach (FundingRateUpdate r in rates)
        {
            Require(r.MarketKey == Market && r.CreatedTime == r.EventTime && r.NextFundingTime == null, "Invalid rate.");
            string rate = string.Create(CultureInfo.InvariantCulture, $"{r.EventTime.Value},{r.Rate:G29}\n");
            rows.Append(rate);
            pricesAndRates.Append(rate);
        }

        string hash = Hash(Encoding.UTF8.GetBytes(rows.ToString()));
        Console.WriteLine($"Data SHA-256 {hash}");
        long start = run.Start!.Value.Value;
        int count = checked((int)((run.End!.Value.Value - start) / Hour + 1));
        long[] hours = [.. Enumerable.Range(0, count).Select(i => start + i * Hour)];
        long[] missing = [.. hours.Except(rates.Select(r => r.EventTime.Value))];
        Console.WriteLine($"Missing rates {string.Join(", ", missing.Take(8).Select(t => new UnixNanos(t)))}");
        Require(bars.Select(b => b.EventTime.Value).SequenceEqual(hours) &&
            rates.Select(r => r.EventTime.Value).SequenceEqual(hours.Except(missing)) &&
            rates[0].EventTime == run.Start && rates[^1].EventTime == run.End && missing.Length == 4,
            "Incomplete overlap or revised history. Use the original snapshot if the funding window has rolled.");
        Require(Hash(Encoding.UTF8.GetBytes(pricesAndRates.ToString())) == PriceRateHash,
            "OHLC prices or funding differ from the pinned data.");
        if (hash != DataHash)
        {
            // Kraken can serialize a volume one floating-point epsilon below its lot boundary.
            // Keep the adapter's actual values. The report comparison still checks every fill and volume cap.
            Console.WriteLine("Volume differs from the original snapshot. OHLC and rates match. Run check to verify all outputs.");
        }
        return hash;
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static async Task<byte[]> RunCliAsync(string cli, string plugins, string config, string id, string output)
    {
        ProcessStartInfo start = new("dotnet")
        {
            UseShellExecute = false,
            ArgumentList = { cli, "--log-level", "Warning", "--plugins", plugins, "backtest",
                "--config", config, "--output", output },
        };
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("Could not start bytex.");
        await process.WaitForExitAsync();
        Require(process.ExitCode == 0, $"bytex exited with code {process.ExitCode}.");
        return await File.ReadAllBytesAsync(Path.Combine(output, id, "result.json"));
    }

    // Keep byte offsets from the original UTF-8 JSON. Only the three wall-clock numbers may differ.
    private static byte[] TradingBytes(byte[] json)
    {
        Utf8JsonReader reader = new(json);
        using MemoryStream output = new();
        HashSet<string> timing = ["runStarted", "runFinished", "elapsedSeconds"];
        int offset = 0;
        while (reader.Read())
        {
            if (reader.CurrentDepth == 1 && reader.TokenType == JsonTokenType.PropertyName &&
                timing.Remove(reader.GetString()!))
            {
                Require(reader.Read() && reader.TokenType == JsonTokenType.Number, "Expected a numeric clock field.");
                output.Write(json, offset, (int)reader.TokenStartIndex - offset);
                output.WriteByte((byte)'0');
                offset = (int)reader.BytesConsumed;
            }
        }

        Require(timing.Count == 0, "Missing wall-clock fields.");
        output.Write(json, offset, json.Length - offset);
        return output.ToArray();
    }

    private static bool SameState(IDictionary<string, byte[]> a, IDictionary<string, byte[]> b) =>
        a.Count == b.Count && a.All(x => b.TryGetValue(x.Key, out byte[]? value) && x.Value.SequenceEqual(value));

    private static void MatchReport(BacktestResult result, byte[] expected) =>
        Require(TradingBytes(Encoding.UTF8.GetBytes(ReportWriter.ToJson(result))).SequenceEqual(expected),
            "In-process trading output differs from the CLI.");

    private static async Task ReplayAsync(BacktestRunConfig run, byte[] reference)
    {
        PluginRegistry registry = new();
        registry.AddPlugin(new KrakenHourlyFundingPlugin());
        BacktestNode node = new(registry);
        using BacktestEngine baseline = await node.BuildEngineAsync(run);
        baseline.Run(run.Start, run.End);
        BacktestResult result = baseline.GetResult();
        MatchReport(result, reference);
        Reconcile(baseline, result);
        var final = baseline.TradingRuntime.ModuleHost.Strategies.Single().Save();
        using JsonDocument history = JsonDocument.Parse(final["kraken-hourly-v1"]);
        int updates = history.RootElement.GetProperty("updates").GetInt32();
        int tight = history.RootElement.GetProperty("tightened").GetInt32();
        Require(updates == baseline.Data.OfType<FundingRateUpdate>().Count() && tight > 0 &&
            history.RootElement.GetProperty("closed").GetInt32() == result.Trades.ClosedPositions,
            "Missing callbacks, trail adjustments or closed positions.");
        Console.WriteLine($"{updates} funding callbacks, {tight} positions switched to the tight trail.");

        // Choose cuts only after the reference run. Keep the real exchange, cache and open orders intact.
        var firstShort = result.Positions.First(p => p.EntrySide == PositionSide.Short);
        var firstLong = result.Positions.First(p => p.EntrySide == PositionSide.Long);
        var longest = result.Positions.MaxBy(p => p.Duration)!;
        var fundingTimes = baseline.Data.OfType<FundingRateUpdate>().Select(f => f.EventTime).ToHashSet();
        UnixNanos gap = baseline.Data.OfType<Bar>().First(b => !fundingTimes.Contains(b.EventTime)).EventTime;
        (UnixNanos At, int Open)[] cuts =
        [
            (run.Start!.Value.AddNanos(37 * Hour), 0),
            (gap, 0),
            (gap.AddNanos(Hour), 0),
            (firstShort.TsOpened.AddNanos(Hour), 1),
            (firstShort.TsClosed!.Value, 0),
            (firstLong.TsOpened.AddNanos(2 * Hour), 1),
            (longest.TsClosed!.Value.AddNanos(-Hour), 1),
        ];

        using BacktestEngine resumed = await node.BuildEngineAsync(run);
        Strategy strategy = resumed.TradingRuntime.ModuleHost.Strategies.Single();
        foreach ((UnixNanos at, int open) in cuts.OrderBy(c => c.At))
        {
            resumed.Run(run.Start, at, streaming: true);
            Require(resumed.Cache.PositionsOpenCount() == open && resumed.Cache.OrdersOpenCount() == open,
                $"Unexpected position or stop count at {at}.");
            var state = strategy.Save();
            strategy.Stop();
            Require(resumed.TradingRuntime.ModuleHost.RemoveStrategy(strategy.StrategyId), "Could not detach strategy.");
            strategy = registry.CreateStrategy(run.Strategies.Single());
            resumed.AddStrategy(strategy);
            strategy.Load();
            Require(SameState(state, strategy.Save()), $"State bytes changed at {at}.");
            strategy.Start();
            Console.WriteLine($"Checkpoint {at} open={open}, state bytes match.");
        }

        resumed.Run(run.Start, run.End);
        MatchReport(resumed.GetResult(), reference);
        Require(SameState(final, strategy.Save()), "Final module state differs after restarts.");
        Console.WriteLine($"Matched both CLI runs and final state after {cuts.Length} replacements. State SHA-256 {Hash(final["kraken-hourly-v1"])}");

        BacktestRunConfig noRates = run with { Data = [run.Data[0]], OutputDirectory = null };
        BacktestResult flat = await node.RunAsync(noRates);
        Require(flat.TotalOrders == 0 && flat.FaultedStrategies.Count == 0 && flat.Iterations == fundingTimes.Count + 4,
            "Missing funding must block trading.");
        StrategyDefinition original = run.Strategies.Single();
        var settings = original.Payload.Deserialize<KrakenHourlyFundingConfig>(BytexJson.Strict)!;
        var stress = settings with { DrawdownLimit = settings.RiskFraction + 0.0001m };
        var test = original with { Payload = JsonSerializer.SerializeToElement(stress, BytexJson.Options) };
        using BacktestEngine breaker = await node.BuildEngineAsync(run with { Strategies = [test] });
        breaker.Run(run.Start, run.End);
        var limited = breaker.GetResult();
        using var stateJson = JsonDocument.Parse(breaker.TradingRuntime.ModuleHost.Strategies.Single().Save()["kraken-hourly-v1"]);
        Require(stateJson.RootElement.GetProperty("halted").GetBoolean() && limited.FaultedStrategies.Count == 0 &&
            limited.Trades.OpenPositions == 0 && limited.Trades.ClosedPositions > 0 &&
            limited.Trades.ClosedPositions < result.Trades.ClosedPositions, "Drawdown control failed.");
        Console.WriteLine($"Bars alone: zero orders. Closed positions before the stress halt: {limited.Trades.ClosedPositions}.");
    }

    private static decimal Usd(decimal value) => decimal.Round(value, 2, MidpointRounding.ToEven);

    private static void Reconcile(BacktestEngine engine, BacktestResult result)
    {
        CurrencyStatistics stats = result.Currencies.Single();
        Require(stats.Currency.Code == "USD" && stats.StartingBalance == 100000m &&
            result.Leverages.Single() is { MarginModel: "tiered", Applied: 2m, MarginInit: 0.01m } &&
            result.FaultedStrategies.Count == 0 && result.Liquidations.Count == 0 && result.Applied.Contains("funding") &&
            result.Trades is { LongPositions: > 0, ShortPositions: > 0, OpenPositions: 0 }, "Invalid run or account.");
        Require(result.Orders.All(o => o.Status == OrderStatus.Filled ||
            (o.Status == OrderStatus.Canceled && o.Type == OrderType.StopMarket)) &&
            result.Orders.Count(o => o.Type == OrderType.StopMarket) == result.Trades.ClosedPositions &&
            result.Fills.Count == 2 * result.Trades.ClosedPositions, "Unexpected stops or partial fills.");

        var types = result.Orders.ToDictionary(o => o.ClientOrderId, o => o.Type);
        var prices = engine.Data.OfType<Bar>().ToDictionary(b => b.EventTime, b => b.Close.Value);
        var rates = engine.Data.OfType<FundingRateUpdate>().ToDictionary(f => f.EventTime, f => f.Rate);
        var payments = result.Funding.ToDictionary(f => f.Timestamp);
        var accounts = result.Accounts.ToLookup(a => a.Timestamp);
        var fills = result.Fills.ToDictionary(f => f.EventTime);
        decimal quantity = 0m, entry = 0m, gross = 0m, roundedGross = 0m, fees = 0m, carry = 0m;
        decimal peak = stats.StartingBalance, maxDrawdown = 0m, percent = 0m;
        int count = 0;

        void Fill(FillReportRow fill)
        {
            decimal signed = fill.LastQty.Value * (fill.Side == OrderSide.Buy ? 1m : -1m);
            decimal px = fill.LastPx.Value;
            decimal fee = Usd(Usd(fill.LastQty.Value * px) * 0.0005m);
            Require(fill.Commission.Currency.Code == "USD" && fee == fill.Commission.Amount &&
                fill.LiquiditySide == LiquiditySide.Taker, $"Wrong fee at {fill.EventTime}.");
            fees += fee;
            if (types[fill.ClientOrderId] == OrderType.Market)
            {
                Require(px == prices[fill.EventTime] + Math.Sign(signed), "Expected one adverse tick on market fills.");
            }

            if (quantity == 0m)
            {
                Require(fill.EventTime.Value % (4 * Hour) == 0 && rates.ContainsKey(fill.EventTime),
                    "Entry without a synchronized four-hour close.");
                entry = px;
            }
            else
            {
                Require(signed == -quantity, "Expected one complete round trip.");
                decimal pnl = quantity * (px - entry);
                gross += pnl;
                roundedGross += Usd(pnl);
            }

            quantity += signed;
        }

        // Rebuild the venue ledger in dispatch order. A resting stop can remove the position
        // before settlement. A new market order submitted by the strategy runs afterwards.
        var curve = result.EquityCurves.Single().Value;
        Require(curve.Count == prices.Count && result.Iterations == prices.Count + rates.Count, "Incomplete replay.");
        foreach (EquityPoint point in curve)
        {
            UnixNanos t = point.Timestamp;
            FillReportRow? fill = fills.GetValueOrDefault(t);
            bool stop = fill != null && types[fill.ClientOrderId] == OrderType.StopMarket;
            if (stop)
            {
                Fill(fill!);
            }

            if (quantity != 0m && rates.TryGetValue(t, out decimal rate) && rate != 0m)
            {
                decimal amount = Usd(-quantity * prices[t] * rate);
                Require(payments.TryGetValue(t, out var row) && row.Currency.Code == "USD" && row.MarketKey == Market &&
                    row.Rate == rate && row.Quantity == quantity && row.Price == prices[t] && row.Amount == amount,
                    $"Funding mismatch at {t}.");
                carry += amount;
                count++;
                decimal expected = Usd(stats.StartingBalance + gross - fees + carry);
                Require(accounts[t].Any(a => a.Currency.Code == "USD" && a.Total == expected),
                    $"Funding failed to reach USD cash at {t}.");
            }
            else
            {
                Require(!payments.ContainsKey(t), $"Unexpected payment at {t}.");
            }

            if (fill != null && !stop)
            {
                Fill(fill);
            }

            decimal equity = stats.StartingBalance + roundedGross - fees + Usd(quantity * (prices[t] - entry));
            Require(equity == point.Equity, $"Position equity mismatch at {t}.");
            equity += carry;
            peak = Math.Max(peak, equity);
            maxDrawdown = Math.Max(maxDrawdown, peak - equity);
            percent = Math.Max(percent, (peak - equity) / peak * 100m);
        }

        Require(count > 0 && count == payments.Count && quantity == 0m && fees == stats.TotalCommissions &&
            roundedGross - fees == stats.RealizedPnl && Usd(stats.StartingBalance + gross - fees + carry) == stats.EndingBalance &&
            stats.EndingBalance == result.Accounts[^1].Total, "USD reconciliation failed.");
        Console.WriteLine($"Raw gross {gross}, position gross {roundedGross}, fees {fees}, net price {stats.RealizedPnl}, " +
            $"carry {carry}, cash {stats.EndingBalance}. Funding-inclusive drawdown {maxDrawdown} ({percent}%).");
        foreach (var group in payments.Values.GroupBy(p => Math.Sign(p.Amount)))
        {
            Console.WriteLine($"Funding sign {group.Key}: {group.Count()} rows, {group.Sum(p => p.Amount)} USD.");
        }

        foreach (var group in result.Positions.GroupBy(p => p.EntrySide))
        {
            bool longSide = group.Key == PositionSide.Long;
            var bySide = payments.Values.Where(p => (p.Quantity > 0m) == longSide).ToArray();
            decimal sideFees = group.Sum(p => fills[p.TsOpened].Commission.Amount + fills[p.TsClosed!.Value].Commission.Amount);
            Console.WriteLine($"{group.Key}: {group.Count()} trades, {group.Count(p => p.RealizedPnl.Amount > 0m)} wins, " +
                $"net price {group.Sum(p => p.RealizedPnl.Amount)}, fees {sideFees}, {bySide.Length} payments {bySide.Sum(p => p.Amount)}.");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidDataException(message);
        }
    }
}
