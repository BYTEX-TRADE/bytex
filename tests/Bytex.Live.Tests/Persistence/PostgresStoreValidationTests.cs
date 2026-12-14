using Bytex.Persistence.Postgres;
using Npgsql;

namespace Bytex.Live.Tests.Persistence;

public sealed class PostgresStoreValidationTests
{
    private const string DummyConnectionString = "Host=127.0.0.1;Port=1;Database=bytex;Timeout=1";

    [Theory]
    [InlineData("bytex; DROP TABLE accounts; --")]
    [InlineData("bytex-state")]
    [InlineData("bytex state")]
    [InlineData("bytex\"state")]
    [InlineData("1bytex_state")]
    [InlineData("public.bytex_state")]
    public void PostgresStore_rejects_unsafe_or_invalid_table_prefixes(string tablePrefix)
    {
        using NpgsqlDataSource source = NpgsqlDataSource.Create(DummyConnectionString);

        Assert.Throws<ArgumentException>(() => new PostgresStore(source, tablePrefix));
    }

    [Fact]
    public void PostgresStore_rejects_table_prefix_that_would_exceed_postgres_identifier_limit()
    {
        using NpgsqlDataSource source = NpgsqlDataSource.Create(DummyConnectionString);
        // Longest generated identifier is "{table}_list_key_seq" (+13 bytes), which must fit within PostgreSQL's 63-byte NAMEDATALEN limit.
        string tooLong = new('a', 51);

        Assert.Throws<ArgumentException>(() => new PostgresStore(source, tooLong));
    }

    [Theory]
    [InlineData("bytex_state")]
    [InlineData("_bytex_01")]
    [InlineData("bytex_test_12345678")]
    public void PostgresStore_accepts_valid_unquoted_identifier_prefixes(string tablePrefix)
    {
        using NpgsqlDataSource source = NpgsqlDataSource.Create(DummyConnectionString);

        using PostgresStore store = new(source, tablePrefix);
        Assert.NotNull(store);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void PostgresCacheDatabase_rejects_blank_module_host_id(string moduleHostId)
    {
        PostgresCacheConfig config = new()
        {
            ConnectionString = DummyConnectionString,
            ModuleHostId = moduleHostId,
            CreateSchema = false,
        };

        Assert.Throws<ArgumentException>(() =>
        {
            using PostgresCacheDatabase db = new(config);
        });
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void PostgresCacheDatabase_rejects_blank_key_prefix(string keyPrefix)
    {
        PostgresCacheConfig config = new()
        {
            ConnectionString = DummyConnectionString,
            ModuleHostId = "NODE-001",
            KeyPrefix = keyPrefix,
            CreateSchema = false,
        };

        Assert.Throws<ArgumentException>(() =>
        {
            using PostgresCacheDatabase db = new(config);
        });
    }

    [Fact]
    public void PostgresCacheDatabase_rejects_unsafe_table_prefix()
    {
        PostgresCacheConfig config = new()
        {
            ConnectionString = DummyConnectionString,
            ModuleHostId = "NODE-001",
            TablePrefix = "bytex_state; DROP TABLE users; --",
            CreateSchema = false,
        };

        Assert.Throws<ArgumentException>(() =>
        {
            using PostgresCacheDatabase db = new(config);
        });
    }

    [Fact]
    public void PostgresCacheDatabase_disposes_data_source_when_schema_creation_fails()
    {
        NpgsqlDataSource? captured = null;
        PostgresCacheConfig config = new()
        {
            ConnectionString = DummyConnectionString,
            ModuleHostId = "NODE-001",
            CreateSchema = true,
        };

        Assert.ThrowsAny<Exception>(() =>
        {
            using PostgresCacheDatabase db = new(config, cs =>
            {
                captured = NpgsqlDataSource.Create(cs);
                return captured;
            });
        });

        Assert.NotNull(captured);
        Assert.Throws<ObjectDisposedException>(() => captured!.OpenConnection());
    }

    [Fact]
    public void PostgresCacheDatabase_validates_config_before_allocating_data_source()
    {
        bool allocated = false;
        PostgresCacheConfig config = new()
        {
            ConnectionString = DummyConnectionString,
            ModuleHostId = "   ",
            CreateSchema = false,
        };

        Assert.Throws<ArgumentException>(() =>
        {
            using PostgresCacheDatabase db = new(config, cs =>
            {
                allocated = true;
                return NpgsqlDataSource.Create(cs);
            });
        });

        Assert.False(allocated);
    }
}
