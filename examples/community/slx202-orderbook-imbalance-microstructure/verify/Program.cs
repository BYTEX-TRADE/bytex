// SPDX-License-Identifier: Apache-2.0
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Bytex.Adapters.Tardis;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Core.Timing;
using Bytex.Core.TradingRuntime;
using Bytex.Data;
using Bytex.Indicators;
using Slx202.OrderbookImbalance;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
string source = Path.GetFullPath("examples/community/slx202-orderbook-imbalance-microstructure");
string configPath = Path.Combine(source, "backtest.json");
string work = Path.GetFullPath(args.Single());
for (DirectoryInfo? dir = new(work); dir is not null; dir = dir.Parent)
{
    Check(!Path.Exists(Path.Combine(dir.FullName, ".git")), "Choose a working directory outside Git.");
}

// --artifacts-path places the three Release builds in sibling directories.
string bin = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", ".."));
string catalogPath = Path.Combine(work, "catalog");
string raw = Path.Combine(work, "tardis");
BacktestRunConfig run = JsonSerializer.Deserialize<BacktestRunConfig>(File.ReadAllText(configPath), BytexJson.Strict)!;
MarketKey market = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT-PERP");
if (!Directory.Exists(catalogPath))
{
    await PrepareCatalog();
}

Directory.SetCurrentDirectory(work);
using JsonDocument first = await RunCli("reports");
ValidateResult(first.RootElement);
using (JsonDocument second = await RunCli("replay"))
{
    Compare(first.RootElement, second.RootElement);
}

Console.WriteLine("CLI replay matched every deterministic report field.");
await CheckRestart(first.RootElement);
string published = Path.Combine(source, "result.json");
if (File.Exists(published))
{
    // A checkout can change CRLF to LF (or vice versa) inside formatted arrays.
    using JsonDocument shipped = JsonDocument.Parse(File.ReadAllText(published).ReplaceLineEndings());
    Compare(first.RootElement, shipped.RootElement);
    Console.WriteLine("Submitted result matched.");
}

void ValidateResult(JsonElement report)
{
    Check(report.GetProperty("faultedStrategies").GetArrayLength() == 0, "Strategy fault.");
    Check(report.GetProperty("applied").EnumerateArray().Any(x => x.GetString() == "bookDepth"), "No L2 matching.");
    var trades = report.GetProperty("trades");
    Check(trades.GetProperty("openPositions").GetInt32() == 0 &&
        trades.GetProperty("closedPositions").GetInt32() is >= 20 and <= 120, "Unexpected position count.");
    var stats = report.GetProperty("currencies")[0];
    Check(stats.GetProperty("totalCommissions").GetDecimal() > 0m &&
        stats.GetProperty("sharpeRatio").GetDecimal() != 0m &&
        stats.GetProperty("sortinoRatio").GetDecimal() != 0m &&
        stats.GetProperty("maxDrawdown").GetDecimal() > 0m &&
        stats.GetProperty("startingBalance").GetDecimal() + stats.GetProperty("totalPnl").GetDecimal()
            == stats.GetProperty("endingBalance").GetDecimal(), "Fees, drawdown or balance failed validation.");

    HashSet<long> days = [];
    foreach (JsonElement position in report.GetProperty("positions").EnumerateArray())
    {
        long day = position.GetProperty("tsOpened").GetInt64() / UnixNanos.NanosPerDay;
        long closed = position.GetProperty("tsClosed").GetInt64();
        Check(closed / UnixNanos.NanosPerDay == day && closed % UnixNanos.NanosPerDay < 3 * UnixNanos.NanosPerHour,
            "Exposure outside a downloaded session.");
        days.Add(day);
    }

    var fills = report.GetProperty("fills");
    int walks = fills.EnumerateArray().GroupBy(x => x.GetProperty("clientOrderId").GetString())
        .Count(group => group.Select(x => x.GetProperty("lastPx").GetString()).Distinct().Count() > 1);
    Check(days.Count == 4 && walks > 0, "Expected trades on four dates and at least one multi-price order.");
    Check(report.GetProperty("orders").EnumerateArray().All(x => x.GetProperty("status").GetString() is "filled" or "canceled"),
        "Rejected or outstanding order.");
    Console.WriteLine($"{fills.GetArrayLength()} fills, {walks} multi-price orders, flat at all four session ends.");
}

