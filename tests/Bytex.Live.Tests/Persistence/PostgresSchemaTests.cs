using Bytex.Live.Tests.Support;
using Bytex.Persistence.Postgres;

namespace Bytex.Live.Tests.Persistence;

// Why: two nodes can share one database, and the tables are created by whichever node gets there first. Nodes are
// started together - one compose file, one deployment, one restart of a host - so "first" is a race, and
// CREATE TABLE IF NOT EXISTS does not settle it: PostgreSQL checks for the table, then creates its row type, and two
// sessions that both found nothing collide on the second step with a unique-constraint error. A node that loses that
// race fails to construct its store and does not start.
public sealed class PostgresSchemaTests
{
    [PostgresFact(Skip = "BUG: #1076 nodes creating the schema together on an empty database fail with a duplicate pg_type key")]
    public void Nodes_starting_together_on_an_empty_database_all_get_their_tables()
    {
        const int Nodes = 8;
        List<Exception> failures = new();

        for (int round = 0; round < 5; round++)
        {
            string tables = PostgresServer.Tables();
            try
            {
                using Barrier start = new(Nodes);
                Task[] nodes = Enumerable.Range(0, Nodes).Select(i => Task.Factory.StartNew(
                    () =>
                    {
                        start.SignalAndWait();
                        using PostgresCacheDatabase database = new(new PostgresCacheConfig
                        {
                            ConnectionString = PostgresServer.ConnectionString,
                            TablePrefix = tables,
                            ModuleHostId = $"NODE-{i:000}",
                        });
                    },
                    TaskCreationOptions.LongRunning)).ToArray();

                try
                {
                    Task.WaitAll(nodes);
                }
                catch (AggregateException e)
                {
                    failures.AddRange(e.InnerExceptions);
                }
            }
            finally
            {
                PostgresServer.Drop(tables);
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures.Select(f => f.Message).Distinct()));
    }
}
