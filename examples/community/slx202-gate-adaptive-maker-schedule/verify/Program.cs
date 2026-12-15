using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bytex.Adapters.Gate;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;
using Bytex.Data;
using Slx202.Gate;

if (args is not [("fetch" or "verify"), var work])
{
    throw new ArgumentException("Run from the repository root with fetch|verify <external-work-directory>.");
}

string root = Directory.GetCurrentDirectory();
string project = Path.Combine(root, "examples/community/slx202-gate-adaptive-maker-schedule");
string config = Path.Combine(project, "backtest.json");
var run = JsonSerializer.Deserialize<BacktestRunConfig>(File.ReadAllText(config), BytexJson.Strict)!;
string scratch = Path.GetFullPath(work);
if (scratch.Equals(root, StringComparison.OrdinalIgnoreCase) ||
    scratch.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
{
    throw new ArgumentException("Choose a work directory outside the checkout.");
}
Directory.CreateDirectory(scratch);
Directory.SetCurrentDirectory(scratch);

MarketKey market = MarketKey.Parse("bx-market:v2/GATE/BTC_USDT");
CandleSeries series = CandleSeries.Parse("bx-candle:v2/GATE/BTC_USDT/hour/1/last/provider");
string path = run.Data.Select(d => d.CatalogPath).Distinct().Single();
DateTimeOffset start = run.Start!.Value.ToDateTimeOffset();
DateTimeOffset end = run.End!.Value.ToDateTimeOffset();
MarketArchive catalog = new(path);

if (args[0] == "fetch")
{
    Check(!Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Any(), "Use a fresh directory for acquisition.");
    Check(start >= DateTimeOffset.UtcNow.AddDays(-180), "Gate's funding window has moved. Run verify with the archived catalog.");
    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
    CancellationToken ct = timeout.Token;
    using var http = new GateHttp(new GateDataClientConfig { ProductType = GateProductType.Futures });
    var provider = new GateFuturesInstrumentProvider(http);
    await provider.LoadAsync(market, ct);
    Instrument contract = provider.Find(market) ?? throw new InvalidDataException("Missing Gate perpetual.");
    // The adapter bounds the final candle's open, whereas the run bounds the close.
    var bars = (await GateHistory.FetchBarsAsync(http, contract, series, start, end, ct))
        .Where(b => b.EventTime <= run.End.Value).ToArray();
    var rates = await GateHistory.FetchFundingRatesAsync(http, market, start, end, ct);
    Validate(contract, bars, rates);
    await catalog.WriteInstrumentsAsync([contract], ct);
    await catalog.WriteBarsAsync(bars, ct);
    await catalog.WriteFundingRatesAsync(rates, ct);
}

Instrument instrument = catalog.Instrument(market) ?? throw new InvalidDataException("Run fetch first.");
var candles = await catalog.BarsAsync(series);
var funding = await catalog.FundingRatesAsync(market);
Validate(instrument, candles, funding);
string inputs = string.Join('\n', candles.Select(b => b.ToString()).Concat(
    funding.Select(f => $"{f.EventTime.Value},{f.Rate:G29}")));
string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(inputs)));
Console.WriteLine($"Data SHA256 {digest}");
Check(digest == "DC8CF68A304C547F523CE563D5635F2814B89A0ABC70E6ABC4695B4F358655CA", "Gate input revision differs.");
if (args[0] == "fetch")
{
    return;
}

string original = await Cli("reports");
string replay = await Cli("replay");
byte[] expected = TradingBytes(File.ReadAllText(Path.Combine(original, "result.json")));
Match(expected, File.ReadAllText(Path.Combine(replay, "result.json")), "second CLI run");
Match(expected, File.ReadAllText(Path.Combine(project, "result.json")), "submitted report");
foreach (string file in new[] { "orders.csv", "fills.csv", "positions.csv", "accounts.csv", "funding.csv", "equity_USDT.csv" })
{
    Check(File.ReadAllBytes(Path.Combine(original, file)).SequenceEqual(File.ReadAllBytes(Path.Combine(replay, file))),
        $"Non-deterministic {file}.");
}
Console.WriteLine($"CLI replay and six CSVs identical. Trading SHA256 {Convert.ToHexString(SHA256.HashData(expected))}");

var registry = new PluginRegistry();
new GateAdaptiveMakerPlugin().Register(registry);
var node = new BacktestNode(registry);
using var engine = await node.BuildEngineAsync(run);
engine.Run(run.Start, run.End);
BacktestResult result = engine.GetResult();
CheckHealth(engine);
Match(expected, ReportWriter.ToJson(result), "engine");
AuditOrders();
AuditFees();