static void Compare(JsonElement expected, JsonElement actual)
{
    Check(expected.EnumerateObject().Count() == actual.EnumerateObject().Count(), "Unexpected result schema.");
    foreach (JsonProperty field in expected.EnumerateObject())
    {
        if (field.Name is "runStarted" or "runFinished" or "elapsedSeconds")
        {
            continue;
        }

        // Compare raw serialized values, including every decimal digit and timestamp.
        Check(field.Value.GetRawText() == actual.GetProperty(field.Name).GetRawText(), $"Replay mismatch in {field.Name}.");
    }
}

async Task CheckRestart(JsonElement baseline)
{
    PluginRegistry registry = new();
    registry.AddPlugin(new OrderbookImbalancePlugin());
    // The compact sample fits in memory. This lets the streaming engine pause
    // at precise instants, independently of the CLI's 50,000-record chunks.
    using BacktestEngine engine = await new BacktestNode(registry).BuildEngineAsync(run with { ChunkSize = null });
    var strategy = (OrderbookImbalanceStrategy)engine.ModuleHost.Strategies.Single();
    int levels = strategy.Config.Levels;
    OrderBookDepth snapshot = engine.Data.OfType<OrderBookDepth>().First(x =>
        x.Bids.Count == TardisDataClient.BookLevels && x.Asks.Count == TardisDataClient.BookLevels);
    OrderBook book = new(market, BookType.L2);
    book.Apply(snapshot);
    BookImbalance pressure = new(levels);
    pressure.Update(book);
    decimal bids = snapshot.Bids.Take(levels).Sum(x => x.Size.Value);
    decimal asks = snapshot.Asks.Take(levels).Sum(x => x.Size.Value);
    Check(pressure.IsInitialized && pressure.BidSize == bids && pressure.AskSize == asks &&
        pressure.Value == (bids - asks) / (bids + asks) &&
        bids > snapshot.Bids[0].Size.Value && asks > snapshot.Asks[0].Size.Value, "Depth sum mismatch.");
    Console.WriteLine($"BookImbalance({levels}) at {snapshot.CreatedTime}: {bids} bid, {asks} ask, {pressure.Value}.");

    JsonElement position = baseline.GetProperty("positions")[0];
    UnixNanos open = new(position.GetProperty("tsOpened").GetInt64());
    UnixNanos close = new(position.GetProperty("tsClosed").GetInt64());
    Restart(open.Subtract(TimeSpan.FromSeconds(1)), false);
    Restart(new UnixNanos(open.Value + (close.Value - open.Value) / 2), true);
    Restart(close.Add(TimeSpan.FromSeconds(1)), false);
    engine.Run();
    using JsonDocument resumed = JsonDocument.Parse(ReportWriter.ToJson(engine.GetResult()));
    Compare(baseline, resumed.RootElement);
    Console.WriteLine("Three strategy restarts matched the CLI, including orders, fills, equity and PnL.");

    void Restart(UnixNanos cut, bool holding)
    {
        engine.Run(end: cut, streaming: true);
        Check(engine.Cache.PositionsOpenCount() == (holding ? 1 : 0), $"Unexpected exposure at {cut}.");
        byte[] before = strategy.Save().Single().Value;
        strategy.Stop();
        Check(engine.ModuleHost.RemoveStrategy(strategy.StrategyId), "Could not remove old strategy.");
        strategy = (OrderbookImbalanceStrategy)registry.CreateStrategy(run.Strategies.Single());
        engine.AddStrategy(strategy);
        strategy.Load();
        strategy.Start();
        // A timer re-publishing the same book must leave the restored signals untouched.
        strategy.HandleOrderBook(engine.Cache.OrderBook(market)!);
        Check(before.SequenceEqual(strategy.Save().Single().Value), $"State changed across restart at {cut}.");
        Console.WriteLine($"Restored {cut}, holding={holding}, {before.Length} identical checkpoint bytes.");
    }
}

