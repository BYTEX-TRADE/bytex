using System.Text;
using Bytex.Data.Tests.Support;

namespace Bytex.Data.Tests;

public sealed class StoreBoundaryTests
{
    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("catalog/..")]
    public async Task Only_listing_can_address_the_root(string key)
    {
        using TempDirectory parent = new();
        string root = Path.Combine(parent.Root, "catalog");
        LocalObjectStore store = new(root);
        await File.WriteAllTextAsync(root + ".writing", "sibling");
        await store.WriteTextAsync("keep", "committed");
        Assert.Throws<ArgumentException>(() => store.Exists(key));
        Assert.Throws<ArgumentException>(() => store.ReadText(key));
        Assert.Throws<ArgumentException>(() => store.Delete(key));
        Assert.Throws<ArgumentException>(() => store.Move("keep", key));
        Assert.Throws<ArgumentException>(() => store.Move(key, "keep"));
        await Assert.ThrowsAsync<ArgumentException>(() => store.OpenReadAsync(key));
        await Assert.ThrowsAsync<ArgumentException>(() => store.WriteTextAsync(key, "outside"));
        await Assert.ThrowsAsync<ArgumentException>(() => store.WriteAsync(key, _ => Task.CompletedTask));
        Assert.Equal("sibling", await File.ReadAllTextAsync(root + ".writing"));
        Assert.Equal("keep", Assert.Single(store.List(key)).Key);
    }

    [Fact]
    public async Task Cancelled_writes_never_publish_or_remove_the_previous_object()
    {
        using TempDirectory temp = new();
        LocalObjectStore store = new(temp.Root);
        using CancellationTokenSource stop = new();
        await store.WriteTextAsync("item", "old");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.WriteAsync("item", async stream =>
        {
            await stream.WriteAsync("new"u8.ToArray());
            stop.Cancel();
        }, stop.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            store.WriteAsync("item", _ => throw new InvalidOperationException("Writer ran"), stop.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.WriteTextAsync("item", "new", stop.Token));
        Assert.Equal("old", store.ReadText("item"));
        Assert.Single(Directory.GetFiles(temp.Root));
    }

    [Fact]
    public async Task Cancelling_one_writer_preserves_a_concurrent_commit()
    {
        using TempDirectory temp = new();
        using CancellationTokenSource stop = new();
        LocalObjectStore store = new(temp.Root);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.WriteAsync("item", async stream =>
        {
            await stream.WriteAsync("staged"u8.ToArray());
            await new LocalObjectStore(temp.Root).WriteTextAsync("item", "committed");
            stop.Cancel();
        }, stop.Token));
        Assert.Equal("committed", store.ReadText("item"));
        Assert.Single(Directory.GetFiles(temp.Root));
    }

    [Fact]
    public async Task A_windows_reader_denying_delete_keeps_the_committed_object_intact()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using TempDirectory temp = new();
        LocalObjectStore store = new(temp.Root);
        await store.WriteTextAsync("item", "old");
        using (FileStream held = new(Path.Combine(temp.Root, "item"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await Assert.ThrowsAnyAsync<IOException>(() => store.WriteTextAsync("item", "new"));
        }

        Assert.Equal("old", store.ReadText("item"));
        Assert.Single(Directory.GetFiles(temp.Root));
    }

    [Fact]
    public async Task Text_publication_preserves_the_old_read_handle_and_utf8_format()
    {
        using TempDirectory temp = new();
        LocalObjectStore store = new(temp.Root);
        string path = Path.Combine(temp.Root, "item");
        await store.WriteTextAsync("item", "ABC");
        using FileStream reader = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
        Assert.Equal('A', (char)reader.ReadByte());
        await store.WriteTextAsync("item", "Δxx");
        using StreamReader remaining = new(reader);
        Assert.Equal("BC", await remaining.ReadToEndAsync());
        Assert.Equal(Encoding.UTF8.GetBytes("Δxx"), await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public void A_sibling_with_the_same_root_prefix_is_outside_the_store()
    {
        string root = Path.Combine(Path.GetTempPath(), "bytex-boundary-" + Guid.NewGuid().ToString("N"));
        LocalObjectStore store = new(root);
        try
        {
            string sibling = "../" + Path.GetFileName(root) + "-other/segment.parquet";
            Assert.Throws<ArgumentException>(() => store.Exists(sibling));
            Assert.Throws<ArgumentException>(() => store.List("../" + Path.GetFileName(root) + "-other"));
            Assert.Throws<ArgumentException>(() => store.ReadText(sibling));
        }
        finally
        {
            Directory.Delete(root);
        }
    }

    [Fact]
    public async Task Root_keys_are_rejected_for_object_operations_without_touching_external_siblings()
    {
        string root = Path.Combine(Path.GetTempPath(), "bytex-root-key-" + Guid.NewGuid().ToString("N"));
        string outside = root + ".writing";
        LocalObjectStore store = new(root);
        await File.WriteAllTextAsync(outside, "keep");
        try
        {
            await Assert.ThrowsAsync<ArgumentException>(() => store.WriteAsync(".", s => s.WriteAsync(new byte[] { 1 }).AsTask()));
            await Assert.ThrowsAsync<ArgumentException>(() => store.WriteAsync("", s => s.WriteAsync(new byte[] { 1 }).AsTask()));
            await Assert.ThrowsAsync<ArgumentException>(() => store.WriteAsync("sub/..", s => s.WriteAsync(new byte[] { 1 }).AsTask()));
            Assert.Throws<ArgumentException>(() => store.Exists("."));
            Assert.Throws<ArgumentException>(() => store.ReadText(""));
            Assert.Throws<ArgumentException>(() => store.Delete("."));

            Assert.True(File.Exists(outside));
            Assert.Equal("keep", await File.ReadAllTextAsync(outside));
            Assert.Empty(store.List(""));
        }
        finally
        {
            if (File.Exists(outside)) { File.Delete(outside); }
            if (Directory.Exists(root)) { Directory.Delete(root, recursive: true); }
        }
    }
}