// Pause with a resting limit and partial parent execution, just before the first sweep.
UnixNanos pause = engine.Cache.Orders().First(o => o.IsSpawned && o.Type == OrderType.Market).CreatedTime - TimeSpan.FromHours(1);
await Checkpoint(pause);
await CancelParent(engine.Cache.Orders().First(o => !o.IsSpawned).CreatedTime);
await PartialFill();

async Task<string> Cli(string output)
{
    var info = new ProcessStartInfo("dotnet")
    {
        UseShellExecute = false,
        WorkingDirectory = scratch,
        ArgumentList =
        {
            Path.Combine(root, "src/Bytex.Cli/bin/Release/net10.0/bytex.dll"),
            "--log-level", "Warning", "--plugins", Path.Combine(project, "bin/Release/net10.0"),
            "backtest", "--config", config, "--output", output,
        },
    };
    using var child = Process.Start(info) ?? throw new InvalidOperationException("Could not start bytex.");
    await child.WaitForExitAsync();
    Check(child.ExitCode == 0, $"CLI exited with {child.ExitCode}.");
    return Path.Combine(output, run.Engine.RunId);
}

static byte[] TradingBytes(string json)
{
    JsonObject document = JsonNode.Parse(json)!.AsObject();
    foreach (string key in new[] { "runStarted", "runFinished", "elapsedSeconds" })
    {
        Check(document.Remove(key), $"Missing timing field {key}.");
    }
    return JsonSerializer.SerializeToUtf8Bytes(document);
}

static void Match(byte[] expected, string json, string name) =>
    Check(TradingBytes(json).SequenceEqual(expected), $"Trading output differs for {name}.");

static void CheckHealth(BacktestEngine instance)
{
    Check(instance.ModuleHost.Strategies.Single() is GateAdaptiveMakerStrategy { IsFaulted: false } &&
        instance.ModuleHost.OrderSchedules.Single() is AdaptiveMakerSchedule { WorkingCount: 0 } &&
        instance.ModuleHost.OrderSchedules.All(a => !a.IsFaulted), "Module fault, missing schedule or unfinished work.");
}

void AuditOrders()
{
    var orders = engine.Cache.Orders();
    var parents = orders.Where(o => !o.IsSpawned).OrderBy(o => o.CreatedTime).ToArray();
    var children = orders.Where(o => o.IsSpawned).ToArray();
    Check(parents.Length > 0 && children.Length > parents.Length &&
        parents.All(p => p.Status == OrderStatus.Initialized && p.FilledQuantity.Value == 0 &&
            p.OrderScheduleId == AdaptiveMakerScheduleConfig.ScheduleId), "Unexpected parent execution.");
    Check(children.All(o => o.Status is OrderStatus.Canceled or OrderStatus.Filled &&
        GateVenue.ToOrderText(o.ClientOrderId) != null && o.Quantity.Value >= (instrument.MinQuantity ?? instrument.SizeIncrement).Value &&
        o.Quantity == instrument.MakeQuantity(o.Quantity.Value)), "Bad quantity, Gate id or child status.");

    int seen = 0;
    UnixNanos last = UnixNanos.Zero;
    int horizon = ((AdaptiveMakerScheduleConfig)engine.ModuleHost.OrderSchedules.Single().Config).HorizonBars;
    var closes = candles.ToDictionary(b => b.EventTime, b => b.Close.Value);
    foreach (Order parent in parents)
    {
        var slices = engine.Cache.OrdersForExecSpawn(parent.ClientOrderId).OrderBy(o => o.CreatedTime).ToArray();
        Check(slices.Sum(o => o.FilledQuantity.Value) == parent.Quantity.Value, $"Residual or overfill in {parent.ClientOrderId}.");
        for (int i = 0; i < slices.Length; i++)
        {
            Order slice = slices[i];
            Check(slice.CreatedTime >= last && slice.ClientOrderId.Value == $"{parent.ClientOrderId}-E{i + 1}" &&
                slice.Side == parent.Side && slice.IsReduceOnly == parent.IsReduceOnly, "Overlapping or misrouted slice.");
            TimeSpan age = slice.CreatedTime - parent.CreatedTime;
            Check(slice.Type == OrderType.Market
                ? age == TimeSpan.FromHours(horizon) && i == slices.Length - 1
                : age < TimeSpan.FromHours(horizon) && slice.Type == OrderType.Limit && slice.IsPostOnly &&
                    slice.TimeInForce == TimeInForce.Gtc && slice.Price is { } price &&
                    (slice.IsBuy ? price.Value < closes[slice.CreatedTime] : price.Value > closes[slice.CreatedTime]),
                "Invalid maker price or sweep deadline.");
            last = slice.TsLast;
            seen++;
        }
    }
    Check(seen == children.Length && result.Trades.OpenPositions == 0 && result.Liquidations.Count == 0,
        "Orphan order, open position or liquidation.");
    Console.WriteLine($"Parents {parents.Length}, children {seen}, limits {children.Count(o => o.Type == OrderType.Limit)}, " +
        $"canceled {children.Count(o => o.Status == OrderStatus.Canceled)}, filled {children.Count(o => o.Status == OrderStatus.Filled)}. No faults.");
}