async Task PrepareCatalog()
{
    // Each pair pins the upstream gzip bodies, in book / trades order.
    (string Depth, string Trades)[] hashes =
    [
        ("C3B7A94CC97CB010248D958562AAACA9F956D70DCB625BB028FCD0ED674404F8", "99132FAFE2F92430C22CC5DD55120495DB29A421B33E39651E2EFCBAE942F549"),
        ("B8452EC227217B86E4528B73358BD00654B557F9D3F5C284913C4704CED04392", "58C85C189F5338618C45C01F4EDE2BDF9F73E323B92FADB8D84FDC21B5A60B1C"),
        ("E643251F1FE78CB2EC4CC621101ABC9CFC0A2C1533787D1AE9D9D9004403EE03", "2AA65DA5A6B83FE432838908F7055860012F6DB163FB81F6A9707E0F5DA37B6E"),
        ("9CB94E409855C020AF524DF5434813A5731535EA66D53B3D8F0EE0924DB9EB60", "DFE2B6571C76DB2C2881503CA158659BC1AB0C59200FD63CA82CF71F94FD1FE8"),
    ];

    CryptoPerpetual contract = new(new InstrumentSpec
    {
        Id = market, RawSymbol = new Symbol("BTCUSDT"),
        AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Swap,
        BaseCurrency = Currencies.BTC, QuoteCurrency = Currencies.USDT, SettlementCurrency = Currencies.USDT,
        PricePrecision = 1, SizePrecision = 3,
        PriceIncrement = new Price(0.1m, 1), SizeIncrement = new Quantity(0.001m, 3),
        MakerFee = 0.0002m, TakerFee = 0.0005m,
        MarginInit = 1m, MarginMaint = 0.005m, MarginSource = MarginSource.AdapterDefault,
    });

    // Avoid the adapter's optional environment fallback even on a credentialed host.
    Environment.SetEnvironmentVariable(TardisDataClient.EnvApiKey, null);
    using TradingRuntime runtime = new(new TradingRuntimeConfig(), new TestClock());
    runtime.Cache.AddInstrument(contract);
    TardisDataClient client = new(new ClientId("TARDIS"),
        new TardisDataClientConfig { ApiKey = null, CacheDirectory = raw }, runtime.Services);
    runtime.AddDataClient(client);
    string sampled = Path.Combine(work, "sampled");
    TardisDataClient reader = new(new ClientId("SAMPLED"),
        new TardisDataClientConfig { ApiKey = null, CacheDirectory = sampled }, runtime.Services);
    runtime.AddDataClient(reader);

    // Publish only a complete catalog. A retry after interruption cannot append duplicates.
    string staging = Path.Combine(work, $"catalog-{Guid.NewGuid():N}");
    MarketArchive catalog = new(staging);
    await catalog.WriteInstrumentsAsync([contract]);
    for (int month = 1; month <= hashes.Length; month++)
    {
        UnixNanos start = UnixNanos.FromDateTime(new DateTime(2025, month, 1, 0, 0, 0, DateTimeKind.Utc));
        UnixNanos end = start.Add(TimeSpan.FromHours(3)).AddNanos(-1);
        const int safetyLimit = 750_000;
        Console.WriteLine($"Loading {start} through {end} ...");
        // The adapter caches a whole daily gzip even for one row. Filter the
        // verified file before allocating 50 BookLevels for every discarded row.
        var download = client.LoadBookSnapshotsAsync(market, start, end, limit: 1, default);
        var tradesTask = client.LoadTradesAsync(market, start, end, safetyLimit, default);
        Check((await download).Count == 1, "No depth for this date.");
        string relative = VerifyHash(TardisDataClient.BookSnapshotDataType, hashes[month - 1].Depth);
        int rows = SampleBooks(Path.Combine(raw, relative), Path.Combine(sampled, relative), start, end);
        var depth = await reader.LoadBookSnapshotsAsync(market, start, end, safetyLimit, default);
        var trades = await tradesTask;
        Check(depth.Count is > 0 and < safetyLimit && trades.Count is > 0 and < safetyLimit,
            "Missing data or safety limit reached.");

        VerifyHash("trades", hashes[month - 1].Trades);
        // Keep the original records, including both timestamps and the entire ladder.
        var books = depth.Cast<OrderBookDepth>().ToArray();
        HashSet<long> seconds = [];
        var prints = trades.Cast<TradeTick>().Where(x =>
            seconds.Add(x.CreatedTime.ToSeconds()) || x.Size.Value >= OrderbookImbalanceStrategy.BlockSize).ToArray();
        Check(books[^1].CreatedTime > end.Subtract(TimeSpan.FromSeconds(10)) &&
            prints[^1].CreatedTime > end.Subtract(TimeSpan.FromSeconds(10)), "Incomplete session tail.");
        await catalog.WriteOrderBookDepthAsync(books);
        await catalog.WriteTradeTicksAsync(prints);
        Console.WriteLine($"  books {books.Length}/{rows}, trades {prints.Length}/{trades.Count}, SHA-256 OK");

        string VerifyHash(string kind, string expected)
        {
            string key = Path.Combine("binance-futures", kind, "2025", $"{month:00}", "01", "BTCUSDT.csv.gz");
            string path = Path.Combine(raw, key);
            using FileStream file = File.OpenRead(path);
            Check(Convert.ToHexString(SHA256.HashData(file)) == expected, $"Archive changed or corrupt: {path}");
            return key;
        }
    }

    Directory.Move(staging, catalogPath);
}

