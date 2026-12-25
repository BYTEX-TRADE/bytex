using Bytex.Core.Messaging;
using Bytex.Core.Model.Identifiers;
using Bytex.Live.Tests.Support;
using Bytex.Persistence.Postgres;
using Bytex.Persistence.Redis;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Bytex.Live.Tests.Persistence;

public sealed class StorageValidationTests
{
    private sealed class FailingLoggerFactory : ILoggerFactory
    {
        public ILogger CreateLogger(string categoryName) => throw new InvalidOperationException("Startup failed.");
        public void AddProvider(ILoggerProvider provider) => throw new NotSupportedException();
        public void Dispose() { }
    }

    [Fact]
    public async Task PostgreSql_validates_before_allocation_and_disposes_the_source_on_startup_failure()
    {
        PostgresCacheConfig config = new() { ModuleHostId = "node", CreateSchema = false };
        using FailingLoggerFactory failure = new();
        Assert.Throws<ArgumentException>(() => new PostgresCacheDatabase(config with { TablePrefix = "bad-id" },
            failure, _ => throw new InvalidOperationException("Source allocated before validation.")));
        // The periodic provider receives a lifetime token cancelled only when its data source is disposed.
        TaskCompletionSource<CancellationToken> started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using NpgsqlDataSource source = new NpgsqlDataSourceBuilder(config.ConnectionString)
            .UsePeriodicPasswordProvider((_, lifetime) =>
            {
                started.TrySetResult(lifetime);
                return ValueTask.FromResult(string.Empty);
            }, TimeSpan.FromHours(1), TimeSpan.FromHours(1))
            .Build();
        CancellationToken lifetime = await started.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.False(lifetime.IsCancellationRequested);
        Assert.Throws<InvalidOperationException>(() => new PostgresCacheDatabase(config, failure, _ => source));
        Assert.True(lifetime.IsCancellationRequested);
    }

    [Fact]
    public void Only_nonempty_module_state_is_indexed()
    {
        MemoryRedisStore store = new();
        using RedisCacheDatabase db = new(new RedisCacheConfig { ModuleHostId = "runner" }, store);
        RuntimeModuleId id = new("rules");
        db.SaveRuntimeModuleState(id, new Dictionary<string, byte[]>());
        Assert.Empty(store.SetMembers("bytex:runner:index:runtimeModules"));
        db.SaveRuntimeModuleState(id, new Dictionary<string, byte[]> { ["phase"] = [5] });
        Assert.Equal(id.Value, Assert.Single(store.SetMembers("bytex:runner:index:runtimeModules")));
        db.SaveRuntimeModuleState(id, new Dictionary<string, byte[]>());
        Assert.Null(db.LoadRuntimeModuleState(id));
        Assert.Empty(store.SetMembers("bytex:runner:index:runtimeModules"));
    }

    [Fact]
    public void Invalid_state_never_disturbs_the_last_snapshot()
    {
        MemoryRedisStore store = new();
        using RedisCacheDatabase db = new(new RedisCacheConfig { ModuleHostId = "runner" }, store);
        RuntimeModuleId id = new("rules");
        byte[] value = [4];
        db.SaveRuntimeModuleState(id, new Dictionary<string, byte[]> { ["state"] = value });
        value[0] = 9;
        store.Deleted.Clear();
        Assert.Throws<ArgumentNullException>(() => db.SaveRuntimeModuleState(id,
            new Dictionary<string, byte[]> { ["next"] = [5], ["state"] = null! }));
        Assert.Throws<ArgumentException>(() => db.SaveRuntimeModuleState(id,
            new Dictionary<string, byte[]> { [" "] = [7] }));
        Assert.Empty(store.Deleted);
        Assert.Equal<byte[]>([4], Assert.Single(db.LoadRuntimeModuleState(id)!).Value);
    }

    [Fact]
    public void Invalid_general_entries_cannot_erase_or_alias_a_valid_entry()
    {
        using RedisCacheDatabase db = new(new RedisCacheConfig { ModuleHostId = "runner" }, new MemoryRedisStore());
        db.Add("counter", [1]);
        Assert.Throws<ArgumentNullException>(() => db.Add("counter", null!));
        Assert.Throws<ArgumentNullException>(() => db.Add(null!, [1]));
        Assert.Throws<ArgumentNullException>(() => db.Get(null!));
        Assert.Throws<ArgumentException>(() => db.Add("  ", [1]));
        Assert.Throws<ArgumentException>(() => db.Get("  "));
        Assert.Equal<byte[]>([1], db.Get("counter")!);
    }

