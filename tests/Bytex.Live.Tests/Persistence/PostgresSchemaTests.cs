using Bytex.Live.Tests.Support;
using Bytex.Persistence.Postgres;

namespace Bytex.Live.Tests.Persistence;

public sealed class PostgresSchemaTests
{
    [PostgresFact]
    public async Task Concurrent_nodes_share_new_tables_safely()
    {
        string prefix = PostgresServer.Tables();
        try
        {
            using Barrier start = new(4);
            var nodes = Enumerable.Range(1, start.ParticipantCount).Select(index => Task.Factory.StartNew(() =>
            {
                PostgresCacheConfig config = new()
                {
                    ConnectionString = PostgresServer.ConnectionString,
                    TablePrefix = index % 2 == 0 ? prefix : prefix.ToUpperInvariant(),
                    ModuleHostId = $"TESTER-{index}",
                };
                Assert.True(start.SignalAndWait(TimeSpan.FromSeconds(15)));
                using var first = new PostgresCacheDatabase(config);
                first.Add("value", [(byte)index]);
                using var reopened = new PostgresCacheDatabase(config with { CreateSchema = false });
                Assert.Equal(new byte[] { (byte)index }, reopened.Get("value"));
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
            await Task.WhenAll(nodes);
        }
        finally
        {
            PostgresServer.Drop(prefix);
        }
    }
}
