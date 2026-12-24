#:project Dejavu.csproj
#:project ../../../src/Bytex.Live/Bytex.Live.csproj
#:project ../../../src/Bytex.Adapters.Binance/Bytex.Adapters.Binance.csproj
#:project ../../../src/Bytex.Adapters.Bybit/Bytex.Adapters.Bybit.csproj
#:project ../../../src/Bytex.Adapters.Kucoin/Bytex.Adapters.Kucoin.csproj
#:project ../../../src/Bytex.Adapters.Hyperliquid/Bytex.Adapters.Hyperliquid.csproj
#:package Microsoft.Extensions.Logging.Console
#:property PublishAot=false

// Runs the strategy on live prices with paper money, on all four exchanges at once. No key is needed and none is read.
// Usage: dotnet run --file Paper.cs -- <state-directory> [dollars, 1000000] [minutes to run, until stopped]
// Stop it with Ctrl+C and start it again with the same directory: it goes on where it was.
// A settings.json in that directory changes the strategy's settings, with the names backtest.json uses.
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Bytex.Adapters.Binance;
using Bytex.Adapters.Bybit;
using Bytex.Adapters.Hyperliquid;
using Bytex.Adapters.Kucoin;
using Bytex.Core.Adapters;
using Bytex.Core.Common;
using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Positions;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Core.TradingRuntime;
using Bytex.Live;
using Bytex.Live.Persistence;
using Microsoft.Extensions.Logging;
using Penguinpecker.Dejavu;

if (args.Length is < 1 or > 3)
{
    Console.Error.WriteLine("Give a directory for the account's state, and optionally the dollars to start with and the minutes to run.");
    return 1;
}

string state = Path.GetFullPath(args[0]);
decimal dollars = args.Length > 1 ? decimal.Parse(args[1], CultureInfo.InvariantCulture) : 1_000_000m;
DateTimeOffset end = args.Length > 2 ? DateTimeOffset.UtcNow.AddMinutes(double.Parse(args[2], CultureInfo.InvariantCulture)) : DateTimeOffset.MaxValue;
Directory.CreateDirectory(state);
using CancellationTokenSource stop = new();
void Finish(PosixSignalContext signal)
{
    signal.Cancel = true; // not at once: first the node says goodbye and writes down what it holds
    stop.Cancel();
}

using PosixSignalRegistration interrupted = PosixSignalRegistration.Create(PosixSignal.SIGINT, Finish), terminated = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Finish);

using ILoggerFactory logging = LoggerFactory.Create(b => b
    .AddSimpleConsole(o =>
    {
        o.SingleLine = true;
        o.UseUtcTimestamp = true;
        o.TimestampFormat = "yyyy-MM-dd HH:mm:ss ";
    })
    .SetMinimumLevel(LogLevel.Warning).AddFilter("Penguinpecker", LogLevel.Information).AddFilter("Bytex.Live.TradingNode", LogLevel.Information));
ILogger log = logging.CreateLogger("Penguinpecker.Paper");