    [Theory]
    [InlineData("-state")]
    [InlineData("trades.state")]
    [InlineData("state;")]
    [InlineData("a b")]
    [InlineData("2name")]
    [InlineData("é")]
    [InlineData("0123456789_abcdefghijklmnopqrstuvwxyz_123456789012345678901234567890")]
    public void Invalid_table_names_are_refused_without_a_connection(string table)
    {
        PostgresCacheConfig config = new() { ModuleHostId = "node", TablePrefix = table, CreateSchema = false };
        Assert.Throws<ArgumentException>(() => new PostgresCacheDatabase(config));
        using NpgsqlDataSource source = NpgsqlDataSource.Create(config.ConnectionString);
        Assert.Throws<ArgumentException>(() => new PostgresStore(source, table));
    }

    [Fact]
    public void PostgreSql_reserves_space_for_the_longest_suffix_and_requires_a_complete_namespace()
    {
        PostgresCacheConfig config = new() { ModuleHostId = "node", TablePrefix = "_" + new string('a', 49), CreateSchema = false };
        using PostgresCacheDatabase db = new(config);
        Assert.Throws<ArgumentException>(() => new PostgresCacheDatabase(config with { TablePrefix = config.TablePrefix + "b" }));
        Assert.Throws<ArgumentException>(() => new PostgresCacheDatabase(config with { KeyPrefix = " " }));
        Assert.Throws<ArgumentException>(() => new PostgresCacheDatabase(config with { ModuleHostId = "" }));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-1, 1)]
    [InlineData(1, 0)]
    [InlineData(1, -1)]
    public void Invalid_stream_limits_are_rejected_before_subscription(int length, int capacity)
    {
        MessageBus bus = new(new ModuleHostId("TESTER-001"));
        RedisBusStreamConfig config = new() { ModuleHostId = "node", Topics = ["prices"], MaxLength = length, QueueCapacity = capacity };
        Assert.Throws<ArgumentOutOfRangeException>(() => new RedisBusStream(config, bus, new MemoryRedisStore()));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new RedisBusStream(config with { ConnectionString = "unrecognizedOption=true" }, bus));
        Assert.Empty(bus.Topics);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("a:b")]
    [InlineData("a b")]
    [InlineData("a\u0001b")]
    public void Invalid_stream_namespaces_are_rejected_before_subscription(string invalid)
    {
        MessageBus bus = new(new ModuleHostId("TESTER-001"));
        RedisBusStreamConfig config = new() { ModuleHostId = "node", Topics = ["prices"] };
        Assert.Throws<ArgumentException>(() => new RedisBusStream(config with { KeyPrefix = invalid }, bus, new MemoryRedisStore()));
        Assert.Throws<ArgumentException>(() => new RedisBusStream(config with { ModuleHostId = invalid }, bus, new MemoryRedisStore()));
        Assert.Empty(bus.Topics);
    }

    private sealed class Connection : IDisposable
    {
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void Redis_validates_before_connect_and_disposes_the_connection_on_initialization_errors()
    {
        RedisCacheConfig config = new() { ModuleHostId = "host-1" };
        using FailingLoggerFactory logger = new();
        Assert.Throws<ArgumentException>(() => new RedisCacheDatabase(config with { KeyPrefix = "other:node" }, logger,
            _ => throw new InvalidOperationException("Connected before validation.")));

        Connection dbFailure = new();
        Assert.Throws<InvalidOperationException>(() => new RedisCacheDatabase(config, logger,
            _ => (dbFailure, () => throw new InvalidOperationException("Open failed."))));
        Assert.True(dbFailure.Disposed);
        Connection loggerFailure = new();
        Assert.Throws<InvalidOperationException>(() => new RedisCacheDatabase(config, logger,
            _ => (loggerFailure, () => new MemoryRedisStore())));
        Assert.True(loggerFailure.Disposed);

        Connection valid = new();
        using (new RedisCacheDatabase(config, null, _ => (valid, () => new MemoryRedisStore())))
        {
            Assert.False(valid.Disposed);
        }
        Assert.True(valid.Disposed);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(-2)]
    public void Redis_rejects_negative_database_indices_before_connect(int database)
    {
        RedisCacheConfig config = new() { ModuleHostId = "host-1", Database = database };
        Assert.Throws<ArgumentOutOfRangeException>(() => new RedisCacheDatabase(config, null,
            _ => throw new InvalidOperationException("Connected before validation.")));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RedisCacheDatabase(config, new MemoryRedisStore()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Redis_rejects_blank_connection_string_before_connect(string connectionString)
    {
        RedisCacheConfig config = new() { ModuleHostId = "host-1", ConnectionString = connectionString };
        Assert.Throws<ArgumentException>(() => new RedisCacheDatabase(config, null,
            _ => throw new InvalidOperationException("Connected before validation.")));
        Assert.Throws<ArgumentException>(() => new RedisCacheDatabase(config, new MemoryRedisStore()));
    }
}