void AuditFees()
{
    var fills = result.Fills;
    var makers = fills.Where(f => f.LiquiditySide == LiquiditySide.Maker).ToArray();
    var takers = fills.Where(f => f.LiquiditySide == LiquiditySide.Taker).ToArray();
    Check(makers.Length > 0 && takers.Length > 0 && makers.Length + takers.Length == fills.Count &&
        makers.All(f => f.Commission.IsNegative &&
            engine.Cache.Order(f.ClientOrderId) is { IsSpawned: true, IsPostOnly: true } o && f.EventTime > o.CreatedTime) &&
        takers.All(f => f.Commission.IsPositive && engine.Cache.Order(f.ClientOrderId) is { IsSpawned: true, Type: OrderType.Market }) &&
        fills.All(f => f.Commission == instrument.CalculateCommission(f.LastQty, f.LastPx, f.LiquiditySide)),
        "Maker/taker classification or commission mismatch.");
    decimal rebate = -makers.Sum(f => f.Commission.Amount);
    decimal cost = takers.Sum(f => f.Commission.Amount);
    decimal baseline = fills.Sum(f => instrument.CalculateCommission(f.LastQty, f.LastPx, LiquiditySide.Taker).Amount);
    decimal payments = result.Funding.Sum(f => f.Amount);
    var stats = result.Currencies.Single();
    // The flat account can be reconciled exactly. Positions round realized Money at each closing fill.
    decimal cashFlow = fills.Sum(f => f.Side == OrderSide.Sell ? Notional(f) : -Notional(f));
    Check(rebate > cost && result.Funding.Count > 0 && stats.TotalCommissions == cost - rebate &&
        stats.EndingBalance == stats.StartingBalance + cashFlow - stats.TotalCommissions + payments,
        "Balance or commission mismatch.");
    Console.WriteLine($"Maker {makers.Length}/{fills.Count} ({100m * makers.Length / fills.Count:F8}%), taker {takers.Length}/{fills.Count} " +
        $"({100m * takers.Length / fills.Count:F8}%). Maker notional {makers.Sum(Notional)}, taker {takers.Sum(Notional)}, " +
        $"maker share {100m * makers.Sum(Notional) / fills.Sum(Notional):F8}%.");
    Console.WriteLine($"USDT rebate {rebate}, taker cost {cost}, net credit {rebate - cost}, all-taker {baseline}, saving {baseline + rebate - cost}.");
    Console.WriteLine($"Funding {result.Funding.Count} payments totaling {payments}, PnL {stats.TotalPnl}, ending balance {stats.EndingBalance}.");
    static decimal Notional(FillReportRow fill) => fill.LastQty.Value * fill.LastPx.Value;
}

async Task Checkpoint(UnixNanos at)
{
    using var test = await node.BuildEngineAsync(run);
    test.Run(run.Start, at, streaming: true);
    ModuleHost host = test.ModuleHost;
    Order live = test.Cache.Orders().Single(o => o.IsSpawned && o.IsOpen);
    Check(test.Cache.OrdersForExecSpawn(live.ExecSpawnId!.Value).Any(o => o.FilledQuantity.Value > 0),
        "Checkpoint needs a partially worked parent.");
    var saved = host.AllComponents.ToDictionary(m => m.RuntimeModuleId, m => m.Save().Single());
    host.Stop();
    host.Clear();

    // Keep the engine's cache and venue. Reconstruct both modules via the trading-node provider path.
    var module = run.RuntimeModules.Single();
    test.AddOrderSchedule(registry.CreateOrderSchedule(new(module.ProviderId, module.Name, module.Payload)));
    test.AddStrategy(registry.CreateStrategy(run.Strategies.Single()));
    foreach (var component in host.AllComponents)
    {
        component.Load();
        var before = saved[component.RuntimeModuleId];
        Check(before.Value.Length > 0 && component.Save()[before.Key].SequenceEqual(before.Value),
            $"Checkpoint differed for {component.RuntimeModuleId}.");
    }
    host.Start();
    test.Run(run.Start, run.End);
    CheckHealth(test);
    Match(expected, ReportWriter.ToJson(test.GetResult()), "restored modules");
    Console.WriteLine($"Checkpoint at {at}, live {live.ClientOrderId}. Both snapshots and full continuation identical.");
}

