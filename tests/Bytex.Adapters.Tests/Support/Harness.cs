using System.Threading.Channels;
using Bytex.Core.Adapters;
using Bytex.Core.TradingRuntime;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Timing;

namespace Bytex.Adapters.Tests.Support;

internal static class Wait
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    public static async Task<T> NextAsync<T>(this ChannelReader<T> reader)
    {
        using CancellationTokenSource cts = new(Timeout);
        return await reader.ReadAsync(cts.Token);
    }
}

/// <summary>
/// A tradingRuntime on a fixed test clock, used only as the source of <see cref="TradingRuntimeServices"/> for the adapters.
/// </summary>
internal sealed class TestTradingRuntime : IDisposable
{
    /// <summary>2023-11-14T22:13:20Z.</summary>
    public static readonly UnixNanos Now = UnixNanos.FromSeconds(1_700_000_000);

    public TestTradingRuntime(Microsoft.Extensions.Logging.ILoggerFactory? logs = null)
    {
        Clock = new TestClock(Now);
        TradingRuntime = new TradingRuntime(new TradingRuntimeConfig { Environment = TradingEnvironment.Live, ModuleHostId = new ModuleHostId("TESTER-001") }, Clock, logs);
    }

    public TestClock Clock { get; }

    public TradingRuntime TradingRuntime { get; }

    public TradingRuntimeServices Services => TradingRuntime.Services;

    public void Dispose() => TradingRuntime.Dispose();
}

internal sealed class RecordingDataSink : IDataClientSink
{
    private readonly Channel<IData> _data = Channel.CreateUnbounded<IData>();
    private readonly Channel<DataResponse> _responses = Channel.CreateUnbounded<DataResponse>();
    private readonly Channel<string> _connection = Channel.CreateUnbounded<string>();

    public List<Instrument> Instruments { get; } = new();

    public List<(SubscribeCommand Command, string Reason)> SubscriptionFailures { get; } = new();

    public IReadOnlyList<IData> TakeData()
    {
        List<IData> messages = [];
        while (_data.Reader.TryRead(out IData? item)) { messages.Add(item); }
        return messages;
    }

    public Task<IData> NextDataAsync() => _data.Reader.NextAsync();

    public Task<DataResponse> NextResponseAsync() => _responses.Reader.NextAsync();

    public Task<string> NextConnectionEventAsync() => _connection.Reader.NextAsync();

    public void OnData(IData data) => _data.Writer.TryWrite(data);

    public void OnInstrument(Instrument instrument)
    {
        lock (Instruments)
        {
            Instruments.Add(instrument);
        }
    }

    public void OnResponse(DataResponse response) => _responses.Writer.TryWrite(response);

    public void OnConnected(ClientId clientId) => _connection.Writer.TryWrite("connected");

    public void OnDisconnected(ClientId clientId, string reason) => _connection.Writer.TryWrite("disconnected: " + reason);

    public void OnSubscriptionFailed(ClientId clientId, SubscribeCommand command, string reason) => SubscriptionFailures.Add((command, reason));
}

internal sealed class RecordingExecutionSink : IExecutionClientSink
{
    private readonly Channel<OrderEvent> _orderEvents = Channel.CreateUnbounded<OrderEvent>();
    private readonly Channel<AccountState> _accountStates = Channel.CreateUnbounded<AccountState>();
    private readonly Channel<string> _connection = Channel.CreateUnbounded<string>();
    private readonly List<OrderEvent> _all = new();

    public IReadOnlyList<OrderEvent> AllOrderEvents
    {
        get
        {
            lock (_all)
            {
                return _all.ToList();
            }
        }
    }

    public Task<OrderEvent> NextOrderEventAsync() => _orderEvents.Reader.NextAsync();

    public async Task<T> NextOrderEventAsync<T>()
        where T : OrderEvent => Assert.IsType<T>(await NextOrderEventAsync());

    public Task<AccountState> NextAccountStateAsync() => _accountStates.Reader.NextAsync();

    public Task<string> NextConnectionEventAsync() => _connection.Reader.NextAsync();

    public void OnOrderEvent(OrderEvent e)
    {
        lock (_all)
        {
            _all.Add(e);
        }

        _orderEvents.Writer.TryWrite(e);
    }

    public void OnAccountState(AccountState state) => _accountStates.Writer.TryWrite(state);

    public void OnConnected(ClientId clientId) => _connection.Writer.TryWrite("connected");

    public void OnDisconnected(ClientId clientId, string reason) => _connection.Writer.TryWrite("disconnected: " + reason);
}

/// <summary>
/// Routes stub requests by "METHOD /path"; unknown routes answer 404 so a wrong URL fails the test loudly.
/// </summary>
internal sealed class Routes
{
    private readonly Dictionary<string, Func<RecordedRequest, StubResponse>> _routes = new(StringComparer.Ordinal);

    public Routes On(string method, string path, Func<RecordedRequest, StubResponse> handler)
    {
        _routes[method + " " + path] = handler;
        return this;
    }

    public Routes On(string method, string path, string json) => On(method, path, _ => StubResponse.Json(json));

    public StubResponse Handle(RecordedRequest request) =>
        _routes.TryGetValue(request.Method + " " + request.Path, out Func<RecordedRequest, StubResponse>? handler)
            ? handler(request)
            : StubResponse.Error(404, $"{{\"code\":-1,\"msg\":\"no stub for {request.Method} {request.Path}\"}}");
}

internal static class Commands
{
    public static SubscribeQuoteTicks Quotes(MarketKey id) => new(id, null, Guid.NewGuid(), TestTradingRuntime.Now);

    public static SubscribeTradeTicks Trades(MarketKey id) => new(id, null, Guid.NewGuid(), TestTradingRuntime.Now);

    public static SubscribeBars Bars(CandleSeries candleSeries) => new(candleSeries, null, Guid.NewGuid(), TestTradingRuntime.Now);

    public static SubscribeOrderBookDeltas Book(MarketKey id, int depth = 0) => new(id, BookType.L2, depth, null, Guid.NewGuid(), TestTradingRuntime.Now);

    public static SubscribeMarkPrices Mark(MarketKey id) => new(id, null, Guid.NewGuid(), TestTradingRuntime.Now);

    /// <summary>
    /// The commands a client really implements, for comparing two clients of one venue against each other. The
    /// adapter parity table finds a venue's clients by naming convention, so a venue with two clients of one kind -
    /// KuCoin, since its futures market arrived - has one the table cannot see.
    /// </summary>
    public static string[] Overridden(Type client) =>
        [.. client.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(m => m.DeclaringType == client && m.Name.EndsWith("Async", StringComparison.Ordinal))
            .Select(m => m.Name)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];

    public static RequestBars RequestBars(CandleSeries candleSeries, UnixNanos? start, UnixNanos? end, int? limit) => new(candleSeries, start, end, limit, null, Guid.NewGuid(), TestTradingRuntime.Now);

    public static RequestFundingRates RequestFundingRates(MarketKey marketKey, UnixNanos? start, UnixNanos? end, int? limit) => new(marketKey, start, end, limit, null, Guid.NewGuid(), TestTradingRuntime.Now);

    public static RequestTradeTicks RequestTrades(MarketKey id, UnixNanos? start = null, UnixNanos? end = null, int? limit = null) => new(id, start, end, limit, null, Guid.NewGuid(), TestTradingRuntime.Now);
}
