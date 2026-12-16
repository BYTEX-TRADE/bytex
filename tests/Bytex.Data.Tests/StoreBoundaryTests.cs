namespace Bytex.Data.Tests;

public sealed class StoreBoundaryTests
{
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
