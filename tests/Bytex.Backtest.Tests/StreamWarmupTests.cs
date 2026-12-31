using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;
using Bytex.Data;

namespace Bytex.Backtest.Tests;

/// <summary>A stream that starts before the run does is the run's warm-up history.</summary>
public sealed class StreamWarmupTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("bytex-warmup-");
    private readonly Instrument _spot = TestInstruments.Spot();

    public void Dispose() => _root.Delete(recursive: true);

    private sealed class Recorder(CandleSeries series) : Strategy
    {
        public List<UnixNanos> History { get; } = [];
        public List<UnixNanos> Live { get; } = [];

        protected override void OnStart()
        {
            RequestBars(series);
            SubscribeBars(series);
        }

        protected override void OnHistoricalData(IData data) => History.Add(data.CreatedTime);
        protected override void OnBar(Bar bar) => Live.Add(bar.CreatedTime);
    }

    private sealed class Provider(Recorder recorder) : IStrategyProvider
    {
        public string Id => "recorder";
        public IReadOnlyList<StrategyDescriptor> Describe() => [];
        public ValidationResult Validate(StrategyDefinition definition) => ValidationResult.Valid;
        public Strategy Create(StrategyDefinition definition) => recorder;
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(100)]
    public async Task Stream_start_before_the_run_start_loads_warm_up_history(int? chunk)
    {
        var series = Scripted.MinuteBars(_spot);
        UnixNanos Minute(long minute) => Scripted.Ms(minute * 60_000);
        var archive = new MarketArchive(_root.FullName);
        await archive.WriteInstrumentsAsync([_spot]);
        await archive.WriteBarsAsync(Enumerable.Range(1, 6).Select(m => Scripted.Bar(_spot, m * 60_000, 100, 101, 99, 100)).ToList());

        var recorder = new Recorder(series);
        var node = new BacktestNode();
        node.Registry.AddStrategyProvider(new Provider(recorder));
        var run = new BacktestRunConfig
        {
            Start = Minute(4),
            End = Minute(6),
            ChunkSize = chunk,
            Venues = [new BacktestVenueConfig { Venue = "SIM", StartingBalances = ["10000 USDT"] }],
            Data = [new BacktestDataConfig { CatalogPath = _root.FullName, DataKind = "bars", CandleSeries = series, Start = Minute(1) }],
            Strategies = [new StrategyDefinition("recorder", "recorder", default)],
        };

        BacktestResult result = await node.RunAsync(run);

        Assert.Equal(new[] { Minute(1), Minute(2), Minute(3) }, recorder.History);
        Assert.Equal(new[] { Minute(4), Minute(5), Minute(6) }, recorder.Live);
        Assert.Equal(Minute(4), result.BacktestStart);
    }
}