async Task CancelParent(UnixNanos at)
{
    using var test = await node.BuildEngineAsync(run with { RuntimeModules = [] });
    test.Run(run.Start, at, streaming: true);
    Order parent = test.Cache.Orders().Single(o => !o.IsSpawned);
    Order child = test.Cache.OrdersForExecSpawn(parent.ClientOrderId).Single();
    Check(child.IsOpen && child.IsPostOnly, "Expected a working fallback child.");
    test.TradingRuntime.MessageBus.Send(Endpoints.OrderPolicyExecute,
        new CancelOrder(parent.ModuleHostId, parent.StrategyId, market, parent.ClientOrderId, null, null, Guid.NewGuid(), at));
    test.Run(run.Start, at + TimeSpan.FromHours(6));
    CheckHealth(test);
    Check(parent.Status == OrderStatus.Canceled && child.Status == OrderStatus.Canceled &&
        test.Cache.OrdersForExecSpawn(parent.ClientOrderId).Count == 1, "Canceled parent leaked slices.");
    Console.WriteLine("Fallback parent and resting child canceled. No later slices or sweep.");
}

async Task PartialFill()
{
    // Stress the first maker fill using the same prices and a smaller participation allowance.
    var first = result.Fills.First(f => f.LiquiditySide == LiquiditySide.Maker);
    decimal volume = candles.Single(b => b.EventTime == first.EventTime).Volume.Value;
    var venue = run.Venues.Single() with { BarVolumeShare = first.LastQty.Value / (2 * volume) };
    using var test = await node.BuildEngineAsync(run with { Venues = [venue] });
    test.Run(run.Start, first.EventTime, streaming: true);
    Order partial = test.Cache.Order(first.ClientOrderId)!;
    Order parent = test.Cache.Order(partial.ExecSpawnId!.Value)!;
    decimal executed = partial.FilledQuantity.Value;
    Check(executed > 0 && partial.LeavesQuantity.Value > 0, "Participation constraint did not split the fill.");
    if (!partial.IsClosed)
    {
        // This engine revision rejects a single-order cancel after a partial fill. The matching
        // engine still holds the leaves, so no child may replace them on that rejection.
        Check(partial.LastEvent is OrderCancelRejected &&
            test.Cache.OrdersForExecSpawn(parent.ClientOrderId).Single(o => !o.IsClosed) == partial,
            "An unconfirmed cancel exposed the parent twice.");
    }

    test.Run(run.Start, first.EventTime + TimeSpan.FromHours(12));
    var children = test.Cache.OrdersForExecSpawn(parent.ClientOrderId);
    Order next = children.Where(o => o.CreatedTime > partial.CreatedTime).MinBy(o => o.CreatedTime)!;
    Check(partial.IsClosed && next.CreatedTime >= partial.TsLast && children.All(o => o.IsClosed) &&
        children.Sum(o => o.FilledQuantity.Value) == parent.Quantity.Value &&
        test.ModuleHost.AllComponents.All(m => !m.IsFaulted), "Partial fill recovery failed.");
    Console.WriteLine($"Partial {executed} BTC of {partial.Quantity}, terminal {partial.Status} at {partial.TsLast}, " +
        $"next {next.Quantity} at {next.CreatedTime}. Exact parent fill {parent.Quantity}.");
}

void Validate(Instrument contract, IReadOnlyList<Bar> bars, IReadOnlyList<FundingRateUpdate> rates)
{
    Console.WriteLine($"{contract.Id} maker {contract.MakerFee} taker {contract.TakerFee}, {bars.Count} bars, {rates.Count} settlements");
    Check(contract.Id == market && contract.MakerFee == -0.0001m && contract.TakerFee == 0.00075m &&
        contract.MinQuantity?.Value == 0.0001m && contract.SizeIncrement.Value == 0.0001m, "Unexpected contract terms.");
    Check(bars.Count == 4080 && bars.Select((b, i) => b.CandleSeries == series &&
        b.EventTime == UnixNanos.FromDateTimeOffset(start.AddHours(i)) && b.Close.Value > 0).All(ok => ok),
        "Incomplete hourly series.");
    // A settlement can be stamped just after the hour. Preserve Gate's actual timestamp.
    Check(rates.Count == 510 && rates.Select((f, i) => f.MarketKey == market &&
        Math.Abs((f.EventTime.ToDateTimeOffset() - start.AddHours(7 + 8 * i)).TotalSeconds) < 60).All(ok => ok),
        "Incomplete eight-hour funding series.");
}

static void Check(bool ok, string message)
{
    if (!ok)
    {
        throw new InvalidDataException(message);
    }
}