// The pinned Tardis schema begins exchange,symbol,timestamp,local_timestamp.
// Select by the two microsecond stamps and copy each retained CSV line verbatim.
// Only the adapter interprets the ladder, including empty levels.
static int SampleBooks(string source, string destination, UnixNanos start, UnixNanos end)
{
    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
    using StreamReader input = new(new GZipStream(File.OpenRead(source), CompressionMode.Decompress));
    using StreamWriter output = new(new GZipStream(File.Create(destination), CompressionLevel.Fastest));
    output.WriteLine(input.ReadLine() ?? throw new InvalidDataException("Empty depth file."));
    Span<Range> columns = stackalloc Range[5];
    HashSet<long> seen = [];
    int rows = 0;
    while (input.ReadLine() is { } line)
    {
        ReadOnlySpan<char> row = line.AsSpan();
        Check(row.Split(columns, ',') == 5, "Incomplete depth row.");
        long timestamp = long.Parse(row[columns[2]], CultureInfo.InvariantCulture);
        if (timestamp > end.ToMicroseconds())
        {
            break;
        }

        if (timestamp >= start.ToMicroseconds())
        {
            rows++;
            long receipt = long.Parse(row[columns[3]], CultureInfo.InvariantCulture);
            if (seen.Add(UnixNanos.FromMicroseconds(receipt).ToSeconds()))
            {
                output.WriteLine(line);
            }
        }
    }

    return rows;
}

async Task<JsonDocument> RunCli(string output)
{
    ProcessStartInfo start = new("dotnet")
    {
        UseShellExecute = false,
        ArgumentList =
        {
            Path.Combine(bin, "Bytex.Cli", "release", "bytex.dll"),
            "--log-level", "Warning",
            "--plugins", Path.Combine(bin, "Slx202OrderbookImbalance", "release"),
            "backtest", "--config", configPath, "--output", output,
        },
    };
    using Process cli = Process.Start(start) ?? throw new InvalidOperationException("Cannot launch bytex.");
    await cli.WaitForExitAsync();
    Check(cli.ExitCode == 0, $"bytex exited with {cli.ExitCode}.");
    return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, run.Engine.RunId, "result.json")));
}

static void Check(bool ok, string message)
{
    if (!ok)
    {
        throw new InvalidOperationException(message);
    }
}
