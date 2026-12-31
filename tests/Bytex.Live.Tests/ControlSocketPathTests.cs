using System.Text;
using Bytex.Live.Control;

namespace Bytex.Live.Tests;

public sealed class ControlSocketPathTests
{
    private const int MacCapacity = 104;

    // The physical macOS CI temporary directory and the CLI's ctl-<guid> suffix
    // previously used every byte of sun_path, leaving no room for the terminator.
    [Fact]
    public void Physical_mac_temp_directory_and_full_cli_channel_shorten_before_connect()
    {
        const string directory = "/private/var/folders/td/609dj45d7gl546wl1mn7dsbh0000gn/T/";
        const string channel = "ctl-82281b2ca10948d28c3e2b40b77cc545";
        Assert.Equal(104, Encoding.UTF8.GetByteCount(Path.Combine(directory, $"bytex-{channel}.sock")));
        string path = ControlTransport.SocketPath(channel, directory, MacCapacity);
        Assert.Equal(84, Encoding.UTF8.GetByteCount(path));
        Assert.StartsWith(directory, path);
        Assert.Equal(path, ControlTransport.SocketPath(channel, directory, MacCapacity));
        Assert.NotEqual(path, ControlTransport.SocketPath(channel + "x", directory, MacCapacity));
    }

    [Theory]
    [InlineData(103, "a")]
    [InlineData(104, "a")]
    [InlineData(105, "a")]
    [InlineData(103, "市場")]
    [InlineData(104, "市場")]
    [InlineData(105, "市場")]
    public void Generated_and_explicit_addresses_reserve_the_terminator(int byteCount, string prefix)
    {
        const string directory = "/tmp";
        string channel = prefix + new string('x', byteCount - Encoding.UTF8.GetByteCount(
            Path.Combine(directory, $"bytex-{prefix}.sock")));
        string full = Path.Combine(directory, $"bytex-{channel}.sock");
        Assert.Equal(byteCount, Encoding.UTF8.GetByteCount(full));
        string selected = ControlTransport.SocketPath(channel, directory, MacCapacity);
        Assert.InRange(Encoding.UTF8.GetByteCount(selected), 1, 103);
        if (byteCount == 103)
        {
            Assert.Equal(full, selected);
            Assert.Equal(full, ControlTransport.SocketPath(full, directory, MacCapacity));
        }
        else
        {
            Assert.NotEqual(full, selected);
            Assert.StartsWith(Path.Combine(directory, "bytex-"), selected);
            Assert.Throws<ArgumentException>(() => ControlTransport.SocketPath(full, directory, MacCapacity));
        }
    }

    [Fact]
    public void Even_the_shortened_path_must_fit_the_directory_in_bytes()
    {
        string directory = "/" + new string('é', 37);
        string channel = new('a', 100);
        string shortened = ControlTransport.SocketPath(channel, directory, MacCapacity);
        Assert.Equal(103, Encoding.UTF8.GetByteCount(shortened));
        Assert.Throws<InvalidOperationException>(() => ControlTransport.SocketPath(channel, directory + "x", MacCapacity));
    }

    [Fact]
    public void Linux_retains_valid_explicit_paths_and_existing_generated_names()
    {
        string full = "/" + new string('x', 106);
        Assert.Equal(full, ControlTransport.SocketPath(full, "/tmp", 108));
        Assert.Throws<ArgumentException>(() => ControlTransport.SocketPath(full + "x", "/tmp", 108));
        string channel = new('x', 88);
        var original = Path.Combine("/tmp", $"bytex-{channel}.sock");
        Assert.Equal(104, Encoding.UTF8.GetByteCount(original));
        Assert.Equal(original, ControlTransport.SocketPath(channel, "/tmp", 108));
        Assert.NotEqual(Path.Combine("/tmp", $"bytex-{channel}z.sock"), ControlTransport.SocketPath(channel + "z", "/tmp", 108));
    }

    [Theory]
    [InlineData("ctl-\0suffix")]
    [InlineData("/tmp/bad\0.sock")]
    public void Embedded_null_cannot_alias_another_channel(string name) =>
        Assert.Throws<ArgumentException>(() => ControlTransport.SocketPath(name));

    [Theory]
    [InlineData(103)]
    [InlineData(104)]
    [InlineData(105)]
    public async Task Native_endpoints_exchange_data_at_the_path_boundary(int bytes)
    {
        if (ControlTransport.UseNamedPipes) { return; }
        string prefix = "測-" + Guid.NewGuid().ToString("N")[..12];
        int fill = bytes - Encoding.UTF8.GetByteCount(Path.Combine(Path.GetTempPath(), $"bytex-{prefix}.sock"));
        Assert.True(fill >= 0);
        string name = prefix + new string('x', fill);
        Assert.Equal(bytes, Encoding.UTF8.GetByteCount(Path.Combine(Path.GetTempPath(), $"bytex-{name}.sock")));
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        Task<Stream> accept = ControlTransport.AcceptAsync(name, limit.Token);
        await using var client = await ControlTransport.ConnectAsync(name, TimeSpan.FromSeconds(10), limit.Token);
        await using var server = await accept;
        byte[] buffer = new byte[1];
        await client.WriteAsync(new byte[] { 42 }, limit.Token);
        await server.ReadExactlyAsync(buffer, limit.Token);
        Assert.Equal(42, buffer[0]);
    }
}