// Two programs on one account would each undo what the other does.
FileStream owned;
try
{
    owned = new FileStream(Path.Combine(state, "in-use"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
}
catch (IOException)
{
    Console.Error.WriteLine($"Another program is running on {state}.");
    return 1;
}

using FileStream lease = owned;
using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(20) };
Exchanges exchanges = new(new Asker(http, TimeSpan.FromSeconds(2), stop.Token, patient: true).AskAsync);

// The month's coins are part of the configuration, so a new month is a restart with the same account. An exchange that is down
// or a network that is away must not end the program either: it waits a minute and tries again.
while (!stop.IsCancellationRequested && DateTimeOffset.UtcNow < end)
{
    try
    {
        DateTimeOffset today = DateTimeOffset.UtcNow, month = new(today.Year, today.Month, 1, 0, 0, 0, TimeSpan.Zero);
        string[] coins = await CoinsAsync(month);
        log.LogInformation("Coins of {Month:yyyy-MM}: {Coins}", month, string.Join(' ', coins));
        await RunAsync(coins, month.AddMonths(1).AddSeconds(20));
    }
    catch (Exception e) when (!stop.IsCancellationRequested)
    {
        log.LogError(e, "It stopped, holding what it held, and starts again in a minute");
        await Task.Delay(TimeSpan.FromMinutes(1), stop.Token).ContinueWith(_ => { }, TaskScheduler.Default);
    }
    catch (Exception)
    {
        // Asked to stop while starting.
    }
}

return 0;

async Task RunAsync(string[] coins, DateTimeOffset until)
{
    string settings = Path.Combine(state, "settings.json");
    DejavuConfig strategy = (File.Exists(settings) ? JsonSerializer.Deserialize<DejavuConfig>(File.ReadAllText(settings), BytexJson.Strict)! : new DejavuConfig())
        with { StrategyId = new StrategyId("Dejavu-001"), LogEvents = false, LogCommands = false };
    string[] venues = [.. strategy.Venues], routed = [.. strategy.RouterCoins];
    if (new[] { "BINANCE", "BYBIT", "KUCOIN", "HYPERLIQUID" }.Except(venues).FirstOrDefault(v => File.Exists(Path.Combine(state, v + ".json"))) is { } orphan)
    {
        throw new InvalidOperationException($"{orphan} holds money of this account but is not among the venues of settings.json.");
    }

    // A coin that left the list is followed until it is sold. One the exchange has ended is not loaded, and the account pays it out.
    HashSet<string> listed = await exchanges.ListedAsync();
    coins = [.. coins.Where(listed.Contains)];
    string[] leaving = [.. Held().Where(listed.Contains).Except(coins).Except(routed)];
    MarketKey[] hub = [.. coins.Union(routed).Union(leaving).Select(c => Markets.Perpetual(Markets.Hub, c))];
    MarketKey[] spot = [.. routed.Select(Markets.Spot)];
    MarketKey[] On(string venue) => [.. routed.Select(c => Markets.Perpetual(venue, c))];
    MarketKey[] all = [.. hub, .. spot, .. venues.Where(v => v != Markets.Hub).SelectMany(On)];
    InstrumentProviderConfig Only(MarketKey[] markets) => new() { LoadIds = markets };

    // Seven tenths of the money starts where the coins are bought; the rest is margin on the other exchanges.
    decimal Share(string venue) => venue == Markets.Hub ? dollars * 0.7m : dollars * 0.3m / (venues.Length - 1);

    PluginRegistry registry = new();
    registry.AddPlugin(new BinancePlugin());
    registry.AddPlugin(new BybitPlugin());
    registry.AddPlugin(new KucoinPlugin());
    registry.AddPlugin(new HyperliquidPlugin());
    registry.AddPlugin(new DejavuPlugin());
    TradingNodeConfig config = new()
    {
        TradingRuntime = new TradingRuntimeConfig { ModuleHostId = new ModuleHostId("PAPER-001"), Environment = TradingEnvironment.Sandbox },
        DataClients =
        [
            new ClientEntry("BINANCE", "BINANCE", new BinanceDataClientConfig { AccountType = BinanceAccountType.UsdMFutures, InstrumentProvider = Only(hub) }),
            new ClientEntry("BINANCE", "BINANCE-SPOT", new BinanceDataClientConfig { AccountType = BinanceAccountType.Spot, InstrumentProvider = Only(spot) }),
            new ClientEntry("BYBIT", "BYBIT", new BybitDataClientConfig { ProductType = BybitProductType.Linear, InstrumentProvider = Only(On("BYBIT")) }),
            new ClientEntry("KUCOIN", "KUCOIN", new KucoinDataClientConfig { ProductType = KucoinProductType.Futures, InstrumentProvider = Only(On("KUCOIN")) }),
            new ClientEntry("HYPERLIQUID", "HYPERLIQUID", new HyperliquidDataClientConfig { InstrumentProvider = Only(On("HYPERLIQUID")) }),
            new ClientEntry(Feed.FactoryName, Feed.Client.Value, new FeedConfig { Coins = coins, RouterCoins = routed, Leaving = leaving, Venues = venues, StateFile = Path.Combine(state, "feed.json") }),
        ],
        ExecutionClients = [.. venues.Select(v => new ClientEntry(PaperExchange.FactoryName, v + "-PAPER", new PaperExchangeConfig
        {
            Venue = v,
            StartingBalance = string.Create(CultureInfo.InvariantCulture, $"{Share(v):F2} {(v == "HYPERLIQUID" ? "USDC" : "USDT")}"),
            StateFile = Path.Combine(state, v + ".json"),
            Books = routed,
        }))],
        ReconcileOnStart = true,
        ConnectionTimeout = TimeSpan.FromMinutes(2),
        HeartbeatInterval = TimeSpan.FromMinutes(10),
        Store = new NodeStoreConfig { Directory = Path.Combine(state, "node"), SaveInterval = TimeSpan.FromSeconds(5) },
    };
    await using TradingNode node = new(config, registry, logging);
    Dejavu dejavu = new(strategy with { ExternalOrderClaims = all }); // a restored position comes back to the strategy that held it
    node.AddStrategy(dejavu);
    await node.StartAsync(stop.Token);
    DateTimeOffset started = DateTimeOffset.UtcNow;
    try
    {
        while (!stop.IsCancellationRequested && DateTimeOffset.UtcNow < until && DateTimeOffset.UtcNow < end)
        {
            // A minute, or less when the month ends: its last program must be gone before the new month's first decision.
            double left = Math.Clamp(((until < end ? until : end) - DateTimeOffset.UtcNow).TotalSeconds, 0, 60);
            await Task.Delay(TimeSpan.FromSeconds(left), stop.Token).ContinueWith(_ => { }, TaskScheduler.Default);
            await node.Loop.InvokeAsync(() => Report(node, dejavu, venues, started));
            if (dejavu.State != ComponentState.Running && !stop.IsCancellationRequested)
            {
                throw new InvalidOperationException($"The strategy is {dejavu.State}. The error above says why.");
            }
        }
    }
    finally
    {
        await node.StopAsync(CancellationToken.None);
    }
}

// One line a minute for people, and one in the month's status file for whoever wants to check it.
void Report(TradingNode node, Dejavu dejavu, string[] venues, DateTimeOffset started)
{
    var portfolio = node.TradingRuntime.Portfolio;
    Dictionary<string, decimal> equity = venues.ToDictionary(v => v, v =>
        (portfolio.Account(new Venue(v))?.Balances.Values.Sum(b => b.Total.Amount) ?? 0m) + portfolio.UnrealizedPnls(new Venue(v)).Values.Sum(m => m.Amount));
    Dictionary<string, decimal> held = node.TradingRuntime.Cache.PositionsOpen().GroupBy(p => p.MarketKey).ToDictionary(g => g.Key.Value, g => portfolio.NetPosition(g.Key));
    Dictionary<string, decimal> funding = node.ExecutionClients.OfType<PaperExchange>().ToDictionary(p => p.Venue.Value, p => p.Funding.Sum(f => f.Amount.Amount));
    Dictionary<string, string?> routes = dejavu.Routes.Where(r => r.Value is not null).ToDictionary();
    Dictionary<string, double> age = venues.ToDictionary(v => v, v => node.TradingRuntime.Cache.QuoteTick(Markets.Perpetual(v, "BTC")) is { } q ? Math.Round((DateTimeOffset.UtcNow - q.EventTime.ToDateTimeOffset()).TotalSeconds, 2) : double.PositiveInfinity);
    string line = JsonSerializer.Serialize(new { time = DateTimeOffset.UtcNow, priceAge = age.Where(a => double.IsFinite(a.Value)).ToDictionary(), waiting = node.Loop.Pending, strategy = dejavu.State.ToString(), stopped = dejavu.Stopped, lastReview = dejavu.LastReview.ToDateTimeOffset(), total = equity.Values.Sum(), equity, funding, routes, crowd = dejavu.CrowdWeights.Count, orders = node.TradingRuntime.Cache.Orders().Count, connected = node.DataClients.ToDictionary(c => c.ClientId.Value, c => c.IsConnected), positions = held });
    File.AppendAllText(Path.Combine(state, string.Create(CultureInfo.InvariantCulture, $"status-{DateTimeOffset.UtcNow:yyyy-MM}.jsonl")), line + "\n");
    if (dejavu.Stopped)
    {
        log.LogWarning("The 15% stop has closed everything. It does not trade again on this account.");
    }
    else if ((dejavu.LastReview.Value == 0 ? started : dejavu.LastReview.ToDateTimeOffset()) is var last && DateTimeOffset.UtcNow - last > (dejavu.LastReview.Value == 0 ? TimeSpan.FromMinutes(20) : TimeSpan.FromHours(8.5)))
    {
        log.LogWarning("Nothing has been decided since {Last:u}", last);
    }

    log.LogInformation("Equity {Total:F2} ({Venues}), {Pairs} pairs, {Crowd} coins in the crowd book, {Positions} positions, funding {Funding:F2}",
        equity.Values.Sum(), string.Join(", ", equity.Select(e => string.Create(CultureInfo.InvariantCulture, $"{e.Key} {e.Value:F0}"))), routes.Count, dejavu.CrowdWeights.Count, held.Count, funding.Values.Sum());
}

// The coins whose perpetuals the account holds on Binance.
string[] Held() => !File.Exists(Path.Combine(state, Markets.Hub + ".json")) ? [] :
    [.. JsonDocument.Parse(File.ReadAllText(Path.Combine(state, Markets.Hub + ".json"))).RootElement.GetProperty("Positions").EnumerateArray()
        .Select(p => MarketKey.Parse(p.GetProperty("Market").GetString()!)).Where(Markets.IsPerpetual).Select(m => m.Symbol.Value.Replace("USDT-PERP", "", StringComparison.Ordinal))];

async Task<string[]> CoinsAsync(DateTimeOffset month)
{
    string path = Path.Combine(state, string.Create(CultureInfo.InvariantCulture, $"coins-{month:yyyy-MM}.json"));
    if (!File.Exists(path))
    {
        log.LogInformation("Ranking the coins of {Month:yyyy-MM} by what traded in the thirty days before it", month);
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(await exchanges.MostTradedAsync(month.ToUnixTimeMilliseconds(), 30)), stop.Token);
    }

    return JsonSerializer.Deserialize<string[]>(await File.ReadAllTextAsync(path, stop.Token))!;
}
